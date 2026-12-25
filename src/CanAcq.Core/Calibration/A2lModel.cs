using System.Buffers.Binary;
using System.Globalization;

namespace CanAcq.Core.Calibration;

public enum A2lDataType
{
    UByte,
    SByte,
    UWord,
    SWord,
    ULong,
    SLong,
    UInt64,
    Int64,
    Float32,
    Float64,
}

public static class A2lDataTypes
{
    public static int Size(this A2lDataType type) => type switch
    {
        A2lDataType.UByte or A2lDataType.SByte => 1,
        A2lDataType.UWord or A2lDataType.SWord => 2,
        A2lDataType.ULong or A2lDataType.SLong or A2lDataType.Float32 => 4,
        _ => 8,
    };

    public static double Read(this A2lDataType type, ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        Span<byte> b = stackalloc byte[8];
        bytes[..type.Size()].CopyTo(b);
        if (bigEndian) b[..type.Size()].Reverse();
        return type switch
        {
            A2lDataType.UByte => b[0],
            A2lDataType.SByte => (sbyte)b[0],
            A2lDataType.UWord => BinaryPrimitives.ReadUInt16LittleEndian(b),
            A2lDataType.SWord => BinaryPrimitives.ReadInt16LittleEndian(b),
            A2lDataType.ULong => BinaryPrimitives.ReadUInt32LittleEndian(b),
            A2lDataType.SLong => BinaryPrimitives.ReadInt32LittleEndian(b),
            A2lDataType.UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(b),
            A2lDataType.Int64 => BinaryPrimitives.ReadInt64LittleEndian(b),
            A2lDataType.Float32 => BinaryPrimitives.ReadSingleLittleEndian(b),
            _ => BinaryPrimitives.ReadDoubleLittleEndian(b),
        };
    }

    /// <summary>Encodes a raw value, rounded and limited to what the type can hold.</summary>
    public static byte[] Write(this A2lDataType type, double value, bool bigEndian)
    {
        var bytes = new byte[8];
        if (double.IsNaN(value)) value = 0;
        var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        switch (type)
        {
            case A2lDataType.Float32: BinaryPrimitives.WriteSingleLittleEndian(bytes, (float)value); break;
            case A2lDataType.Float64: BinaryPrimitives.WriteDoubleLittleEndian(bytes, value); break;
            case A2lDataType.UInt64: BinaryPrimitives.WriteUInt64LittleEndian(bytes, rounded <= 0 ? 0 : rounded >= ulong.MaxValue ? ulong.MaxValue : (ulong)rounded); break;
            case A2lDataType.Int64: BinaryPrimitives.WriteInt64LittleEndian(bytes, rounded >= long.MaxValue ? long.MaxValue : rounded <= long.MinValue ? long.MinValue : (long)rounded); break;
            default:
                var bits = type.Size() * 8;
                var signed = type is A2lDataType.SByte or A2lDataType.SWord or A2lDataType.SLong;
                var low = signed ? -Math.Pow(2, bits - 1) : 0;
                var high = Math.Pow(2, signed ? bits - 1 : bits) - 1;
                BinaryPrimitives.WriteInt64LittleEndian(bytes, (long)Math.Clamp(rounded, low, high));
                break;
        }
        var result = bytes[..type.Size()];
        if (bigEndian) Array.Reverse(result);
        return result;
    }
}

/// <summary>Converts between raw and physical values.</summary>
public sealed record A2lConversion
{
    public static A2lConversion Identical { get; } = new() { Name = "NO_COMPU_METHOD" };

    public required string Name { get; init; }
    public string Unit { get; init; } = "";
    public int Decimals { get; init; } = 3;

    /// <summary>physical = (Offset + Factor * raw) / (Denominator + RawFactor * raw)</summary>
    public double Factor { get; init; } = 1;

    public double Offset { get; init; }
    public double Denominator { get; init; } = 1;
    public double RawFactor { get; init; }
    public IReadOnlyDictionary<long, string> Names { get; init; } = new Dictionary<long, string>();

    /// <summary>False if the file uses a formula this application does not know. Such values are shown raw and cannot be written.</summary>
    public bool IsSupported { get; init; } = true;

    public double ToPhysical(double raw) => (Offset + Factor * raw) / (Denominator + RawFactor * raw);

    public double ToRaw(double physical) => (Offset - Denominator * physical) / (RawFactor * physical - Factor);

    public string Format(double physical) =>
        Names.Count > 0 && Names.TryGetValue((long)Math.Round(ToRaw(physical)), out var name) ? name : physical.ToString("F" + Decimals, CultureInfo.InvariantCulture);
}

public sealed record A2lMeasurement(
    string Name, string Comment, A2lDataType Type, A2lConversion Conversion, uint Address, byte Extension, bool BigEndian, ulong? BitMask, double Low, double High)
{
    public double Decode(ReadOnlySpan<byte> bytes)
    {
        var raw = Type.Read(bytes, BigEndian);
        if (BitMask is { } mask and not 0) raw = ((ulong)(long)raw & mask) >> System.Numerics.BitOperations.TrailingZeroCount(mask);
        return Conversion.ToPhysical(raw);
    }
}

public enum A2lShape
{
    Value,
    Curve,
    Map,
}

/// <summary>One axis: fixed points, or points stored in the ECU.</summary>
public sealed record A2lAxis(string Name, int Points, A2lConversion Conversion, double[]? Fixed, uint Address, A2lDataType Type, bool BigEndian);

/// <summary>A parameter, curve, or map that can be calibrated.</summary>
/// <param name="Address">Address of the first function value.</param>
/// <param name="ByColumn">Whether the values of one column are stored next to each other.</param>
public sealed record A2lCharacteristic(
    string Name, string Comment, A2lShape Shape, uint Address, byte Extension, A2lDataType Type, A2lConversion Conversion,
    double Low, double High, bool BigEndian, bool ByColumn, bool ReadOnly, IReadOnlyList<A2lAxis> Axes)
{
    public int Columns => Axes.Count > 0 ? Axes[0].Points : 1;
    public int Rows => Axes.Count > 1 ? Axes[1].Points : 1;
    public int Count => Columns * Rows;
    public int Bytes => Count * Type.Size();
    public bool CanWrite => !ReadOnly && Conversion.IsSupported;

    /// <summary>Position of a cell within the stored values.</summary>
    public int Index(int row, int column) => ByColumn ? column * Rows + row : row * Columns + column;
}

/// <summary>How to reach the ECU, if the file says so.</summary>
public sealed record A2lXcpOnCan(uint MasterId, uint SlaveId, bool Extended, int BitRate);

public sealed record A2lFile(
    string Path, string Module, IReadOnlyList<A2lMeasurement> Measurements, IReadOnlyList<A2lCharacteristic> Characteristics,
    A2lXcpOnCan? Xcp, bool BigEndian, IReadOnlyList<string> Warnings)
{
    /// <summary>Text in the ECU's memory that tells which software the file belongs to.</summary>
    public A2lIdentification? Identification { get; init; }
}

public sealed record A2lIdentification(uint Address, string Text);
