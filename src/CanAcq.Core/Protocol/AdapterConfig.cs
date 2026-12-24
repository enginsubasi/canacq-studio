namespace CanAcq.Core.Protocol;

/// <summary>Values verified on hardware. The vendor wiki swaps silent and loopback; see docs/device/protocol.md.</summary>
public enum CanMode : byte
{
    Normal = 0,
    Loopback = 1,
    Silent = 2,
    LoopbackSilent = 3,
}

public enum CanBitRate : byte
{
    Kbps1000 = 0x01,
    Kbps800 = 0x02,
    Kbps500 = 0x03,
    Kbps400 = 0x04,
    Kbps250 = 0x05,
    Kbps200 = 0x06,
    Kbps125 = 0x07,
    Kbps100 = 0x08,
    Kbps50 = 0x09,
    Kbps20 = 0x0A,
    Kbps10 = 0x0B,
    Kbps5 = 0x0C,
}

public static class CanBitRates
{
    public static IReadOnlyList<CanBitRate> All { get; } = Enum.GetValues<CanBitRate>();

    public static int BitsPerSecond(this CanBitRate rate) => rate switch
    {
        CanBitRate.Kbps1000 => 1_000_000,
        CanBitRate.Kbps800 => 800_000,
        CanBitRate.Kbps500 => 500_000,
        CanBitRate.Kbps400 => 400_000,
        CanBitRate.Kbps250 => 250_000,
        CanBitRate.Kbps200 => 200_000,
        CanBitRate.Kbps125 => 125_000,
        CanBitRate.Kbps100 => 100_000,
        CanBitRate.Kbps50 => 50_000,
        CanBitRate.Kbps20 => 20_000,
        CanBitRate.Kbps10 => 10_000,
        CanBitRate.Kbps5 => 5_000,
        _ => throw new ArgumentOutOfRangeException(nameof(rate)),
    };
}

/// <summary>The adapter's 20-byte configuration command.</summary>
public sealed record AdapterConfig
{
    public CanBitRate BitRate { get; init; } = CanBitRate.Kbps500;
    public CanMode Mode { get; init; } = CanMode.Silent;
    public bool ExtendedFrames { get; init; }
    public uint FilterId { get; init; }
    public uint FilterMask { get; init; }
    public bool AutoRetransmit { get; init; } = true;

    /// <summary>True when frames sent in this mode can reach the bus.</summary>
    public bool CanDriveBus => Mode is CanMode.Normal or CanMode.Loopback;

    public byte[] ToBytes()
    {
        var bytes = new byte[20];
        bytes[0] = 0xAA;
        bytes[1] = 0x55;
        bytes[2] = 0x12;
        bytes[3] = (byte)BitRate;
        bytes[4] = (byte)(ExtendedFrames ? 2 : 1);
        BitConverter.TryWriteBytes(bytes.AsSpan(5), FilterId);
        BitConverter.TryWriteBytes(bytes.AsSpan(9), FilterMask);
        bytes[13] = (byte)Mode;
        bytes[14] = (byte)(AutoRetransmit ? 0 : 1);
        bytes[19] = FrameCodec.Checksum(bytes);
        return bytes;
    }
}
