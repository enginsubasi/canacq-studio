using System.Globalization;
using Avalonia.Media;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;

namespace CanAcq.App.Controls;

/// <summary>Counts, rates, and cycle times per message.</summary>
public sealed class StatisticsView : RowsView
{
    private readonly RowColumn[] _columns =
    [
        new("ID", 56), new("Message", 132), new("Rate/s", 58, true), new("Avg ms", 64, true),
        new("Min ms", 62, true), new("Max ms", 62, true), new("Count", 60, true),
    ];
    private IReadOnlyList<MessageStatistics> _messages = [];
    private DatabaseSet _databases = DatabaseSet.Empty;

    protected override IReadOnlyList<RowColumn> Columns => _columns;
    protected override long RowCount => _messages.Count;
    protected override string EmptyText => "Statistics appear with the first frames.";

    public void Show(IReadOnlyList<MessageStatistics> messages, DatabaseSet databases)
    {
        // The numbers change less often than the window refreshes.
        if (ReferenceEquals(messages, _messages) && ReferenceEquals(databases, _databases)) return;
        _messages = messages;
        _databases = databases;
        UpdateRows();
    }

    protected override void DrawRows(DrawingContext context, long first, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var row = _messages[(int)first + i];
            DrawRowBackground(context, i, first + i == SelectedRow ? "Selection" : row.Last.IsTransmitted ? "TransmitRow" : null);
            DrawCell(context, i, 0, TraceView.FormatId(row.Last));
            DrawCell(context, i, 1, _databases.Find(row.Last)?.Name ?? "");
            DrawCell(context, i, 2, Number(row.Rate, 0));
            DrawCell(context, i, 3, row.Count > 1 ? Number(row.AverageCycleMs, 2) : "");
            DrawCell(context, i, 4, row.Count > 1 ? Number(row.MinCycleMs, 2) : "");
            DrawCell(context, i, 5, row.Count > 1 ? Number(row.MaxCycleMs, 2) : "");
            DrawCell(context, i, 6, Number(row.Count, 0));
        }
    }

    private static string Number(double value, int decimals) => value.ToString("N" + decimals, CultureInfo.InvariantCulture);
}
