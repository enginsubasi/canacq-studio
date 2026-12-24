using System.Diagnostics;

namespace CanAcq.Core.Diagnostics;

/// <summary>An engine controller for demonstrations and tests. It answers OBD-2 requests like a real one, including long answers.</summary>
public sealed class SimulatedEcu(uint responseId = 0x7E8, bool extended = false)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly IsoTpReceiver _receiver = new();
    private byte[] _sending = [];
    private bool _cleared;

    /// <summary>Set to make the ECU ask for more time before it answers.</summary>
    public bool AnswersPendingFirst { get; set; }

    /// <summary>The last long request, for tests.</summary>
    public byte[] LastRequest { get; private set; } = [];

    private DiagnosticAddress Physical => DiagnosticAddress.FromResponse(responseId, extended);
    private DiagnosticAddress Functional => extended ? DiagnosticAddress.Obd29 : DiagnosticAddress.Obd11;

    public IEnumerable<CanFrame> Receive(CanFrame frame)
    {
        if (frame.IsExtended != extended || (frame.Id != Physical.Request && frame.Id != Functional.Request)) yield break;
        var data = new byte[8];
        var count = frame.CopyData(data);
        switch (_receiver.Feed(data.AsSpan(0, count)))
        {
            case IsoTpEvent.NeedsFlowControl:
                yield return Frame(IsoTp.FlowControl());
                break;
            case IsoTpEvent.FlowControl when _sending.Length > 0 && frame.Id == Physical.Request:
                var rest = _sending;
                _sending = [];
                for (var i = 0; i < IsoTp.ConsecutiveFrames(rest.Length); i++) yield return Frame(IsoTp.ConsecutiveFrame(rest, i));
                break;
            case IsoTpEvent.Complete:
                LastRequest = _receiver.Message;
                var answer = Answer(_receiver.Message);
                if (answer == null) break;
                if (AnswersPendingFirst) yield return Frame(IsoTp.SingleFrame([0x7F, _receiver.Message[0], 0x78]));
                if (answer.Length <= 7) yield return Frame(IsoTp.SingleFrame(answer));
                else
                {
                    _sending = answer;
                    yield return Frame(IsoTp.FirstFrame(answer));
                }
                break;
        }
    }

    private CanFrame Frame(byte[] data) => CanFrame.Create(responseId, data, extended ? FrameFlags.Extended : FrameFlags.None);

    private byte[]? Answer(byte[] request)
    {
        var parameter = request.Length > 1 ? request[1] : (byte)0;
        return request[0] switch
        {
            0x01 => LiveValue(parameter) is { } value ? [0x41, parameter, .. value] : null,
            0x03 => _cleared ? [0x43, 0] : [0x43, 2, 0x03, 0x01, 0x04, 0x20],
            0x07 => _cleared ? [0x47, 0] : [0x47, 1, 0x01, 0x71],
            0x0A => [0x4A, 0],
            0x04 => Clear(),
            0x09 when parameter == 0x02 => [0x49, 0x02, 0x01, .. "SAMPLE00000000000"u8],
            0x22 when request is [_, 0xF1, 0x90] => [0x62, 0xF1, 0x90, .. "SAMPLE00000000000"u8],
            0x01 or 0x09 => null,
            _ => [0x7F, request[0], (byte)(request[0] == 0x22 ? 0x31 : 0x11)],
        };
    }

    private byte[] Clear()
    {
        _cleared = true;
        return [0x44];
    }

    private byte[]? LiveValue(byte pid)
    {
        var t = _clock.Elapsed.TotalSeconds;
        var rpm = (int)((1900 + 900 * Math.Sin(t * .6)) * 4);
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
            0x0D => [(byte)(58 + 25 * Math.Sin(t * .2))],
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
