using System.Globalization;
using System.Text;
using CanAcq.Core.Databases;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Recording;

/// <summary>Comma-separated files with a decimal point, independent of regional settings.</summary>
public static class CsvExport
{
    /// <summary>One row per frame.</summary>
    public static void WriteFrames(string path, PagedStore<CanFrame> frames, DatabaseSet databases, CancellationToken cancel = default)
    {
        using var writer = Create(path);
        writer.WriteLine("time_s,channel,direction,id_hex,format,type,length,data_hex,message");
        var data = new byte[8];
        ForEach(frames, cancel, frame =>
        {
            var count = frame.IsError ? 0 : frame.CopyData(data);
            var type = frame.IsError ? "error" : frame.IsRemote ? "remote" : "data";
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{frame.TimeNs / 1e9m:F6},{frame.Channel + 1},{(frame.IsTransmitted ? "tx" : "rx")},{frame.Id:X},{(frame.IsExtended ? "extended" : "standard")},{type},{frame.Length},{Convert.ToHexString(data.AsSpan(0, count))},{Quote(databases.Find(frame)?.Name ?? "")}"));
        });
    }

    /// <summary>One row per frame that carries a chosen signal, one column per signal. Other columns stay empty.</summary>
    public static void WriteSignals(
        string path, PagedStore<CanFrame> frames,
        IReadOnlyList<(MessageDefinition Message, SignalDefinition Signal)> signals, CancellationToken cancel = default)
    {
        using var writer = Create(path);
        writer.WriteLine("time_s," + string.Join(',', signals.Select(s => Quote(
            $"{s.Message.Name}.{s.Signal.Name}" + (s.Signal.Unit.Length > 0 ? $" [{s.Signal.Unit}]" : "")))));
        var byKey = signals.Select((s, i) => (s.Message, s.Signal, Column: i)).ToLookup(s => s.Message.Key);
        var row = new string[signals.Count];
        ForEach(frames, cancel, frame =>
        {
            if (!byKey.Contains(frame.Key)) return;
            Array.Fill(row, "");
            var any = false;
            foreach (var (message, signal, column) in byKey[frame.Key])
            {
                if (!message.TryDecode(frame, signal, out var value)) continue;
                row[column] = value.Physical.ToString("R", CultureInfo.InvariantCulture);
                any = true;
            }
            if (any) writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{frame.TimeNs / 1e9m:F6},{string.Join(',', row)}"));
        });
    }

    private static StreamWriter Create(string path) => new(path, false, new UTF8Encoding(false), 1 << 16);

    private static void ForEach(PagedStore<CanFrame> frames, CancellationToken cancel, Action<CanFrame> action)
    {
        var buffer = new CanFrame[4096];
        long position = 0;
        while (frames.Read(position, buffer) is var count and > 0)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var frame in buffer.AsSpan(0, count)) action(frame);
            position += count;
        }
    }

    private static string Quote(string text) =>
        text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : $"\"{text.Replace("\"", "\"\"")}\"";
}
