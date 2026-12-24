using System.Buffers.Binary;
using System.Globalization;

namespace CanAcq.Core.Databases;

public enum SignalKind
{
    Unsigned,
    Signed,
    Float,
    Double,
}

/// <summary>Describes where a signal sits in a frame and how its raw value converts to a physical one.</summary>
public sealed record SignalDefinition
{
    public required string Name { get; init; }

    /// <summary>Start bit as written in the DBC file: the least significant bit for Intel, the most significant for Motorola.</summary>
    public required int StartBit { get; init; }

    public required int Length { get; init; }
    public bool Motorola { get; init; }
    public SignalKind Kind { get; init; }
    public double Factor { get; init; } = 1;
    public double Offset { get; init; }
    public double Minimum { get; init; }
    public double Maximum { get; init; }
    public string Unit { get; init; } = "";
    public string Comment { get; init; } = "";
    public IReadOnlyDictionary<long, string> ValueNames { get; init; } = new Dictionary<long, string>();

    /// <summary>True for the signal that selects which multiplexed signals are present.</summary>
    public bool IsMultiplexor { get; init; }

    /// <summary>The multiplexor value for which this signal is present, or null if it always is.</summary>
    public int? MultiplexValue { get; init; }

    /// <summary>Number of data bytes needed to hold the signal.</summary>
    public int RequiredBytes => Motorola ? (MotorolaPosition + Length + 7) / 8 : (StartBit + Length + 7) / 8;

    public bool IsValid => Length is > 0 and <= 64 && StartBit >= 0 && RequiredBytes <= 8 && Factor != 0
        && (Kind != SignalKind.Float || Length == 32) && (Kind != SignalKind.Double || Length == 64);

    /// <summary>Bit position counted from the most significant bit of byte 0.</summary>
    private int MotorolaPosition => 8 * (StartBit / 8) + (7 - StartBit % 8);

    private ulong Mask => Length == 64 ? ulong.MaxValue : (1UL << Length) - 1;

    public ulong ExtractRaw(ulong data) => Motorola
        ? BinaryPrimitives.ReverseEndianness(data) >> (64 - MotorolaPosition - Length) & Mask
        : data >> StartBit & Mask;

    public ulong InsertRaw(ulong data, ulong raw)
    {
        raw &= Mask;
        if (!Motorola) return data & ~(Mask << StartBit) | raw << StartBit;
        var shift = 64 - MotorolaPosition - Length;
        var reversed = BinaryPrimitives.ReverseEndianness(data);
        return BinaryPrimitives.ReverseEndianness(reversed & ~(Mask << shift) | raw << shift);
    }

    public double ToPhysical(ulong raw) => Factor * Kind switch
    {
        SignalKind.Signed => SignExtend(raw),
        SignalKind.Float => BitConverter.UInt32BitsToSingle((uint)raw),
        SignalKind.Double => BitConverter.UInt64BitsToDouble(raw),
        _ => raw,
    } + Offset;

    /// <summary>Converts to a raw value, limited to what the signal can hold.</summary>
    public ulong ToRaw(double physical)
    {
        var value = (physical - Offset) / Factor;
        if (double.IsNaN(value)) value = 0;
        switch (Kind)
        {
            case SignalKind.Float: return BitConverter.SingleToUInt32Bits((float)value);
            case SignalKind.Double: return BitConverter.DoubleToUInt64Bits(value);
        }
        value = Math.Round(value, MidpointRounding.AwayFromZero);
        if (Kind == SignalKind.Signed)
        {
            var limit = Math.Pow(2, Length - 1);
            if (value >= limit) return Mask >> 1;
            return (ulong)(long)Math.Max(value, -limit) & Mask;
        }
        if (value <= 0) return 0;
        return value >= Math.Pow(2, Length) ? Mask : (ulong)value;
    }

    public string? NameOf(ulong raw) =>
        ValueNames.Count > 0 && ValueNames.TryGetValue(Kind == SignalKind.Signed ? SignExtend(raw) : (long)raw, out var name)
            ? name
            : null;

    /// <summary>Formats a physical value with as many decimals as the factor justifies.</summary>
    public string Format(double physical)
    {
        if (Kind is SignalKind.Float or SignalKind.Double) return physical.ToString("G6", CultureInfo.InvariantCulture);
        return physical.ToString("F" + Decimals, CultureInfo.InvariantCulture);
    }

    private int Decimals => Math.Max(CountDecimals(Factor), CountDecimals(Offset));

    private static int CountDecimals(double value)
    {
        for (var digits = 0; digits < 6; digits++)
            if (Math.Abs(value - Math.Round(value, digits)) < 1e-9) return digits;
        return 6;
    }

    private long SignExtend(ulong raw) => (long)(raw << (64 - Length)) >> (64 - Length);
}

public readonly record struct SignalValue(SignalDefinition Signal, ulong Raw)
{
    public double Physical => Signal.ToPhysical(Raw);
    public string? Name => Signal.NameOf(Raw);
    public string Text => Name ?? Signal.Format(Physical);
}

public sealed record MessageDefinition
{
    public required uint Id { get; init; }
    public bool IsExtended { get; init; }
    public required string Name { get; init; }
    public required int Length { get; init; }
    public string Transmitter { get; init; } = "";
    public string Comment { get; init; } = "";

    /// <summary>Expected cycle time, or 0 if the database does not state one.</summary>
    public int CycleMs { get; init; }

    public required IReadOnlyList<SignalDefinition> Signals { get; init; }
    public uint Key => IsExtended ? Id | 0x80000000u : Id;

    /// <summary>Reads a signal. Returns false if this frame does not contain it.</summary>
    public bool TryDecode(in CanFrame frame, SignalDefinition signal, out SignalValue value)
    {
        value = default;
        if (frame.IsRemote || frame.IsError || !signal.IsValid || signal.RequiredBytes > frame.Length) return false;
        if (signal.MultiplexValue is { } expected)
        {
            var selector = Signals.FirstOrDefault(s => s.IsMultiplexor);
            if (selector == null || !selector.IsValid || selector.RequiredBytes > frame.Length) return false;
            if (selector.ExtractRaw(frame.Data) != (ulong)expected) return false;
        }
        value = new SignalValue(signal, signal.ExtractRaw(frame.Data));
        return true;
    }

    public IEnumerable<SignalValue> Decode(CanFrame frame)
    {
        foreach (var signal in Signals)
            if (TryDecode(frame, signal, out var value)) yield return value;
    }

    public CanFrame CreateFrame() => CanFrame.Create(
        Id, new byte[Math.Min(Length, 8)], IsExtended ? FrameFlags.Extended : FrameFlags.None);
}
