using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace CanAcq.Core;

[Flags]
public enum FrameFlags : byte
{
    None = 0,
    Extended = 1,
    Remote = 2,

    /// <summary>Sent by this application to the adapter. This does not mean it reached the bus.</summary>
    Transmitted = 4,

    /// <summary>A bus error frame. The adapter does not report these; they come from imported recordings.</summary>
    Error = 8,
}

/// <summary>One classic CAN frame. The layout is stored on disk as is, so its size and order must not change.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1, Size = 24)]
public readonly record struct CanFrame
{
    public const uint MaxStandardId = 0x7FF;
    public const uint MaxExtendedId = 0x1FFFFFFF;

    /// <summary>Nanoseconds since the start of the measurement.</summary>
    public long TimeNs { get; init; }

    /// <summary>Data bytes; byte 0 is the least significant byte.</summary>
    public ulong Data { get; init; }

    public uint Id { get; init; }
    public byte Length { get; init; }
    public FrameFlags Flags { get; init; }

    /// <summary>Zero-based channel. Always 0 for the adapter; imported recordings may use others.</summary>
    public byte Channel { get; init; }

    public bool IsExtended => (Flags & FrameFlags.Extended) != 0;
    public bool IsRemote => (Flags & FrameFlags.Remote) != 0;
    public bool IsTransmitted => (Flags & FrameFlags.Transmitted) != 0;
    public bool IsError => (Flags & FrameFlags.Error) != 0;
    public double Seconds => TimeNs / 1e9;

    /// <summary>Identifies a message: the ID, with extended IDs kept apart from standard ones.</summary>
    public uint Key => IsExtended ? Id | 0x80000000u : Id;

    public byte this[int index] => (byte)(Data >> (8 * index));

    public static CanFrame Create(uint id, ReadOnlySpan<byte> data, FrameFlags flags = FrameFlags.None, long timeNs = 0)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(data.Length, 8);
        var extended = (flags & FrameFlags.Extended) != 0;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(id, extended ? MaxExtendedId : MaxStandardId);
        Span<byte> padded = stackalloc byte[8];
        padded.Clear();
        data.CopyTo(padded);
        return new CanFrame
        {
            Id = id,
            Length = (byte)data.Length,
            Data = BinaryPrimitives.ReadUInt64LittleEndian(padded),
            Flags = flags,
            TimeNs = timeNs,
        };
    }

    /// <summary>A remote frame carries a requested length but no data.</summary>
    public static CanFrame CreateRemote(uint id, int length, FrameFlags flags = FrameFlags.None)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)length, 8u);
        return Create(id, [], flags | FrameFlags.Remote) with { Length = (byte)length };
    }

    /// <summary>Copies the data bytes and returns how many there are. Remote frames have none.</summary>
    public int CopyData(Span<byte> destination)
    {
        var count = IsRemote ? 0 : Math.Min((int)Length, 8);
        for (var i = 0; i < count; i++) destination[i] = this[i];
        return count;
    }
}
