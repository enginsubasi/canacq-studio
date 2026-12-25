using System.Diagnostics;

namespace CanAcq.Core.Diagnostics;

/// <summary>The transport side of a simulated control unit. Derived classes decide what to answer.</summary>
public abstract class SimulatedUnit(DiagnosticAddress address, DiagnosticAddress? functional = null)
{
    private readonly IsoTpReceiver _receiver = new();
    private byte[] _sending = [];
    private int _frames;

    /// <summary>Set to make the unit ask for more time before it answers.</summary>
    public bool AnswersPendingFirst { get; set; }

    /// <summary>Frames that get lost on their way to the application, by their number since the start.</summary>
    public Func<int, bool>? Loses { get; set; }

    /// <summary>The last request, for tests.</summary>
    public byte[] LastRequest { get; private set; } = [];

    /// <summary>The services of all requests, for tests.</summary>
    public List<byte> Services { get; } = [];

    protected abstract byte[]? Answer(byte[] request);

    public IEnumerable<CanFrame> Receive(CanFrame frame)
    {
        var isFunctional = functional is { } f && frame.Id == f.Request;
        if (frame.IsExtended != address.Extended || frame.Id != address.Request && !isFunctional) return [];
        var data = new byte[8];
        var frames = Handle(data.AsSpan(0, frame.CopyData(data)).ToArray(), isFunctional);
        return frames.Where(_ => Loses?.Invoke(_frames++) != true).Select(d => CanFrame.Create(address.ResponseId, d, address.Extended ? FrameFlags.Extended : FrameFlags.None)).ToList();
    }

    private IEnumerable<byte[]> Handle(byte[] data, bool isFunctional)
    {
        switch (_receiver.Feed(data))
        {
            case IsoTpEvent.NeedsFlowControl:
                yield return IsoTp.FlowControl();
                break;
            case IsoTpEvent.FlowControl when _sending.Length > 0 && !isFunctional:
                var rest = _sending;
                _sending = [];
                for (var i = 0; i < IsoTp.ConsecutiveFrames(rest.Length); i++) yield return IsoTp.ConsecutiveFrame(rest, i);
                break;
            case IsoTpEvent.Complete:
                LastRequest = _receiver.Message;
                Services.Add(LastRequest[0]);
                var answer = Answer(LastRequest);
                if (answer == null) break;
                if (AnswersPendingFirst) yield return IsoTp.SingleFrame([0x7F, LastRequest[0], 0x78]);
                if (answer.Length <= 7) yield return IsoTp.SingleFrame(answer);
                else
                {
                    _sending = answer;
                    yield return IsoTp.FirstFrame(answer);
                }
                break;
        }
    }

    protected static byte[] Refuse(byte[] request, byte reason) => [0x7F, request[0], reason];
}

/// <summary>An engine controller for demonstrations and tests. It answers OBD-2 requests like a real one, including long answers.</summary>
public sealed class SimulatedEcu(uint responseId = 0x7E8, bool extended = false)
    : SimulatedUnit(DiagnosticAddress.FromResponse(responseId, extended), extended ? DiagnosticAddress.Obd29 : DiagnosticAddress.Obd11)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _cleared;

    /// <summary>With the engine off, the ignition is on and the vehicle stands still.</summary>
    public bool EngineRunning { get; init; } = true;

    protected override byte[]? Answer(byte[] request)
    {
        var parameter = request.Length > 1 ? request[1] : (byte)0;
        return request[0] switch
        {
            0x01 => LiveValues(request[1..]),
            0x02 => FreezeFrame(parameter),
            0x03 => _cleared ? [0x43, 0] : [0x43, 2, 0x03, 0x01, 0x04, 0x20],
            0x06 => MonitorResult(parameter),
            0x07 => _cleared ? [0x47, 0] : [0x47, 1, 0x01, 0x71],
            0x0A => [0x4A, 0],
            0x04 => EngineRunning ? Refuse(request, 0x22) : Clear(),
            0x09 when parameter == 0x00 => [0x49, 0x00, .. Supported(0x00, 0x02, 0x04, 0x06, 0x0A)],
            0x09 when parameter == 0x02 => [0x49, 0x02, 0x01, .. "SAMPLE00000000000"u8],
            0x09 when parameter == 0x04 => [0x49, 0x04, 0x01, .. "DEMO-ENGINE-0001"u8],
            0x09 when parameter == 0x06 => [0x49, 0x06, 0x01, 0x1A, 0x2B, 0x3C, 0x4D],
            0x09 when parameter == 0x0A => [0x49, 0x0A, 0x01, .. "ECM\0-EngineControl\0\0"u8],
            0x22 when request is [_, 0xF1, 0x90] => [0x62, 0xF1, 0x90, .. "SAMPLE00000000000"u8],
            0x22 when request is [_, 0xF1, 0x97] => [0x62, 0xF1, 0x97, .. "DemoEngine"u8],
            0x3E => [0x7E, 0x00],
            0x19 when parameter == 0x01 => [0x59, 0x01, 0x2F, 0x04, 0x00, (byte)(_cleared ? 0 : 1)],
            0x19 when parameter == 0x02 => _cleared ? [0x59, 0x02, 0x2F] : [0x59, 0x02, 0x2F, 0x03, 0x01, 0x00, 0x2F],
            0x14 => EngineRunning ? Refuse(request, 0x22) : ClearUds(),
            0x09 => null,
            _ => Refuse(request, (byte)(request[0] == 0x22 ? 0x31 : 0x11)),
        };
    }

    private byte[] Clear()
    {
        _cleared = true;
        return [0x44];
    }

    private byte[] ClearUds()
    {
        _cleared = true;
        return [0x54];
    }

    private byte[]? LiveValues(byte[] pids)
    {
        var values = pids.Select(p => (Pid: p, Value: LiveValue(p))).Where(v => v.Value != null).SelectMany(v => v.Value!.Prepend(v.Pid)).ToArray();
        return values.Length == 0 ? null : [0x41, .. values];
    }

    private byte[]? FreezeFrame(byte pid) => _cleared ? null : pid switch
    {
        0x00 => [0x42, 0x00, 0x00, .. Supported(0x00, 0x02, 0x04, 0x05, 0x0C, 0x0D)],
        0x02 => [0x42, 0x02, 0x00, 0x03, 0x01],
        0x04 => [0x42, 0x04, 0x00, 204],
        0x05 => [0x42, 0x05, 0x00, 130],
        0x0C => [0x42, 0x0C, 0x00, 0x32, 0x00],
        0x0D => [0x42, 0x0D, 0x00, 92],
        _ => null,
    };

    private byte[]? MonitorResult(byte monitor) => monitor switch
    {
        0x00 => [0x46, 0x00, .. Supported(0x00, 0x01, 0x20)],
        0x20 => [0x46, 0x20, .. Supported(0x20, 0x21, 0x40)],
        0x40 => [0x46, 0x40, .. Supported(0x40, 0x60)],
        0x60 => [0x46, 0x60, .. Supported(0x60, 0x80)],
        0x80 => [0x46, 0x80, .. Supported(0x80, 0xA0)],
        0xA0 => [0x46, 0xA0, .. Supported(0xA0, 0xA2, 0xA3)],
        0x01 => [0x46, 0x01, 0x01, 0x0A, 0x0E, 0x66, 0x00, 0x00, 0x1F, 0xFF],
        0x21 => [0x46, 0x21, 0x81, 0x04, 0x02, 0x9E, 0x03, 0x20, 0xFF, 0xFF],
        0xA2 => [0x46, 0xA2, 0x0B, 0x24, 0, 14, 0, 0, 0xFF, 0xFF, 0xA2, 0x0C, 0x24, 0, 31, 0, 0, 0xFF, 0xFF],
        0xA3 => [0x46, 0xA3, 0x0B, 0x24, 0, 0, 0, 0, 0xFF, 0xFF, 0xA3, 0x0C, 0x24, 0, 0, 0, 0, 0xFF, 0xFF],
        _ => null,
    };

    private byte[]? LiveValue(byte pid)
    {
        var t = EngineRunning ? _clock.Elapsed.TotalSeconds : 0;
        var rpm = EngineRunning ? (int)((1900 + 900 * Math.Sin(t * .6)) * 4) : 0;
        return pid switch
        {
            0x00 => Supported(0x00, 0x01, 0x04, 0x05, 0x0B, 0x0C, 0x0D, 0x0F, 0x10, 0x11, 0x20),
            0x20 => Supported(0x20, 0x2F, 0x40),
            0x40 => Supported(0x40, 0x42, 0x46, 0x5C),
            0x01 => _cleared ? [0, 0x77, 0xE5, 0xE5] : [0x82, 0x07, 0xE5, 0x81],
            0x04 => [(byte)(100 + 50 * Math.Sin(t * .6))],
            0x05 => [129],
            0x0B => [(byte)(60 + 20 * Math.Sin(t * .6))],
            0x0C => [(byte)(rpm >> 8), (byte)rpm],
            0x0D => [(byte)(EngineRunning ? 58 + 25 * Math.Sin(t * .2) : 0)],
            0x0F => [64],
            0x10 => [0x05, (byte)(120 + 100 * Math.Sin(t * .6))],
            0x11 => [(byte)(50 + 25 * Math.Sin(t * .6))],
            0x2F => [140],
            0x42 => [0x37, 0x6E],
            0x46 => [61],
            0x5C => [134],
            _ => null,
        };
    }

    private static byte[] Supported(int block, params int[] pids)
    {
        var bytes = new byte[4];
        foreach (var pid in pids)
        {
            var bit = pid - block - 1;
            bytes[bit / 8] |= (byte)(0x80 >> bit % 8);
        }
        return bytes;
    }
}

/// <summary>A control unit that speaks only UDS, with the addressing of Volkswagen Group vehicles.</summary>
public sealed class SimulatedUdsUnit(uint request, string systemName, params (uint Code, byte Status)[] codes)
    : SimulatedUnit(DiagnosticAddress.FromRequest(request))
{
    private List<(uint Code, byte Status)> _codes = [.. codes];
    private bool _extendedSession;

    /// <summary>Set to make the unit clear its codes only in the extended session.</summary>
    public bool ClearsOnlyInExtendedSession { get; init; }

    public bool IsInExtendedSession => _extendedSession;

    protected override byte[]? Answer(byte[] r)
    {
        switch (r[0])
        {
            case 0x3E: return [0x7E, 0x00];
            case 0x10 when r[1] is 0x01 or 0x03:
                _extendedSession = r[1] == 0x03;
                return [0x50, r[1], 0x00, 0x32, 0x01, 0xF4];
            case 0x22:
                var text = (r[1] << 8 | r[2]) switch { 0xF197 => systemName, 0xF187 => $"DEMO{request:X3}000A", 0xF189 => "0042", 0xF191 => $"DEMO{request:X3}000", 0xF19E => "EV_Demo", _ => null };
                return text == null ? Refuse(r, 0x31) : [0x62, r[1], r[2], .. System.Text.Encoding.ASCII.GetBytes(text)];
            case 0x19 when r[1] == 0x02:
                return [0x59, 0x02, 0xFF, .. _codes.Where(c => (c.Status & r[2]) != 0).SelectMany(c => new[] { (byte)(c.Code >> 16), (byte)(c.Code >> 8), (byte)c.Code, c.Status })];
            case 0x19 when r[1] == 0x06 && _codes.Any(c => c.Code == (uint)(r[2] << 16 | r[3] << 8 | r[4])):
                return [0x59, 0x06, r[2], r[3], r[4], 0x2F, 0x01, 0x03, 0x02, 0x28];
            case 0x19: return Refuse(r, 0x12);
            case 0x14:
                if (ClearsOnlyInExtendedSession && !_extendedSession) return Refuse(r, 0x7F);
                _codes = [];
                return [0x54];
            default: return Refuse(r, 0x11);
        }
    }

    /// <summary>A small vehicle for demonstrations.</summary>
    public static IReadOnlyList<SimulatedUdsUnit> Vehicle() =>
    [
        new(0x7E1, "DemoGearbox"),
        new(0x713, "DemoBrakes", (0x00C10D, 0x2F)),
        new(0x714, "DemoCluster", (0x05A250, 0x28), (0x011203, 0x50)) { ClearsOnlyInExtendedSession = true },
        new(0x715, "DemoAirbag"),
        new(0x710, "DemoGateway"),
        new(0x773, "DemoInfotainment", (0x00A1F2, 0x20)),
    ];
}
