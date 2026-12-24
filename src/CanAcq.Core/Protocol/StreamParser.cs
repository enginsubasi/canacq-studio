namespace CanAcq.Core.Protocol;

/// <param name="Frame">The frame, without a time.</param>
/// <param name="BytesAfter">How many bytes of the same chunk arrived after this frame.</param>
public readonly record struct ParsedFrame(CanFrame Frame, int BytesAfter);

/// <summary>
/// Turns the adapter's byte stream into frames. Accepts both data encodings, any chunking,
/// and garbage between packets.
/// </summary>
public sealed class StreamParser
{
    private const int FixedLength = 20;
    private readonly byte[] _pending = new byte[FixedLength];
    private int _count;

    /// <summary>Bytes that did not belong to any valid packet.</summary>
    public long SkippedBytes { get; private set; }

    /// <summary>Packets that started correctly but were damaged.</summary>
    public long DamagedPackets { get; private set; }

    /// <summary>Valid 20-byte packets that are not data frames. Their meaning is undocumented.</summary>
    public long UnknownPackets { get; private set; }

    public event Action<byte[]>? UnknownPacketReceived;

    public void Reset() => _count = 0;

    public void Feed(ReadOnlySpan<byte> chunk, List<ParsedFrame> output)
    {
        for (var i = 0; i < chunk.Length; i++)
        {
            _pending[_count++] = chunk[i];
            // A rejected packet may contain the start of the next one, so rescan what is left.
            while (_count > 0 && TryConsume(chunk.Length - 1 - i, output)) { }
        }
    }

    /// <summary>Returns true if bytes were consumed and the rest needs another look.</summary>
    private bool TryConsume(int bytesAfter, List<ParsedFrame> output)
    {
        if (_pending[0] != 0xAA)
        {
            SkippedBytes++;
            Drop(1);
            return true;
        }
        if (_count < 2) return false;

        var type = _pending[1];
        if (type == 0x55) return TryConsumeFixed(bytesAfter, output);
        var length = type & 0x0F;
        if ((type & 0xC0) != 0xC0 || length > 8)
        {
            SkippedBytes++;
            Drop(1);
            return true;
        }

        var extended = (type & 0x20) != 0;
        var total = (extended ? 7 : 5) + length;
        if (_count < total) return false;
        var id = (uint)(_pending[2] | _pending[3] << 8);
        if (extended) id |= (uint)(_pending[4] << 16 | _pending[5] << 24);
        if (_pending[total - 1] != 0x55 || !IsValidId(id, extended)) return RejectPacket();

        Emit(id, extended, (type & 0x10) != 0, _pending.AsSpan(extended ? 6 : 4, length), bytesAfter, output);
        Drop(total);
        return true;
    }

    private bool TryConsumeFixed(int bytesAfter, List<ParsedFrame> output)
    {
        if (_count < FixedLength) return false;
        if (_pending[19] != FrameCodec.Checksum(_pending)) return RejectPacket();
        if (_pending[2] != 0x01)
        {
            UnknownPackets++;
            UnknownPacketReceived?.Invoke([.. _pending]);
            Drop(FixedLength);
            return true;
        }
        var extended = _pending[3] == 0x02;
        var id = BitConverter.ToUInt32(_pending, 5);
        var length = _pending[9];
        if (length > 8 || !IsValidId(id, extended)) return RejectPacket();
        Emit(id, extended, _pending[4] == 0x02, _pending.AsSpan(10, length), bytesAfter, output);
        Drop(FixedLength);
        return true;
    }

    private static bool IsValidId(uint id, bool extended) =>
        id <= (extended ? CanFrame.MaxExtendedId : CanFrame.MaxStandardId);

    private bool RejectPacket()
    {
        DamagedPackets++;
        SkippedBytes++;
        Drop(1);
        return true;
    }

    private static void Emit(uint id, bool extended, bool remote, ReadOnlySpan<byte> data, int bytesAfter, List<ParsedFrame> output)
    {
        var flags = extended ? FrameFlags.Extended : FrameFlags.None;
        var frame = remote ? CanFrame.CreateRemote(id, data.Length, flags) : CanFrame.Create(id, data, flags);
        output.Add(new ParsedFrame(frame, bytesAfter));
    }

    private void Drop(int bytes)
    {
        _count -= bytes;
        _pending.AsSpan(bytes, _count).CopyTo(_pending);
    }
}
