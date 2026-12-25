using System.Globalization;
using System.Net;
using System.Text;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;

namespace CanAcq.Core.Analysis;

/// <summary>Writes one self-contained HTML page about a measurement: losses, checksum errors, cycle times, and bus load.</summary>
public sealed class MeasurementReport
{
    private const int MaxMoments = 200;
    private const long MomentNs = 50_000_000;

    /// <summary>An average cycle may differ this much from the database before the row is marked.</summary>
    private const double CycleTolerance = 0.1;

    public required string Name { get; init; }
    public DateTime? StartedAt { get; init; }
    public required long DurationNs { get; init; }
    public required int BitsPerSecond { get; init; }
    public required BusSnapshot Statistics { get; init; }
    public IReadOnlyList<double> LoadHistory { get; init; } = [];
    public DatabaseSet Databases { get; init; } = DatabaseSet.Empty;
    public IntegritySnapshot? Integrity { get; init; }
    public IntegritySettings Settings { get; init; } = new();

    /// <summary>State of the serial connection, or null for an opened recording.</summary>
    public LinkHealth? Health { get; init; }

    /// <summary>When the serial connection lost data.</summary>
    public IReadOnlyList<LinkProblem> LinkProblems { get; init; } = [];

    public string ToHtml()
    {
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(Text(Name)).Append(" - measurement report</title>\n<style>")
            .Append("body{font:14px/1.45 system-ui,sans-serif;color:#1c2430;background:#fff;max-width:1100px;margin:32px auto;padding:0 20px}")
            .Append("h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:28px 0 8px}p{margin:4px 0}.muted{color:#5b6675}")
            .Append("table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}th,td{text-align:right;padding:4px 8px;border-bottom:1px solid #e1e5ea}")
            .Append("th{color:#5b6675;font-weight:600}.l{text-align:left}.bad{background:#fdecea}.facts td:first-child{width:300px}.scroll{overflow-x:auto}")
            .Append("@media print{body{margin:0;max-width:none}}</style></head><body>\n");
        html.Append("<h1>").Append(Text(Name)).Append("</h1>\n<p class=\"muted\">")
            .Append(StartedAt is { } start ? "Started " + start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ". " : "")
            .Append("Created by CANAcq Studio.</p>\n");
        WriteSummary(html);
        WriteLoad(html);
        WriteMessages(html);
        WriteMoments(html);
        WriteLinkProblems(html);
        WriteAbsent(html);
        return html.Append("</body></html>\n").ToString();
    }

    private void WriteSummary(StringBuilder html)
    {
        var seconds = DurationNs / 1e9;
        html.Append("<h2>Summary</h2>\n<table class=\"facts\">\n");
        Fact("Duration", TimeSpan.FromSeconds(Math.Round(seconds)).ToString("c", CultureInfo.InvariantCulture));
        Fact("Frames", Number(Statistics.Total) + (seconds > 0 ? $" ({Number(Statistics.Total / seconds)} per second)" : ""));
        var load = LoadHistory.Count > 0 ? LoadHistory.Average() : Statistics.BusLoad;
        Fact("Bus load, estimated", $"{Percent(load)} on average, {Percent(Math.Max(Statistics.PeakLoad, load))} at most, at {BitsPerSecond / 1000} kbit/s");
        if (Integrity is { HasCounters: true } counters)
        {
            var expected = counters.Messages.Where(m => m.HasCounter).Sum(m => m.Checked) + counters.Missing;
            Fact("Missing frames", $"{Number(counters.Missing)} of {Number(expected)} expected ({Share(counters.Missing, expected)})", counters.Missing > 0);
            Fact("Repeated counter values", Number(counters.Repeated), counters.Repeated > 0);
            Fact("Interruptions of a message", Number(counters.Interruptions), counters.Interruptions > 0);
        }
        else Fact("Missing frames", "Not checked: no counter signal is known", false);
        if (Integrity is { HasChecksums: true } sums) Fact("Wrong checksums", Number(sums.ChecksumErrors), sums.ChecksumErrors > 0);
        else Fact("Wrong checksums", "Not checked: no checksum is set up", false);
        if (Health is { } health)
        {
            Fact("Overruns of the serial driver", Number(health.Overruns), health.Overruns > 0);
            Fact("Damaged packets from the adapter", Number(health.DamagedPackets), health.DamagedPackets > 0);
        }
        html.Append("</table>\n");
        if (Integrity is { HasCounters: true })
            html.Append("<p class=\"muted\">Missing frames are found with the signal ").Append(Text(Settings.Counter))
                .Append(". A counter shows that a frame did not arrive, not where it was lost: in the sender, on the bus, or in the adapter. ")
                .Append("Losses of many messages at the same moment point to the adapter or this computer.</p>\n");

        void Fact(string name, string value, bool bad = false) => html.Append(bad ? "<tr class=\"bad\">" : "<tr>")
            .Append("<td class=\"l\">").Append(name).Append("</td><td class=\"l\">").Append(Text(value)).Append("</td></tr>\n");
    }

    private void WriteLoad(StringBuilder html)
    {
        if (LoadHistory.Count < 3) return;
        const int width = 1000, height = 150, left = 44, bottom = 22;
        // One point per pixel column is enough. The highest value of each group keeps the peaks.
        var group = Math.Max(1, (int)Math.Ceiling(LoadHistory.Count / (double)(width - left)));
        var points = LoadHistory.Chunk(group).Select(c => c.Max()).ToArray();
        var top = new[] { 0.1, 0.25, 0.5, 1.0 }.FirstOrDefault(t => t >= points.Max(), Math.Ceiling(points.Max()));
        html.Append("<h2>Bus load over time</h2>\n")
            .Append(CultureInfo.InvariantCulture, $"<svg viewBox=\"0 0 {width} {height + bottom}\" width=\"100%\" role=\"img\" aria-label=\"Bus load over time\" font-size=\"12\" fill=\"#5b6675\">\n");
        foreach (var share in new[] { 0, 0.5, 1 })
        {
            var y = 6 + (height - 6) * (1 - share);
            html.Append(CultureInfo.InvariantCulture, $"<line x1=\"{left}\" x2=\"{width}\" y1=\"{y:F1}\" y2=\"{y:F1}\" stroke=\"#e1e5ea\"/><text x=\"{left - 6}\" y=\"{y + 4:F1}\" text-anchor=\"end\">{top * share * 100:0.#}%</text>\n");
        }
        html.Append("<polyline fill=\"none\" stroke=\"#2a78d6\" stroke-width=\"2\" stroke-linejoin=\"round\" points=\"");
        for (var i = 0; i < points.Length; i++)
            html.Append(CultureInfo.InvariantCulture, $"{left + (width - left) * (double)i / Math.Max(1, points.Length - 1):F1},{6 + (height - 6) * (1 - points[i] / top):F1} ");
        html.Append(CultureInfo.InvariantCulture, $"\"/>\n<text x=\"{left}\" y=\"{height + 18}\">0 s</text><text x=\"{width}\" y=\"{height + 18}\" text-anchor=\"end\">{LoadHistory.Count} s</text>\n</svg>\n");
    }

    private void WriteMessages(StringBuilder html)
    {
        var checks = Integrity?.Messages.ToDictionary(m => m.Key) ?? [];
        html.Append("<h2>Messages</h2>\n<p class=\"muted\">Cycle times in milliseconds, measured by this computer. Tinted rows have a problem or an average cycle more than 10% off the database.</p>\n")
            .Append("<div class=\"scroll\"><table>\n<tr><th class=\"l\">ID</th><th class=\"l\">Message</th><th class=\"l\">Direction</th><th>Frames</th><th>Planned</th><th>Average</th><th>Shortest</th><th>Longest</th><th>Missing</th><th>Repeated</th><th>Interrupted</th><th>Checksum</th></tr>\n");
        foreach (var message in Statistics.Messages)
        {
            var definition = Databases.Find(message.Last);
            var check = message.Last.IsTransmitted ? null : checks.GetValueOrDefault(message.Key);
            var planned = definition?.CycleMs ?? 0;
            var off = planned > 0 && message.Count > 10 && Math.Abs(message.AverageCycleMs - planned) > CycleTolerance * planned;
            var bad = off || check is { } c && c.Missing + c.Repeated + c.ChecksumErrors + c.Interruptions > 0;
            html.Append(bad ? "<tr class=\"bad\">" : "<tr>");
            Cell(FormatId(message.Key), true);
            Cell(definition?.Name ?? "", true);
            Cell(message.Last.IsTransmitted ? "Tx" : "Rx", true);
            Cell(Number(message.Count));
            Cell(planned > 0 ? Number(planned) : "");
            Cell(Cycle(message.AverageCycleMs));
            Cell(Cycle(message.MinCycleMs));
            Cell(Cycle(message.MaxCycleMs));
            Cell(check is { HasCounter: true } ? Number(check.Missing) : "");
            Cell(check is { HasCounter: true } ? Number(check.Repeated) : "");
            Cell(check is { HasCounter: true } ? Number(check.Interruptions) : "");
            Cell(check is { HasChecksum: true } ? Number(check.ChecksumErrors) : "");
            html.Append("</tr>\n");

            string Cycle(double ms) => message.Count > 1 ? ms.ToString("N2", CultureInfo.InvariantCulture) : "";
        }
        html.Append("</table></div>\n");

        void Cell(string value, bool left = false) => html.Append(left ? "<td class=\"l\">" : "<td>").Append(Text(value)).Append("</td>");
    }

    /// <summary>Joins problems close to each other, because one gap usually affects several messages.</summary>
    private void WriteMoments(StringBuilder html)
    {
        if (Integrity is not { Events.Count: > 0 } integrity) return;
        var moments = new List<List<IntegrityEvent>>();
        foreach (var item in integrity.Events)
        {
            if (moments.Count == 0 || item.TimeNs - moments[^1][^1].TimeNs > MomentNs) moments.Add([]);
            moments[^1].Add(item);
        }
        html.Append("<h2>When problems occurred</h2>\n<p class=\"muted\">Problems less than 50 ms apart share a row.")
            .Append(moments.Count > MaxMoments || integrity.EventCount > integrity.Events.Count ? $" Only the first {Math.Min(MaxMoments, moments.Count)} moments are listed." : "")
            .Append("</p>\n<div class=\"scroll\"><table>\n<tr><th>Time (s)</th><th>Missing</th><th>Repeated</th><th>Checksum</th><th>Longest interruption (s)</th><th class=\"l\">Messages</th></tr>\n");
        foreach (var moment in moments.Take(MaxMoments))
        {
            var names = moment.Select(e => Databases.Find(e.Key)?.Name ?? FormatId(e.Key)).Distinct().ToList();
            var pause = moment.Where(e => e.Problem == IntegrityProblem.Interrupted).Select(e => e.Amount).DefaultIfEmpty().Max();
            html.Append("<tr><td>").Append((moment[0].TimeNs / 1e9).ToString("F3", CultureInfo.InvariantCulture)).Append("</td><td>")
                .Append(Sum(moment, IntegrityProblem.Missing)).Append("</td><td>").Append(Sum(moment, IntegrityProblem.Repeated)).Append("</td><td>")
                .Append(Sum(moment, IntegrityProblem.Checksum)).Append("</td><td>").Append(pause > 0 ? (pause / 1000.0).ToString("F1", CultureInfo.InvariantCulture) : "")
                .Append("</td><td class=\"l\">").Append(Text(string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" and {names.Count - 5} more" : ""))).Append("</td></tr>\n");
        }
        html.Append("</table></div>\n");

        static string Sum(List<IntegrityEvent> events, IntegrityProblem problem) =>
            events.Where(e => e.Problem == problem).Sum(e => e.Amount) is var sum and > 0 ? Number(sum) : "";
    }

    /// <summary>Losses on the bus at the same moments as these came from the adapter or this computer.</summary>
    private void WriteLinkProblems(StringBuilder html)
    {
        if (LinkProblems.Count == 0) return;
        html.Append("<h2>When the serial connection lost data</h2>\n<p class=\"muted\">Frames missing at these moments were lost between the adapter and this computer, not on the bus.")
            .Append(LinkProblems.Count > MaxMoments ? $" Only the first {MaxMoments} are listed." : "")
            .Append("</p>\n<div class=\"scroll\"><table>\n<tr><th>Time (s)</th><th>Driver overruns</th><th>Damaged packets</th></tr>\n");
        foreach (var problem in LinkProblems.Take(MaxMoments))
            html.Append("<tr><td>").Append((problem.TimeNs / 1e9).ToString("F3", CultureInfo.InvariantCulture)).Append("</td><td>")
                .Append(problem.Kind == LinkProblemKind.Overrun ? Number(problem.Amount) : "").Append("</td><td>")
                .Append(problem.Kind == LinkProblemKind.DamagedPacket ? Number(problem.Amount) : "").Append("</td></tr>\n");
        html.Append("</table></div>\n");
    }

    private void WriteAbsent(StringBuilder html)
    {
        var seen = Statistics.Messages.Select(m => m.Key).ToHashSet();
        var absent = Databases.Messages.Where(m => !seen.Contains(m.Key)).OrderBy(m => m.Key).ToList();
        var unknown = Statistics.Messages.Where(m => Databases.Messages.Count > 0 && Databases.Find(m.Key) == null).Select(m => FormatId(m.Key)).Distinct().ToList();
        if (absent.Count > 0)
            html.Append("<h2>In the database but not seen</h2>\n<p>").Append(Text(string.Join(", ", absent.Select(m => $"{m.Name} ({FormatId(m.Key)})")))).Append("</p>\n");
        if (unknown.Count > 0)
            html.Append("<h2>Seen but not in the database</h2>\n<p>").Append(Text(string.Join(", ", unknown))).Append("</p>\n");
    }

    private static string FormatId(uint key) => (key & 0x80000000) != 0
        ? (key & CanFrame.MaxExtendedId).ToString("X8", CultureInfo.InvariantCulture) + "x"
        : key.ToString("X3", CultureInfo.InvariantCulture);

    private static string Text(string value) => WebUtility.HtmlEncode(value);
    private static string Number(double value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string Percent(double value) => (value * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";
    private static string Share(long part, long all) => all == 0 ? "0%" : ((double)part / all * 100).ToString("0.####", CultureInfo.InvariantCulture) + "%";
}
