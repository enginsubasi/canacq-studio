using System.Buffers.Binary;
using System.Diagnostics;

namespace CanAcq.Core.Calibration;

/// <summary>An ECU with XCP on CAN for demonstrations and tests. Its memory layout matches samples/demo_ecu.a2l.</summary>
public sealed class SimulatedXcpSlave
{
    public const uint MasterId = 0x600, SlaveId = 0x601;
    public const uint Measurements = 0x20000000, Parameters = 0x20001000;
    private const int EventMs = 10;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _measurements = new byte[64];
    private readonly byte[] _parameters = new byte[512];
    private readonly List<(uint Address, int Size)[]> _odts = [];
    private readonly object _gate = new();
    private bool _connected;
    private bool _measuring;
    private bool _timestamps;
    private readonly byte[] _reference;
    private byte[] _stored = [];
    private byte[] _seed = [];
    private readonly List<byte> _key = [];
    private byte _page;
    private int _storing;
    private int _answers;
    private uint _pointer;
    private (int Odt, int Entry) _daqPointer;
    private long _cycles;
    private int _divider = 1;
    private byte[] _name = [];

    public SimulatedXcpSlave()
    {
        double[] rpm = [0, 1000, 2000, 3000, 4000, 5000, 6000], pedal = [10, 25, 40, 55, 70, 85, 100];
        for (var i = 0; i < 7; i++)
        {
            Put(_parameters, 0x00 + 2 * i, (ushort)rpm[i]);
            Put(_parameters, 0x10 + 2 * i, (ushort)(pedal[i] * 10));
            for (var k = 0; k < 7; k++)
                Put(_parameters, 0x20 + 2 * (i * 7 + k), (ushort)(short)Math.Round(10 * 250 * Math.Pow(pedal[i] / 100, 1.15) * (rpm[k] <= 3000 ? 1 : 3000 / rpm[k]) * (1 - .00002 * rpm[k])));
        }
        for (var i = 0; i < 8; i++) _parameters[0x90 + i] = (byte)(i * i * 255 / 49);
        BinaryPrimitives.WriteSingleLittleEndian(_parameters.AsSpan(0xA0), 850);
        Put(_parameters, 0xA4, 4500);
        _parameters[0xA6] = 1;
        "DEMO_ECU_V1.0"u8.CopyTo(_parameters.AsSpan(0xC0));
        _reference = [.. _parameters];
    }

    /// <summary>The algorithm of this ECU, for <see cref="XcpMaster.Unlock"/>.</summary>
    public static byte[] ComputeKey(byte resource, byte[] seed) => [.. seed.Select(b => (byte)(b ^ 0x5A ^ resource))];

    public int SeedLength { get; init; } = 4;
    public bool HasDaq { get; init; } = true;

    /// <summary>Answers that get lost on their way to the application, by their number since the start.</summary>
    public Func<int, bool>? Loses { get; set; }

    /// <summary>What the ECU keeps after a restart, or empty if nothing was stored.</summary>
    public byte[] Stored { get { lock (_gate) return _stored; } }

    /// <summary>When set, the slave claims that calibration needs seed and key.</summary>
    public bool IsLocked { get; set; }

    public byte[] ReadParameters(int offset, int length)
    {
        lock (_gate) return _parameters.AsSpan(offset, length).ToArray();
    }

    public IEnumerable<CanFrame> Receive(CanFrame frame)
    {
        if (frame.Id != MasterId || frame.IsExtended) return [];
        var data = new byte[8];
        frame.CopyData(data);
        lock (_gate)
        {
            if (!_connected && data[0] != 0xFF) return [];
            var answer = Execute(data);
            return Loses?.Invoke(_answers++) == true ? [] : [CanFrame.Create(SlaveId, answer)];
        }
    }

    /// <summary>Frames of the running measurement that are due. Call this often.</summary>
    public IEnumerable<CanFrame> Poll()
    {
        lock (_gate)
        {
            var frames = new List<CanFrame>();
            var due = _clock.ElapsedMilliseconds / EventMs;
            if (!_measuring || !_connected)
            {
                _cycles = due;
                return frames;
            }
            while (_cycles < due)
            {
                _cycles++;
                if (_cycles % _divider != 0) continue;
                Simulate(_cycles * EventMs / 1000.0);
                for (var odt = 0; odt < _odts.Count; odt++)
                {
                    var content = new List<byte> { (byte)odt };
                    if (odt == 0 && _timestamps) content.AddRange(BitConverter.GetBytes((ushort)(_cycles * EventMs * 10)));
                    foreach (var (address, size) in _odts[odt]) content.AddRange(Memory(address, size));
                    frames.Add(CanFrame.Create(SlaveId, content.ToArray()));
                }
            }
            return frames;
        }
    }

    private byte[] Execute(byte[] c)
    {
        switch (c[0])
        {
            case 0xFF: _connected = true; _measuring = false; return [0xFF, (byte)(HasDaq ? 0x05 : 0x01), 0x00, 8, 8, 0, 1, 1];
            case 0xFE: _connected = _measuring = false; return [0xFF];
            case 0xFD: return [0xFF, (byte)(_storing-- > 0 ? 1 : 0), (byte)(IsLocked ? 1 : 0), 0, 0, 0];
            case 0xF8:
                if (c[1] == 0) _seed = !IsLocked ? [] : [.. Enumerable.Range(0x21, SeedLength).Select(i => (byte)(i * 7))];
                if (c[1] == 0) _key.Clear();
                byte[] seed = [0xFF, (byte)_seed.Length, .. _seed.Take(6)];
                _seed = [.. _seed.Skip(6)];
                return seed;
            case 0xF7:
                _key.AddRange(c.AsSpan(2, Math.Min((int)c[1], 6)));
                if (c[1] > 6) return [0xFF, 1];
                if (_key.SequenceEqual(ComputeKey(1, [.. Enumerable.Range(0x21, SeedLength).Select(i => (byte)(i * 7))])))
                {
                    IsLocked = false;
                    return [0xFF, 0];
                }
                _connected = false;
                return [0xFE, 0x25];
            case 0xE9: return [0xFF, 1, 0];
            case 0xEA: return [0xFF, 0, 0, _page];
            case 0xEB:
                if (c[3] > 1) return [0xFE, 0x26];
                _page = c[3];
                return [0xFF];
            case 0xE4:
                // Page 0 is the working page, page 1 the reference page in read-only memory.
                if (c[4] != 0 || c[2] != 1) return [0xFE, 0x23];
                _reference.CopyTo(_parameters, 0);
                return [0xFF];
            case 0xF9:
                if ((c[1] & 1) == 0) return [0xFE, 0x22];
                _stored = [.. _parameters];
                _storing = 3;
                return [0xFF];
            case 0xD7:
                if (U16(c, 2) > 1) return [0xFE, 0x22];
                _name = U16(c, 2) == 0 ? "Control"u8.ToArray() : "Slow"u8.ToArray();
                return [0xFF, 4, 1, (byte)_name.Length, (byte)(U16(c, 2) == 0 ? 10 : 100), 6, 0];
            case 0xF5:
                var part = _name[..Math.Min(c[1], _name.Length)];
                _name = _name[part.Length..];
                return [0xFF, .. part];
            case 0xF4: return InMemory(U32(c, 4), c[1]) && c[1] is > 0 and <= 7 ? [0xFF, .. Memory(U32(c, 4), c[1])] : [0xFE, 0x22];
            case 0xF6: _pointer = U32(c, 4); return [0xFF];
            case 0xF0:
                if (IsLocked) return [0xFE, 0x25];
                if (_page != 0) return [0xFE, 0x23];
                if (c[1] is 0 or > 6 || _pointer < Parameters || _pointer + c[1] > Parameters + _parameters.Length) return [0xFE, 0x23];
                c.AsSpan(2, c[1]).CopyTo(_parameters.AsSpan((int)(_pointer - Parameters)));
                _pointer += c[1];
                return [0xFF];
            case 0xDA: return [0xFF, 0x11, 1, 0, 2, 0, 0, 0];
            case 0xD9: return [0xFF, 1, 7, 1, 7, 0x52, 1, 0]; // Two-byte time in units of 100 us.
            case 0xD6: _odts.Clear(); _measuring = false; return [0xFF];
            case 0xD5: return U16(c, 2) == 1 ? [0xFF] : [0xFE, 0x30];
            case 0xD4: for (var i = 0; i < c[4]; i++) _odts.Add([]); return [0xFF];
            case 0xD3:
                if (c[4] >= _odts.Count) return [0xFE, 0x22];
                _odts[c[4]] = new (uint, int)[c[5]];
                return [0xFF];
            case 0xE2: _daqPointer = (c[4], c[5]); return [0xFF];
            case 0xE1:
                if (!InMemory(U32(c, 4), c[2])) return [0xFE, 0x22];
                _odts[_daqPointer.Odt][_daqPointer.Entry] = (U32(c, 4), c[2]);
                _daqPointer.Entry++;
                return [0xFF];
            case 0xE0: (_timestamps, _divider) = ((c[1] & 0x10) != 0, U16(c, 4) == 1 ? 10 : 1); return [0xFF];
            case 0xDE: return [0xFF, 0];
            case 0xDD: _measuring = c[1] == 1; return [0xFF];
            default: return [0xFE, 0x20];
        }
    }

    private void Simulate(double t)
    {
        var speed = 3000 + 2000 * Math.Sin(t);
        BinaryPrimitives.WriteSingleLittleEndian(_measurements, (float)speed);
        Put(_measurements, 4, (ushort)(short)(100 * Math.Sin(t + 1) * 10));
        _measurements[6] = (byte)(40 + 60 + 10 * Math.Sin(t / 10));
        _measurements[7] = (byte)(speed > 3000 ? 2 : 1);
        BinaryPrimitives.WriteUInt32LittleEndian(_measurements.AsSpan(8), (uint)_cycles);
    }

    private static bool InMemory(uint address, int size) =>
        address >= Measurements && address + size <= Measurements + 64 || address >= Parameters && address + size <= Parameters + 512;

    private byte[] Memory(uint address, int size) => address >= Parameters
        ? (_page == 0 ? _parameters : _reference).AsSpan((int)(address - Parameters), size).ToArray() : _measurements.AsSpan((int)(address - Measurements), size).ToArray();

    private static uint U32(byte[] c, int at) => BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(at));
    private static int U16(byte[] c, int at) => BinaryPrimitives.ReadUInt16LittleEndian(c.AsSpan(at));
    private static void Put(byte[] target, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(at), value);
}
