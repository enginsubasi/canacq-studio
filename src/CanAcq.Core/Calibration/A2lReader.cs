using System.Globalization;
using System.Text;

namespace CanAcq.Core.Calibration;

/// <summary>
/// Reads the parts of an ASAP2 file needed to measure and calibrate: measurements, values, curves, maps,
/// axes, conversions, record layouts, and the XCP on CAN identifiers.
/// </summary>
public static class A2lReader
{
    /// <summary>A block with its own words and its child blocks, in file order.</summary>
    private sealed class Block(string name)
    {
        public string Name { get; } = name;
        public List<string> Words { get; } = [];
        public List<Block> Children { get; } = [];

        public string Word(int index) => index < Words.Count ? Words[index] : throw new InvalidDataException($"The block {Name} {(Words.Count > 0 ? Words[0] : "")} is incomplete.");
        public IEnumerable<Block> All(string name) => Children.Where(c => c.Name == name);

        /// <summary>The words that follow an optional keyword, or null.</summary>
        public string[]? After(string keyword, int count, int from = 0)
        {
            var at = Words.IndexOf(keyword, Math.Min(from, Words.Count));
            return at < 0 || at + count >= Words.Count ? null : [.. Words.Skip(at + 1).Take(count)];
        }
    }

    private sealed record Component(string Kind, int Position, A2lDataType Type, bool ByColumn);

    public static A2lFile Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = bytes.AsSpan().StartsWith<byte>([0xFF, 0xFE]) ? Encoding.Unicode.GetString(bytes)
            : bytes.AsSpan().StartsWith<byte>([0xEF, 0xBB, 0xBF]) ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes);
        return Parse(text, path);
    }

    public static A2lFile Parse(string text, string path = "")
    {
        var root = ParseBlocks(text);
        var module = root.All("PROJECT").SelectMany(p => p.All("MODULE")).FirstOrDefault() ?? throw new InvalidDataException("This is not an A2L file with a module.");
        var warnings = new List<string>();
        var common = module.All("MOD_COMMON").FirstOrDefault();
        var bigEndian = IsBigEndian(common, false);
        if (common?.After("BYTE_ORDER", 1)?[0] is "LITTLE_ENDIAN" or "BIG_ENDIAN")
            warnings.Add("The file names its byte order with an old keyword that tools interpret differently. The ECU is asked for its byte order when connecting.");
        var texts = module.All("COMPU_VTAB").Concat(module.All("COMPU_TAB")).ToDictionary(t => t.Word(0));
        var conversions = new Dictionary<string, A2lConversion> { [A2lConversion.Identical.Name] = A2lConversion.Identical };
        foreach (var block in module.All("COMPU_METHOD")) Try(block, () => conversions[block.Word(0)] = ReadConversion(block, texts));
        var layouts = module.All("RECORD_LAYOUT").ToDictionary(l => l.Word(0), ReadLayout);
        var sharedAxes = new Dictionary<string, A2lAxis>();
        foreach (var block in module.All("AXIS_PTS")) Try(block, () => sharedAxes[block.Word(0)] = ReadSharedAxis(block));

        var measurements = new List<A2lMeasurement>();
        foreach (var block in module.All("MEASUREMENT")) Try(block, () => measurements.Add(ReadMeasurement(block)));
        var characteristics = new List<A2lCharacteristic>();
        foreach (var block in module.All("CHARACTERISTIC"))
            Try(block, () => { if (ReadCharacteristic(block) is { } c) characteristics.Add(c); });

        return new A2lFile(path, module.Word(0),
            [.. measurements.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)], [.. characteristics.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)],
            FindXcp(module), bigEndian, warnings) { Identification = FindIdentification(module.All("MOD_PAR").FirstOrDefault()) };

        void Try(Block block, Action read)
        {
            try { read(); }
            catch (Exception e) when (e is InvalidDataException or FormatException or OverflowException or KeyNotFoundException)
            {
                warnings.Add($"{block.Name} {(block.Words.Count > 0 ? block.Words[0] : "")}: {e.Message}");
            }
        }

        A2lConversion Conversion(string name) => conversions.TryGetValue(name, out var c) ? c : throw new InvalidDataException($"The conversion {name} is missing.");

        A2lMeasurement ReadMeasurement(Block b)
        {
            var address = b.After("ECU_ADDRESS", 1, 8) ?? throw new InvalidDataException("It has no address.");
            var extension = b.After("ECU_ADDRESS_EXTENSION", 1, 8);
            var mask = b.After("BIT_MASK", 1, 8);
            return new A2lMeasurement(b.Word(0), b.Word(1), DataType(b.Word(2)), Conversion(b.Word(3)), (uint)Integer(address[0]),
                extension == null ? (byte)0 : (byte)Integer(extension[0]), IsBigEndian(b, bigEndian), mask == null ? null : (ulong)Integer(mask[0]), Number(b.Word(6)), Number(b.Word(7)));
        }

        A2lAxis ReadSharedAxis(Block b)
        {
            // Name, comment, address, input, layout, maximum difference, conversion, points, limits
            var layout = Layout(b.Word(4));
            var points = (int)Integer(b.Word(7));
            var (offsets, _) = Offsets(layout, points, 0);
            var values = layout.First(c => c.Kind == "AXIS_PTS_X");
            return new A2lAxis(b.Word(0), points, Conversion(b.Word(6)), null, (uint)Integer(b.Word(2)) + (uint)offsets["AXIS_PTS_X"], values.Type, IsBigEndian(b, bigEndian));
        }

        List<Component> Layout(string name) => layouts.TryGetValue(name, out var l) ? l : throw new InvalidDataException($"The record layout {name} is missing.");

        A2lCharacteristic? ReadCharacteristic(Block b)
        {
            var shape = b.Word(2) switch { "VALUE" => A2lShape.Value, "CURVE" => A2lShape.Curve, "MAP" => A2lShape.Map, _ => (A2lShape?)null };
            if (shape == null)
            {
                warnings.Add($"CHARACTERISTIC {b.Word(0)}: the type {b.Word(2)} is not supported.");
                return null;
            }
            // Name, comment, type, address, layout, maximum difference, conversion, limits
            var descriptions = b.All("AXIS_DESCR").ToList();
            var needed = shape switch { A2lShape.Value => 0, A2lShape.Curve => 1, _ => 2 };
            if (descriptions.Count != needed) throw new InvalidDataException($"It has {descriptions.Count} axes instead of {needed}.");
            var big = IsBigEndian(b, bigEndian);
            var address = (uint)Integer(b.Word(3));
            var layout = Layout(b.Word(4));
            var counts = descriptions.Select(d => (int)Integer(d.Word(3))).ToArray();
            var (offsets, _) = Offsets(layout, counts.ElementAtOrDefault(0), counts.ElementAtOrDefault(1), counts.Length > 1 ? counts[0] * counts[1] : counts.Length > 0 ? counts[0] : 1);
            var axes = descriptions.Select((d, i) => ReadAxis(d, i, address, layout, offsets, big)).ToList();
            var values = layout.FirstOrDefault(c => c.Kind == "FNC_VALUES") ?? throw new InvalidDataException("The record layout has no function values.");
            var extension = b.After("ECU_ADDRESS_EXTENSION", 1, 9);
            return new A2lCharacteristic(b.Word(0), b.Word(1), shape.Value, address + (uint)offsets["FNC_VALUES"], extension == null ? (byte)0 : (byte)Integer(extension[0]),
                values.Type, Conversion(b.Word(6)), Number(b.Word(7)), Number(b.Word(8)), big, values.ByColumn, b.Words.Contains("READ_ONLY"), axes);
        }

        A2lAxis ReadAxis(Block d, int index, uint address, List<Component> layout, Dictionary<string, int> offsets, bool big)
        {
            // Kind, input, conversion, maximum points, limits
            var points = (int)Integer(d.Word(3));
            var conversion = Conversion(d.Word(2));
            var name = d.Word(1) == "NO_INPUT_QUANTITY" ? (index == 0 ? "X" : "Y") : d.Word(1);
            switch (d.Word(0))
            {
                case "COM_AXIS":
                    var reference = d.After("AXIS_PTS_REF", 1) ?? throw new InvalidDataException("A shared axis has no reference.");
                    var shared = sharedAxes.TryGetValue(reference[0], out var s) ? s : throw new InvalidDataException($"The axis {reference[0]} is missing.");
                    if (shared.Points < points) throw new InvalidDataException($"The axis {reference[0]} has too few points.");
                    return shared with { Points = points };
                case "FIX_AXIS":
                    double[]? raw = null;
                    if (d.After("FIX_AXIS_PAR_DIST", 3) is { } distance) raw = [.. Enumerable.Range(0, points).Select(i => Number(distance[0]) + i * Number(distance[1]))];
                    else if (d.After("FIX_AXIS_PAR", 3) is { } shift) raw = [.. Enumerable.Range(0, points).Select(i => Number(shift[0]) + i * Math.Pow(2, Number(shift[1])))];
                    else if (d.All("FIX_AXIS_PAR_LIST").FirstOrDefault() is { } list) raw = [.. list.Words.Take(points).Select(Number)];
                    if (raw == null || raw.Length != points) throw new InvalidDataException("A fixed axis has no usable points.");
                    return new A2lAxis(name, points, conversion, [.. raw.Select(conversion.ToPhysical)], 0, A2lDataType.Float64, big);
                case "STD_AXIS":
                    var kind = index == 0 ? "AXIS_PTS_X" : "AXIS_PTS_Y";
                    var component = layout.FirstOrDefault(c => c.Kind == kind) ?? throw new InvalidDataException("The record layout has no axis points.");
                    return new A2lAxis(name, points, conversion, null, address + (uint)offsets[kind], component.Type, big);
                default:
                    throw new InvalidDataException($"The axis type {d.Word(0)} is not supported.");
            }
        }
    }

    private static (Dictionary<string, int> Offsets, int Size) Offsets(List<Component> layout, int x, int y, int values = 0)
    {
        var offsets = new Dictionary<string, int>();
        var at = 0;
        foreach (var component in layout.OrderBy(c => c.Position))
        {
            var size = component.Type.Size();
            // Default alignment of the standard: words at even addresses, larger types at multiples of four.
            var alignment = Math.Min(size, 4);
            at = (at + alignment - 1) / alignment * alignment;
            offsets[component.Kind] = at;
            at += size * component.Kind switch { "AXIS_PTS_X" => x, "AXIS_PTS_Y" => y, "FNC_VALUES" => values, _ => 1 };
        }
        return (offsets, at);
    }

    private static List<Component> ReadLayout(Block block)
    {
        var components = new List<Component>();
        for (var i = 1; i < block.Words.Count; i++)
        {
            var kind = block.Words[i];
            if (kind is not ("FNC_VALUES" or "AXIS_PTS_X" or "AXIS_PTS_Y" or "NO_AXIS_PTS_X" or "NO_AXIS_PTS_Y" or "IDENTIFICATION" or "SRC_ADDR_X" or "SRC_ADDR_Y" or "RESERVED")) continue;
            if (kind == "RESERVED") throw new InvalidDataException($"The record layout {block.Word(0)} uses reserved areas, which are not supported.");
            var byColumn = kind == "FNC_VALUES" && block.Word(i + 3) == "COLUMN_DIR";
            components.Add(new Component(kind, (int)Integer(block.Word(i + 1)), DataType(block.Word(i + 2)), byColumn));
            i += 2;
        }
        return components;
    }

    private static A2lConversion ReadConversion(Block b, Dictionary<string, Block> texts)
    {
        // Name, comment, type, format, unit
        var format = b.Word(3);
        var dot = format.IndexOf('.');
        var decimals = dot >= 0 && int.TryParse(format[(dot + 1)..], out var d) ? Math.Clamp(d, 0, 9) : 3;
        var basis = new A2lConversion { Name = b.Word(0), Unit = b.Word(4), Decimals = decimals };
        switch (b.Word(2))
        {
            case "IDENTICAL": return basis;
            case "LINEAR":
                var linear = b.After("COEFFS_LINEAR", 2) ?? throw new InvalidDataException("The coefficients are missing.");
                return basis with { Factor = Number(linear[0]), Offset = Number(linear[1]) };
            case "RAT_FUNC":
                // raw = (a x^2 + b x + c) / (d x^2 + e x + f)
                var c = (b.After("COEFFS", 6) ?? throw new InvalidDataException("The coefficients are missing.")).Select(Number).ToArray();
                if (c[0] != 0 || c[3] != 0) return basis with { IsSupported = false };
                if (c[1] == 0 && c[4] == 0) throw new InvalidDataException("The coefficients have no inverse.");
                return basis with { Offset = -c[2], Factor = c[5], Denominator = c[1], RawFactor = -c[4] };
            case "TAB_VERB":
                var reference = b.After("COMPU_TAB_REF", 1);
                if (reference == null || !texts.TryGetValue(reference[0], out var table)) return basis with { IsSupported = false };
                var names = new Dictionary<long, string>();
                var count = (int)Integer(table.Word(3));
                for (var i = 0; i < count; i++) names[(long)Number(table.Word(4 + 2 * i))] = table.Word(5 + 2 * i);
                return basis with { Names = names, Decimals = 0 };
            default: return basis with { IsSupported = false };
        }
    }

    private static A2lIdentification? FindIdentification(Block? parameters) =>
        parameters?.After("ADDR_EPK", 1, 1) is { } address && parameters.After("EPK", 1, 1) is { } text
        && address[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        && uint.TryParse(address[0].AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            ? new A2lIdentification(value, text[0]) : null;

    private static A2lXcpOnCan? FindXcp(Block module)
    {
        foreach (var block in Descend(module).Where(b => b.Name == "XCP_ON_CAN"))
        {
            var master = block.After("CAN_ID_MASTER", 1);
            var slave = block.After("CAN_ID_SLAVE", 1);
            if (master == null || slave == null) continue;
            var (m, s) = ((uint)Integer(master[0]), (uint)Integer(slave[0]));
            var rate = block.After("BAUDRATE", 1);
            // The top bit marks 29-bit identifiers.
            return new A2lXcpOnCan(m & 0x1FFFFFFF, s & 0x1FFFFFFF, (m & 0x80000000) != 0, rate == null ? 0 : (int)Integer(rate[0]));
        }
        return null;

        static IEnumerable<Block> Descend(Block b) => b.Children.SelectMany(c => Descend(c).Prepend(c));
    }

    private static bool IsBigEndian(Block? block, bool otherwise) => block?.After("BYTE_ORDER", 1)?[0] switch
    {
        "MSB_FIRST" or "BIG_ENDIAN" => true, "MSB_LAST" or "LITTLE_ENDIAN" => false, _ => otherwise,
    };

    private static A2lDataType DataType(string name) => name switch
    {
        "UBYTE" => A2lDataType.UByte, "SBYTE" => A2lDataType.SByte, "UWORD" => A2lDataType.UWord, "SWORD" => A2lDataType.SWord,
        "ULONG" => A2lDataType.ULong, "SLONG" => A2lDataType.SLong, "A_UINT64" => A2lDataType.UInt64, "A_INT64" => A2lDataType.Int64,
        "FLOAT32_IEEE" => A2lDataType.Float32, "FLOAT64_IEEE" => A2lDataType.Float64, _ => throw new InvalidDataException($"The data type {name} is not supported."),
    };

    private static long Integer(string text) => text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? long.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
        : (long)Number(text);

    private static double Number(string text) => text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? Integer(text)
        : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static Block ParseBlocks(string text)
    {
        var root = new Block("");
        var stack = new Stack<Block>([root]);
        using var tokens = Tokens(text).GetEnumerator();
        while (tokens.MoveNext())
        {
            switch (tokens.Current)
            {
                case ("/begin", false):
                    if (!tokens.MoveNext()) throw new InvalidDataException("The file ends inside a block.");
                    if (stack.Count > 200) throw new InvalidDataException("The blocks are nested too deeply.");
                    var block = new Block(tokens.Current.Text);
                    stack.Peek().Children.Add(block);
                    stack.Push(block);
                    break;
                case ("/end", false):
                    if (stack.Count < 2 || !tokens.MoveNext() || tokens.Current.Text != stack.Peek().Name)
                        throw new InvalidDataException($"The block {stack.Peek().Name} is not closed correctly.");
                    stack.Pop();
                    break;
                default: stack.Peek().Words.Add(tokens.Current.Text); break;
            }
        }
        if (stack.Count != 1) throw new InvalidDataException($"The block {stack.Peek().Name} is not closed.");
        return root;
    }

    private static IEnumerable<(string Text, bool Quoted)> Tokens(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i])) i++;
            else if (string.CompareOrdinal(text, i, "/*", 0, 2) == 0)
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
            }
            else if (string.CompareOrdinal(text, i, "//", 0, 2) == 0)
            {
                var end = text.IndexOf('\n', i);
                i = end < 0 ? text.Length : end;
            }
            else if (text[i] == '"')
            {
                var value = new StringBuilder();
                for (i++; i < text.Length; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length) value.Append(text[++i]);
                    else if (text[i] != '"') value.Append(text[i]);
                    else if (i + 1 < text.Length && text[i + 1] == '"') value.Append(text[++i]);
                    else break;
                }
                i++;
                yield return (value.ToString(), true);
            }
            else
            {
                var start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '"') i++;
                yield return (text[start..i], false);
            }
        }
    }
}
