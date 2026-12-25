namespace CanAcq.Core.Diagnostics;

/// <summary>Puts payloads into CAN frames according to ISO 15765-2 with normal addressing.</summary>
public static class IsoTp
{
    public const int MaximumLength = 4095;
    private const byte Padding = 0x00;

    public static byte[] SingleFrame(ReadOnlySpan<byte> payload)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(payload.Length, 7);
        return Pad([(byte)payload.Length, .. payload]);
    }

    public static byte[] FirstFrame(ReadOnlySpan<byte> payload) =>
        [(byte)(0x10 | payload.Length >> 8), (byte)payload.Length, .. payload[..6]];

    /// <param name="index">Zero-based number of the consecutive frame.</param>
    public static byte[] ConsecutiveFrame(ReadOnlySpan<byte> payload, int index)
    {
        var rest = payload[(6 + 7 * index)..];
        return Pad([(byte)(0x20 | (index + 1 & 0x0F)), .. rest[..Math.Min(7, rest.Length)]]);
    }

    public static int ConsecutiveFrames(int payloadLength) => payloadLength <= 7 ? 0 : (payloadLength - 6 + 6) / 7;

    /// <summary>Tells the sender to continue, with a pause of so many milliseconds between frames.</summary>
    public static byte[] FlowControl(byte pauseMs = 0) => Pad([0x30, 0, pauseMs]);

    /// <summary>Pause between consecutive frames that a flow control frame asks for.</summary>
    public static TimeSpan SeparationTime(byte value) => value switch
    {
        <= 0x7F => TimeSpan.FromMilliseconds(value),
        >= 0xF1 and <= 0xF9 => TimeSpan.FromMicroseconds(100 * (value - 0xF0)),
        _ => TimeSpan.FromMilliseconds(127),
    };

    private static byte[] Pad(byte[] data)
    {
        var padded = new byte[8];
        Array.Fill(padded, Padding);
        data.CopyTo(padded, 0);
        return padded;
    }
}

public enum IsoTpEvent
{
    None,
    Complete,

    /// <summary>A long message started; the receiver must answer with flow control.</summary>
    NeedsFlowControl,
    FlowControl,
    Broken,
}

/// <summary>Reassembles the messages of one sender.</summary>
public sealed class IsoTpReceiver
{
    private byte[] _buffer = [];
    private int _received;
    private int _next;

    public byte[] Message { get; private set; } = [];
    public bool IsReceiving => _received < _buffer.Length;

    public IsoTpEvent Feed(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return IsoTpEvent.None;
        switch (data[0] >> 4)
        {
            case 0:
                var length = data[0] & 0x0F;
                if (length == 0 || length > data.Length - 1) return IsoTpEvent.None;
                Message = data.Slice(1, length).ToArray();
                Reset();
                return IsoTpEvent.Complete;
            case 1:
                if (data.Length < 8) return IsoTpEvent.None;
                var total = (data[0] & 0x0F) << 8 | data[1];
                if (total < 8) return IsoTpEvent.None;
                _buffer = new byte[total];
                data[2..8].CopyTo(_buffer);
                _received = 6;
                _next = 1;
                return IsoTpEvent.NeedsFlowControl;
            case 2:
                if (!IsReceiving) return IsoTpEvent.None;
                if ((data[0] & 0x0F) != _next)
                {
                    Reset();
                    return IsoTpEvent.Broken;
                }
                var count = Math.Min(data.Length - 1, _buffer.Length - _received);
                data.Slice(1, count).CopyTo(_buffer.AsSpan(_received));
                _received += count;
                _next = _next + 1 & 0x0F;
                if (IsReceiving) return IsoTpEvent.None;
                Message = _buffer;
                Reset();
                return IsoTpEvent.Complete;
            case 3:
                return IsoTpEvent.FlowControl;
            default:
                return IsoTpEvent.None;
        }
    }

    private void Reset() => (_buffer, _received) = ([], 0);
}
