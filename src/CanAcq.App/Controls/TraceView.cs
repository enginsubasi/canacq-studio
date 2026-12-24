using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using CanAcq.App.ViewModels;
using CanAcq.Core;
using CanAcq.Core.Databases;

namespace CanAcq.App.Controls;

/// <summary>Shows a <see cref="TraceModel"/> and follows the newest frame until the user scrolls away.</summary>
public sealed class TraceView : RowsView
{
    public static readonly StyledProperty<TraceModel?> ModelProperty = AvaloniaProperty.Register<TraceView, TraceModel?>(nameof(Model));
    public static readonly DirectProperty<TraceView, bool> FollowingProperty =
        AvaloniaProperty.RegisterDirect<TraceView, bool>(nameof(Following), v => v.Following, (v, value) => v.Following = value);

    private const double ChevronWidth = 16;
    private readonly RowColumn[] _columns =
    [
        new("Time (s)", 112, true), new("Delta (ms)", 88, true), new("ID", 92), new("Message / signal", 210),
        new("Dir", 44), new("Type", 62), new("Length", 60, true), new("Data", 230),
    ];
    private readonly List<TraceRow> _rows = [];
    private bool _following = true;

    static TraceView() => ModelProperty.Changed.AddClassHandler<TraceView>((view, _) => view.UpdateRows());

    public TraceModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public bool Following
    {
        get => _following;
        set
        {
            if (!SetAndRaise(FollowingProperty, ref _following, value) || !value) return;
            UpdateRows(scrollToEnd: true);
        }
    }

    /// <summary>Raised when a signal line is double-clicked.</summary>
    public event Action<MessageDefinition, SignalDefinition>? SignalActivated;

    protected override IReadOnlyList<RowColumn> Columns => _columns;
    protected override long RowCount => Model?.RowCount ?? 0;

    protected override string EmptyText => Model?.Data == null
        ? "No measurement yet. Choose a port and press Start, or open a recording from the File menu."
        : Model.Filter.IsEmpty ? "Waiting for frames." : "No frame matches the filter.";

    public void RefreshRows() => UpdateRows(Following && Model is { Mode: TraceMode.Chronological, Paused: false });

    protected override void OnScrolledByUser(bool atEnd) => SetAndRaise(FollowingProperty, ref _following, atEnd);

    protected override void DrawRows(DrawingContext context, long first, int count)
    {
        Model!.GetRows(first, count, _rows);
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var selected = first + i == SelectedRow;
            DrawRowBackground(context, i, selected ? "Selection" : row.Frame.IsTransmitted ? "TransmitRow" : row.Frame.IsError ? "Warning" : null);
            if (row.Signal is { } signal)
            {
                DrawCell(context, i, 3, signal.Signal.Name, ChevronWidth + 12, "Muted");
                DrawCell(context, i, 7, $"{signal.Text} {signal.Signal.Unit}");
                continue;
            }
            var frame = row.Frame;
            DrawCell(context, i, 0, frame.Seconds.ToString("F6", CultureInfo.InvariantCulture));
            DrawCell(context, i, 1, row.DeltaMs.ToString("F3", CultureInfo.InvariantCulture), brush: "Muted");
            if (frame.IsError)
            {
                DrawCell(context, i, 3, "Error frame", ChevronWidth);
                continue;
            }
            DrawCell(context, i, 2, FormatId(frame));
            if (row.Expandable) DrawChevron(context, i, row.Expanded);
            DrawCell(context, i, 3, row.Message?.Name ?? "", ChevronWidth);
            DrawCell(context, i, 4, frame.IsTransmitted ? "Tx" : "Rx");
            DrawCell(context, i, 5, frame.IsRemote ? "Remote" : "Data");
            DrawCell(context, i, 6, frame.Length.ToString(CultureInfo.InvariantCulture));
            DrawCell(context, i, 7, FormatData(frame));
        }
    }

    protected override void OnRowPressed(long row, double x, PointerPressedEventArgs e)
    {
        if (Model?.GetRow(row) is not { } target) return;
        if (target.Signal is { } value)
        {
            if (e.ClickCount == 2) SignalActivated?.Invoke(target.Message!, value.Signal);
            return;
        }
        var (left, _) = CellBounds(3);
        if (e.ClickCount == 2 || (x >= left - 6 && x < left + ChevronWidth)) ToggleRow(row);
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Model == null || SelectedRow < 0) return;
        if (e.Key is Key.Enter or Key.Space)
        {
            ToggleRow(SelectedRow);
            e.Handled = true;
        }
        else if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Model.GetRow(SelectedRow) is { } row)
        {
            e.Handled = true;
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(Describe(row));
        }
    }

    public static string FormatId(in CanFrame frame) =>
        frame.IsExtended ? frame.Id.ToString("X8", CultureInfo.InvariantCulture) + "x" : frame.Id.ToString("X3", CultureInfo.InvariantCulture);

    public static string FormatData(in CanFrame frame)
    {
        Span<byte> data = stackalloc byte[8];
        var count = frame.CopyData(data);
        var text = new StringBuilder(24);
        for (var i = 0; i < count; i++)
        {
            if (i > 0) text.Append(' ');
            text.Append(data[i].ToString("X2", CultureInfo.InvariantCulture));
        }
        return text.ToString();
    }

    public static string Describe(TraceRow row)
    {
        if (row.Signal is { } signal) return $"{signal.Signal.Name}\t{signal.Text}\t{signal.Signal.Unit}";
        var frame = row.Frame;
        return string.Create(CultureInfo.InvariantCulture,
            $"{frame.Seconds:F6}\t{FormatId(frame)}\t{row.Message?.Name}\t{(frame.IsTransmitted ? "Tx" : "Rx")}\t{frame.Length}\t{FormatData(frame)}");
    }

    private void ToggleRow(long row)
    {
        // New rows below must not push the row being read out of view.
        SetAndRaise(FollowingProperty, ref _following, false);
        Model!.Toggle(row);
        UpdateRows();
    }

    private void DrawChevron(DrawingContext context, int visibleIndex, bool expanded)
    {
        var x = CellBounds(3).X + 4;
        var y = RowTop(visibleIndex) + RowHeight / 2;
        var pen = Ink.Pen("Muted", 1.5);
        if (expanded)
        {
            context.DrawLine(pen, new Point(x - 3, y - 2), new Point(x + 1, y + 2));
            context.DrawLine(pen, new Point(x + 1, y + 2), new Point(x + 5, y - 2));
        }
        else
        {
            context.DrawLine(pen, new Point(x - 1, y - 4), new Point(x + 3, y));
            context.DrawLine(pen, new Point(x + 3, y), new Point(x - 1, y + 4));
        }
    }
}
