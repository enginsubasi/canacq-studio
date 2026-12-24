using System.Globalization;
using System.Text.RegularExpressions;
using CanAcq.Core.Databases;

namespace CanAcq.Core.Analysis;

/// <summary>
/// Selects frames by a short text such as <c>100-2FF, 7A0, Motor*, !210, rx</c>.
/// IDs are hexadecimal; a trailing x marks an extended ID; an exclamation mark excludes.
/// </summary>
public sealed class FrameFilter
{
    private readonly record struct Range(uint From, uint To, bool? Extended);

    private readonly List<Range> _included = [];
    private readonly List<Range> _excluded = [];
    private readonly HashSet<uint> _includedKeys = [];
    private readonly HashSet<uint> _excludedKeys = [];
    private bool _hasInclusion;
    private bool? _transmitted;

    public static FrameFilter All { get; } = new();

    public bool IsEmpty => !_hasInclusion && _excluded.Count == 0 && _excludedKeys.Count == 0 && _transmitted == null;

    public static bool TryParse(string? text, DatabaseSet databases, out FrameFilter filter, out string error)
    {
        filter = new FrameFilter();
        error = "";
        foreach (var part in (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var exclude = part.StartsWith('!');
            var term = exclude ? part[1..] : part;
            if (term.Equals("rx", StringComparison.OrdinalIgnoreCase)) filter._transmitted = exclude;
            else if (term.Equals("tx", StringComparison.OrdinalIgnoreCase)) filter._transmitted = !exclude;
            else if (TryParseRange(term, out var range))
            {
                (exclude ? filter._excluded : filter._included).Add(range);
                filter._hasInclusion |= !exclude;
            }
            else
            {
                var pattern = new Regex(
                    "^" + Regex.Escape(term).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var keys = databases.Messages.Where(m => pattern.IsMatch(m.Name)).Select(m => m.Key).ToList();
                if (keys.Count == 0)
                {
                    error = $"'{part}' is neither an ID nor a known message.";
                    filter = All;
                    return false;
                }
                (exclude ? filter._excludedKeys : filter._includedKeys).UnionWith(keys);
                filter._hasInclusion |= !exclude;
            }
        }
        return true;
    }

    public bool Matches(in CanFrame frame)
    {
        if (_transmitted is { } transmitted && frame.IsTransmitted != transmitted) return false;
        if (_excludedKeys.Contains(frame.Key) || Contains(_excluded, frame)) return false;
        return !_hasInclusion || _includedKeys.Contains(frame.Key) || Contains(_included, frame);
    }

    private static bool Contains(List<Range> ranges, in CanFrame frame)
    {
        foreach (var range in ranges)
            if (frame.Id >= range.From && frame.Id <= range.To && (range.Extended ?? frame.IsExtended) == frame.IsExtended)
                return true;
        return false;
    }

    private static bool TryParseRange(string term, out Range range)
    {
        range = default;
        var bounds = term.Split('-');
        if (bounds.Length > 2 || !TryParseId(bounds[0], out var from, out var extended)) return false;
        var to = from;
        if (bounds.Length == 2)
        {
            if (!TryParseId(bounds[1], out to, out var toExtended)) return false;
            extended ??= toExtended;
        }
        range = new Range(Math.Min(from, to), Math.Max(from, to), extended);
        return true;
    }

    private static bool TryParseId(string text, out uint id, out bool? extended)
    {
        extended = null;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (text.EndsWith('x') || text.EndsWith('X'))
        {
            extended = true;
            text = text[..^1];
        }
        return uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id)
            && id <= CanFrame.MaxExtendedId;
    }
}
