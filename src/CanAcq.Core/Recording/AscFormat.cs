using System.Globalization;
using System.Text;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Recording;

/// <summary>Vector ASCII log, as documented by the community and accepted by common tools.</summary>
public sealed class AscWriter : IRecordingWriter
{
    private const string DateFormat = "ddd MMM dd hh:mm:ss.fff tt yyyy";
    private readonly StreamWriter _writer;
    private readonly char[] _line = new char[128];

    public AscWriter(string path, DateTime startedAt)
    {
        _writer = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16) { NewLine = "\r\n" };
        var date = startedAt.ToString(DateFormat, CultureInfo.InvariantCulture).Replace("AM", "am").Replace("PM", "pm");
        _writer.WriteLine($"date {date}");
        _writer.WriteLine("base hex  timestamps absolute");
        _writer.WriteLine("internal events logged");
        _writer.WriteLine("// version 9.0.0");
        _writer.WriteLine($"Begin Triggerblock {date}");
        _writer.WriteLine("   0.000000 Start of measurement");
    }

    public void Write(ReadOnlySpan<CanFrame> frames)
    {
        foreach (ref readonly var frame in frames) WriteFrame(frame);
    }

    public void Flush() => _writer.Flush();

    public void Dispose()
    {
        _writer.WriteLine("End TriggerBlock");
        _writer.Dispose();
    }

    private void WriteFrame(in CanFrame frame)
    {
        var line = _line.AsSpan();
        var microseconds = (frame.TimeNs + 500) / 1000;
        line.TryWrite(CultureInfo.InvariantCulture,
            $"{microseconds / 1_000_000,4}.{microseconds % 1_000_000:D6} {frame.Channel + 1}  ", out var length);
        if (frame.IsError)
        {
            "ErrorFrame".CopyTo(line[length..]);
            _writer.WriteLine(line[..(length + 10)]);
            return;
        }
        var idStart = length;
        frame.Id.TryFormat(line[length..], out var written, "X", CultureInfo.InvariantCulture);
        length += written;
        if (frame.IsExtended) line[length++] = 'x';
        while (length < idStart + 16) line[length++] = ' ';
        (frame.IsTransmitted ? "Tx   " : "Rx   ").CopyTo(line[length..]);
        length += 5;
        line[length++] = frame.IsRemote ? 'r' : 'd';
        line[length++] = ' ';
        line[length++] = (char)('0' + frame.Length);
        if (!frame.IsRemote)
        {
            for (var i = 0; i < Math.Min((int)frame.Length, 8); i++)
            {
                line[length++] = ' ';
                frame[i].TryFormat(line[length..], out written, "X2", CultureInfo.InvariantCulture);
                length += written;
            }
        }
        _writer.WriteLine(line[..length]);
    }
}

public static class AscReader
{
    private static readonly string[] DateFormats =
    [
        "ddd MMM d hh:mm:ss.fff tt yyyy", "ddd MMM d hh:mm:ss tt yyyy", "ddd MMM d HH:mm:ss.fff yyyy", "ddd MMM d HH:mm:ss yyyy",
        "MMM d hh:mm:ss.fff tt yyyy", "MMM d hh:mm:ss tt yyyy", "MMM d HH:mm:ss.fff yyyy", "MMM d HH:mm:ss yyyy",
    ];

    public static RecordingInfo Read(string path, PagedStore<CanFrame> output, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        using var reader = new StreamReader(stream, Encoding.Latin1);
        var batch = new List<CanFrame>(4096);
        DateTime? startedAt = null;
        var hex = true;
        var relative = false;
        long previous = 0, last = 0, frames = 0, skipped = 0;
        var isAsc = false;
        var lines = 0;

        while (reader.ReadLine() is { } line)
        {
            if ((++lines & 0x3FFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report((double)stream.Position / Math.Max(1, stream.Length));
            }
            var text = line.AsSpan().Trim();
            if (text.IsEmpty || text.StartsWith("//")) continue;
            if (!char.IsAsciiDigit(text[0]))
            {
                if (text.StartsWith("date ", StringComparison.OrdinalIgnoreCase))
                {
                    startedAt = ParseDate(text[5..]);
                    isAsc = true;
                }
                else if (text.StartsWith("base ", StringComparison.OrdinalIgnoreCase))
                {
                    hex = !text.Contains("dec", StringComparison.OrdinalIgnoreCase);
                    relative = text.Contains("relative", StringComparison.OrdinalIgnoreCase);
                    isAsc = true;
                }
                continue;
            }

            var tokens = new Tokens(text);
            if (!TryParseTime(tokens.Next(), out var time)) { skipped++; continue; }
            if (relative) time += previous;
            previous = time;
            var channel = tokens.Next();
            // Lines such as "0.000000 Start of measurement" carry no frame and are not a loss.
            if (!byte.TryParse(channel, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0) continue;
            if (!TryParseFrame(ref tokens, hex, out var frame)) { skipped++; continue; }

            isAsc = true;
            last = Math.Max(last, time);
            batch.Add(frame with { TimeNs = last, Channel = (byte)(number - 1) });
            frames++;
            if (batch.Count < 4096) continue;
            output.Append(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batch));
            batch.Clear();
        }
        output.Append(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batch));
        if (!isAsc) throw new InvalidDataException("This is not an ASC recording.");
        progress?.Report(1);
        return new RecordingInfo(startedAt, frames, skipped);
    }

    private static bool TryParseFrame(ref Tokens tokens, bool hex, out CanFrame frame)
    {
        frame = default;
        var idText = tokens.Next();
        if (idText.Equals("ErrorFrame", StringComparison.OrdinalIgnoreCase))
        {
            frame = new CanFrame { Flags = FrameFlags.Error };
            return true;
        }
        var flags = FrameFlags.None;
        if (idText.EndsWith("x", StringComparison.OrdinalIgnoreCase))
        {
            flags |= FrameFlags.Extended;
            idText = idText[..^1];
        }
        var style = hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        if (!uint.TryParse(idText, style, CultureInfo.InvariantCulture, out var id)) return false;
        if (id > ((flags & FrameFlags.Extended) != 0 ? CanFrame.MaxExtendedId : CanFrame.MaxStandardId)) return false;

        var direction = tokens.Next();
        if (direction.Equals("Tx", StringComparison.OrdinalIgnoreCase)) flags |= FrameFlags.Transmitted;
        else if (!direction.Equals("Rx", StringComparison.OrdinalIgnoreCase)) return false;

        var kind = tokens.Next();
        var lengthText = tokens.Next();
        if (kind.Equals("r", StringComparison.OrdinalIgnoreCase))
        {
            var requested = int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var r) && r <= 8 ? r : 0;
            frame = CanFrame.CreateRemote(id, requested, flags);
            return true;
        }
        if (!kind.Equals("d", StringComparison.OrdinalIgnoreCase)) return false;
        if (!int.TryParse(lengthText, style, CultureInfo.InvariantCulture, out var length) || length > 15) return false;
        // Classic frames may state a length of 9 to 15, which means 8.
        length = Math.Min(length, 8);
        Span<byte> data = stackalloc byte[length];
        for (var i = 0; i < length; i++)
            if (!byte.TryParse(tokens.Next(), style, CultureInfo.InvariantCulture, out data[i])) return false;
        frame = CanFrame.Create(id, data, flags);
        return true;
    }

    private static bool TryParseTime(ReadOnlySpan<char> text, out long timeNs)
    {
        timeNs = 0;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)) return false;
        if (seconds > 9_000_000_000m) return false;
        timeNs = (long)(seconds * 1_000_000_000m);
        return true;
    }

    private static DateTime? ParseDate(ReadOnlySpan<char> text) =>
        DateTime.TryParseExact(text.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date
            : null;

    private ref struct Tokens(ReadOnlySpan<char> text)
    {
        private ReadOnlySpan<char> _rest = text;

        public ReadOnlySpan<char> Next()
        {
            _rest = _rest.TrimStart();
            var end = _rest.IndexOfAny(' ', '\t');
            var token = end < 0 ? _rest : _rest[..end];
            _rest = end < 0 ? [] : _rest[end..];
            return token;
        }
    }
}
