using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using CanAcq.Core.Device;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Calibration;

public sealed class XcpException(string message, byte code = 0) : IOException(message)
{
    public byte Code { get; } = code;

    public static string Describe(byte code) => code switch
    {
        0x00 => "Synchronized", 0x10 => "Busy", 0x11 => "Measurement is active", 0x12 => "Programming is active", 0x20 => "Command not supported",
        0x21 => "Command syntax", 0x22 => "Value out of range", 0x23 => "Memory is write protected", 0x24 => "Access denied",
        0x25 => "Locked: the ECU requires seed and key", 0x26 => "Calibration page not available", 0x27 => "Calibration mode not available",
        0x30 => "Too little memory for the measurement", 0x31 => "Verification failed", _ => $"Error 0x{code:X2}",
    };
}

/// <param name="Resources">Bit 0 calibration, bit 2 measurement lists, bit 4 programming.</param>
public sealed record XcpSlaveInformation(byte Resources, byte Protected, bool BigEndian, int MaxCommand, int MaxData)
{
    public bool HasDaq => (Resources & 4) != 0;
    public bool IsCalibrationLocked => (Protected & 1) != 0;
    public bool IsDaqLocked => (Protected & 4) != 0;
}

/// <summary>One value to measure continuously.</summary>
public sealed record XcpDaqEntry(uint Address, byte Extension, int Size, Action<long, ReadOnlyMemory<byte>> Received);

/// <summary>
/// XCP on CAN. Commands block until the slave answers, so call them from a background thread. Writing is
/// refused until <see cref="WritingAllowed"/> is set.
/// </summary>
public sealed class XcpMaster : FrameFollower
{
    private readonly Measurement _measurement;
    private readonly uint _masterId;
    private readonly uint _slaveId;
    private readonly FrameFlags _flags;
    private readonly BlockingCollection<byte[]> _answers = [];
    private readonly object _commandGate = new();
    private volatile DaqConfiguration? _daq;

    private sealed record Odt(bool First, int DaqList, (XcpDaqEntry Entry, int Offset)[] Entries, int Bytes);

    private sealed class DaqConfiguration
    {
        public required Dictionary<byte, Odt> Odts;
        public required int TimestampBytes;
        public required double TimestampNs;
        public long Ticks;
        public uint LastRaw;
        public long OffsetNs = long.MaxValue;
        public long CurrentNs;
        public int ExpectedPid = -1;
    }

    public XcpMaster(Measurement measurement, uint masterId, uint slaveId, bool extended) : base(measurement.Frames, measurement.Frames.Count)
    {
        (_measurement, _masterId, _slaveId) = (measurement, masterId, slaveId);
        _flags = extended ? FrameFlags.Extended : FrameFlags.None;
    }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMilliseconds(500);
    public XcpSlaveInformation? Slave { get; private set; }

    /// <summary>Off by default. Every write checks this.</summary>
    public bool WritingAllowed { get; set; }

    public long DaqFrames { get; private set; }

    /// <summary>Measurement frames that arrived out of order, which means that some are missing.</summary>
    public long DaqGaps { get; private set; }

    /// <summary>True if the times of measured values come from the ECU and not from this computer.</summary>
    public bool HasEcuTimestamps => _daq is { TimestampBytes: > 0 };

    protected override bool ReactsImmediately => true;

    // Commands

    public XcpSlaveInformation Connect()
    {
        // A slave left connected by an earlier session answers as well, so this needs no special case.
        var answer = Command([0xFF, 0x00]);
        if (answer.Length < 8) throw new XcpException("The answer to CONNECT is too short.");
        var bigEndian = (answer[2] & 1) != 0;
        if ((answer[2] >> 1 & 3) != 0) throw new XcpException("ECUs that address words instead of bytes are not supported.");
        var maxData = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(4)) : BinaryPrimitives.ReadUInt16LittleEndian(answer.AsSpan(4));
        Slave = new XcpSlaveInformation(answer[1], 0, bigEndian, answer[3], maxData);
        var status = Command([0xFD]);
        Slave = Slave with { Protected = status.Length > 2 ? status[2] : (byte)0 };
        return Slave;
    }

    public void Disconnect()
    {
        if (Slave == null) return;
        try
        {
            if (_daq != null) StopDaq();
            Command([0xFE]);
        }
        catch (Exception e) when (e is XcpException or InvalidOperationException) { /* The slave notices the silence. */ }
        Slave = null;
    }

    public byte[] Read(uint address, byte extension, int length)
    {
        var result = new byte[length];
        var chunk = Math.Min(7, Connected().MaxCommand - 1);
        for (var at = 0; at < length; at += chunk)
        {
            var count = Math.Min(chunk, length - at);
            var answer = Command([0xF4, (byte)count, 0, extension, .. Address(address + (uint)at)]);
            if (answer.Length < 1 + count) throw new XcpException("The ECU returned too few bytes.");
            answer.AsSpan(1, count).CopyTo(result.AsSpan(at));
        }
        return result;
    }

    /// <summary>Writes to the ECU's memory and reads it back to make sure.</summary>
    public void Write(uint address, byte extension, byte[] data)
    {
        if (!WritingAllowed) throw new InvalidOperationException("Writing to the ECU is locked.");
        var chunk = Math.Min(6, Connected().MaxCommand - 2);
        lock (_commandGate)
        {
            Command([0xF6, 0, 0, extension, .. Address(address)]);
            for (var at = 0; at < data.Length; at += chunk)
            {
                var count = Math.Min(chunk, data.Length - at);
                Command([0xF0, (byte)count, .. data.AsSpan(at, count)]);
            }
        }
        if (!Read(address, extension, data.Length).AsSpan().SequenceEqual(data))
            throw new XcpException("The ECU holds other values than were written. It may be protected or change the parameter itself.");
    }

    // Measurement lists

    /// <summary>Lets the ECU send values by itself on one of its events.</summary>
    public void StartDaq(IReadOnlyList<XcpDaqEntry> entries, ushort eventChannel, byte prescaler = 1)
    {
        var slave = Connected();
        if (!slave.HasDaq) throw new XcpException("The ECU does not offer measurement lists.");
        if (entries.Count == 0) throw new ArgumentException("Choose at least one value.");
        StopDaq();
        var processor = Command([0xDA]);
        if ((processor[1] & 1) == 0) throw new XcpException("Only ECUs with configurable measurement lists are supported.");
        if ((processor[7] >> 6) != 0) throw new XcpException("The ECU uses an unsupported way to mark measurement frames.");
        var resolution = Command([0xD9]);
        var (timestampBytes, timestampNs) = (0, 0.0);
        if ((processor[1] & 0x10) != 0 && (resolution[5] & 7) is 1 or 2 or 4)
        {
            timestampBytes = resolution[5] & 7;
            timestampNs = Math.Pow(10, resolution[5] >> 4) * Word(resolution.AsSpan(6));
        }

        // Pack the values into frames. Only the first frame of a cycle carries the time.
        var frames = new List<List<(XcpDaqEntry Entry, int Offset)>> { new() };
        var used = 1 + timestampBytes;
        foreach (var entry in entries.OrderByDescending(e => e.Size))
        {
            if (entry.Size > Math.Min(7, (int)resolution[2])) throw new XcpException($"Values of {entry.Size} bytes cannot be measured on this ECU.");
            if (used + entry.Size > Math.Min(8, slave.MaxData))
            {
                frames.Add([]);
                used = 1;
            }
            frames[^1].Add((entry, used));
            used += entry.Size;
        }
        // The first frame may stay empty if the time leaves too little room.
        frames.RemoveAll(f => f.Count == 0 && frames.IndexOf(f) > 0);
        if (frames[0].Count == 0) throw new XcpException("The ECU's timestamps leave no room for values of this size.");

        lock (_commandGate)
        {
            Command([0xD6]);
            Command([0xD5, 0, .. Word(1)]);
            Command([0xD4, 0, .. Word(0), (byte)frames.Count]);
            for (var odt = 0; odt < frames.Count; odt++) Command([0xD3, 0, .. Word(0), (byte)odt, (byte)frames[odt].Count]);
            for (var odt = 0; odt < frames.Count; odt++)
            {
                Command([0xE2, 0, .. Word(0), (byte)odt, 0]);
                foreach (var (entry, _) in frames[odt]) Command([0xE1, 0xFF, (byte)entry.Size, entry.Extension, .. Address(entry.Address)]);
            }
            Command([0xE0, (byte)(timestampBytes > 0 ? 0x10 : 0), .. Word(0), .. Word(eventChannel), prescaler, 0]);
            var first = Command([0xDE, 2, .. Word(0)]);
            var firstPid = first.Length > 1 ? first[1] : (byte)0;
            _daq = new DaqConfiguration
            {
                Odts = frames.Select((f, i) => (Pid: (byte)(firstPid + i), Odt: new Odt(i == 0, 0, [.. f], f.Max(e => e.Offset + e.Entry.Size)))).ToDictionary(x => x.Pid, x => x.Odt),
                TimestampBytes = timestampBytes, TimestampNs = timestampNs,
            };
            Command([0xDD, 1]);
        }
    }

    public void StopDaq()
    {
        if (_daq == null) return;
        Command([0xDD, 0]);
        _daq = null;
    }

    // Transport

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        foreach (ref readonly var frame in frames)
        {
            if (frame.IsTransmitted || frame.Id != _slaveId || frame.IsExtended != ((_flags & FrameFlags.Extended) != 0) || frame.Length == 0) continue;
            var data = new byte[8];
            data = data[..frame.CopyData(data)];
            if (data[0] >= 0xFE) _answers.Add(data);
            else if (data[0] < 0xFC && _daq is { } daq) Measure(daq, data, frame.TimeNs);
        }
    }

    private void Measure(DaqConfiguration daq, byte[] data, long hostNs)
    {
        if (!daq.Odts.TryGetValue(data[0], out var odt) || data.Length < odt.Bytes) return;
        DaqFrames++;
        if (daq.ExpectedPid >= 0 && daq.ExpectedPid != data[0]) DaqGaps++;
        daq.ExpectedPid = daq.Odts.ContainsKey((byte)(data[0] + 1)) ? data[0] + 1 : data[0] - daq.Odts.Count + 1;
        if (odt.First) daq.CurrentNs = daq.TimestampBytes > 0 ? EcuTime(daq, data, hostNs) : hostNs;
        foreach (var (entry, offset) in odt.Entries) entry.Received(daq.CurrentNs, data.AsMemory(offset, entry.Size));
    }

    /// <summary>
    /// Places the ECU's clock on the time axis of the measurement. The smallest delay seen so far is the
    /// best estimate of the offset, because transport can only add time.
    /// </summary>
    private long EcuTime(DaqConfiguration daq, byte[] data, long hostNs)
    {
        var raw = daq.TimestampBytes switch
        {
            1 => data[1], 2 => (uint)Word(data.AsSpan(1)),
            _ => Slave!.BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(1)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(1)),
        };
        var modulus = 1L << (8 * daq.TimestampBytes);
        if (daq.OffsetNs == long.MaxValue) daq.Ticks = raw;
        else daq.Ticks += ((long)raw - daq.LastRaw + modulus) % modulus;
        daq.LastRaw = raw;
        var ecuNs = (long)(daq.Ticks * daq.TimestampNs);
        daq.OffsetNs = Math.Min(daq.OffsetNs, hostNs - ecuNs);
        return ecuNs + daq.OffsetNs;
    }

    private XcpSlaveInformation Connected() => Slave ?? throw new InvalidOperationException("Connect to the ECU first.");

    private byte[] Command(byte[] command)
    {
        lock (_commandGate)
        {
            while (_answers.TryTake(out _)) { }
            var padded = new byte[8];
            command.CopyTo(padded, 0);
            _measurement.Send(CanFrame.Create(_masterId, padded, _flags));
            var clock = Stopwatch.StartNew();
            if (!_answers.TryTake(out var answer, Timeout)) throw new XcpException($"The ECU did not answer within {clock.ElapsedMilliseconds} ms.");
            if (answer[0] == 0xFF) return answer;
            var code = answer.Length > 1 ? answer[1] : (byte)0xFF;
            throw new XcpException(XcpException.Describe(code) + $" (command 0x{command[0]:X2})", code);
        }
    }

    private byte[] Address(uint value)
    {
        var bytes = BitConverter.GetBytes(value);
        if (Slave!.BigEndian) Array.Reverse(bytes);
        return bytes;
    }

    private byte[] Word(int value) => Slave!.BigEndian ? [(byte)(value >> 8), (byte)value] : [(byte)value, (byte)(value >> 8)];

    private int Word(ReadOnlySpan<byte> bytes) => Slave!.BigEndian ? bytes[0] << 8 | bytes[1] : bytes[0] | bytes[1] << 8;
}
