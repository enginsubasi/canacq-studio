using System.Text.Json;

namespace CanAcq.Core.Calibration;

/// <summary>The values of one parameter with its axes, in physical units.</summary>
public sealed record CharacteristicValues(double[] Values, IReadOnlyList<double[]> Axes)
{
    public double At(A2lCharacteristic c, int row, int column) => Values[c.Index(row, column)];
}

/// <summary>Reads and writes parameters in physical units.</summary>
public sealed class CharacteristicAccess(XcpMaster master)
{
    public CharacteristicValues Read(A2lCharacteristic c)
    {
        var values = Decode(master.Read(c.Address, c.Extension, c.Bytes), c.Type, c.BigEndian, c.Conversion);
        return new CharacteristicValues(values, [.. c.Axes.Select(a => a.Fixed ?? Decode(master.Read(a.Address, c.Extension, a.Points * a.Type.Size()), a.Type, a.BigEndian, a.Conversion))]);
    }

    /// <summary>Writes only the cells that differ from what the ECU holds. Returns the values as stored.</summary>
    /// <exception cref="ArgumentException">A value is outside the limits of the parameter.</exception>
    public double[] Write(A2lCharacteristic c, double[] values)
    {
        if (!c.CanWrite) throw new InvalidOperationException($"{c.Name} cannot be written.");
        if (values.Length != c.Count) throw new ArgumentException("The number of values does not match.");
        var tolerance = 1e-9 * Math.Max(1, Math.Abs(c.High));
        if (values.Any(v => !(v >= c.Low - tolerance && v <= c.High + tolerance))) throw new ArgumentException($"{c.Name} must stay between {c.Low} and {c.High}.");
        var size = c.Type.Size();
        var current = master.Read(c.Address, c.Extension, c.Bytes);
        var wanted = values.SelectMany(v => c.Type.Write(c.Conversion.ToRaw(v), c.BigEndian)).ToArray();
        for (var i = 0; i < values.Length;)
        {
            if (Same(i)) { i++; continue; }
            var end = i + 1;
            while (end < values.Length && !Same(end)) end++;
            master.Write(c.Address + (uint)(i * size), c.Extension, wanted[(i * size)..(end * size)]);
            i = end;
        }
        return Decode(wanted, c.Type, c.BigEndian, c.Conversion);

        bool Same(int index) => current.AsSpan(index * size, size).SequenceEqual(wanted.AsSpan(index * size, size));
    }

    private static double[] Decode(byte[] bytes, A2lDataType type, bool bigEndian, A2lConversion conversion) =>
        [.. Enumerable.Range(0, bytes.Length / type.Size()).Select(i => conversion.ToPhysical(type.Read(bytes.AsSpan(i * type.Size()), bigEndian)))];
}

/// <summary>A named set of parameter values, stored as readable JSON.</summary>
public sealed record CalibrationSet
{
    public const string Extension = ".cancal";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public int Version { get; init; } = 1;
    public string Module { get; init; } = "";
    public DateTime SavedAt { get; init; }
    public SortedDictionary<string, double[]> Values { get; init; } = [];

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options) + "\n");

    public static CalibrationSet Load(string path)
    {
        try
        {
            var set = JsonSerializer.Deserialize<CalibrationSet>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("The data set is empty.");
            return set.Version == 1 ? set : throw new InvalidDataException("The data set was saved by a newer version.");
        }
        catch (JsonException e) { throw new InvalidDataException($"The data set is damaged: {e.Message}", e); }
    }

    /// <summary>Names of the parameters whose values differ or exist in only one of the sets.</summary>
    public IReadOnlyList<string> Differences(CalibrationSet other) => [.. Values.Keys.Union(other.Values.Keys).Order().Where(name =>
        !Values.TryGetValue(name, out var a) || !other.Values.TryGetValue(name, out var b) || a.Length != b.Length
        || a.Zip(b).Any(p => Math.Abs(p.First - p.Second) > 1e-9 * Math.Max(1, Math.Abs(p.First))))];
}
