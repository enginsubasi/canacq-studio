namespace CanAcq.Core.Protocol;

/// <summary>Encodes frames in the adapter's variable-length format.</summary>
public static class FrameCodec
{
    public const int MaxEncodedLength = 15;

    public static int Encode(in CanFrame frame, Span<byte> destination)
    {
        var length = Math.Min((int)frame.Length, 8);
        destination[0] = 0xAA;
        destination[1] = (byte)(0xC0 | (frame.IsExtended ? 0x20 : 0) | (frame.IsRemote ? 0x10 : 0) | length);
        var idBytes = frame.IsExtended ? 4 : 2;
        for (var i = 0; i < idBytes; i++) destination[2 + i] = (byte)(frame.Id >> (8 * i));
        var position = 2 + idBytes;
        // The documented size includes the data bytes for every frame, so remote frames carry zeros.
        for (var i = 0; i < length; i++) destination[position++] = frame.IsRemote ? (byte)0 : frame[i];
        destination[position++] = 0x55;
        return position;
    }

    public static byte[] Encode(in CanFrame frame)
    {
        Span<byte> buffer = stackalloc byte[MaxEncodedLength];
        return buffer[..Encode(frame, buffer)].ToArray();
    }

    /// <summary>Sum of bytes 2 to 18 of a 20-byte packet.</summary>
    internal static byte Checksum(ReadOnlySpan<byte> packet)
    {
        var sum = 0;
        for (var i = 2; i < 19; i++) sum += packet[i];
        return (byte)sum;
    }
}
