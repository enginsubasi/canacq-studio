using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace CanAcq.App.Controls;

public sealed class RowColumn(string title, double width, bool alignRight = false)
{
    public string Title { get; } = title;
    public double Width { get; set; } = width;
    public bool AlignRight { get; } = alignRight;
}

/// <summary>
/// Base for tables that draw only their visible rows, so cost does not depend on the number of rows.
/// Column borders can be dragged. The last column takes the remaining width.
/// </summary>
public abstract class RowsView : Control
{
    protected const double RowHeight = 21;
    protected const double HeaderHeight = 26;
    private const double CellPadding = 8;
    private const double ScrollBarWidth = 14;

    private readonly ScrollBar _scrollBar = new()
    {
        Orientation = Orientation.Vertical, AllowAutoHide = false, Visibility = ScrollBarVisibility.Visible,
    };
    private Ink? _ink;
    private int _resizing = -1;
    private bool _updating;

    protected RowsView()
    {
        ClipToBounds = true;
        Focusable = true;
        VisualChildren.Add(_scrollBar);
        LogicalChildren.Add(_scrollBar);
        _scrollBar.ValueChanged += (_, _) =>
        {
            if (_updating) return;
            FirstRow = (long)Math.Round(_scrollBar.Value);
            OnScrolledByUser(FirstRow >= MaxFirstRow);
            InvalidateVisual();
        };
        ActualThemeVariantChanged += (_, _) => { _ink = null; InvalidateVisual(); };
    }

    protected abstract IReadOnlyList<RowColumn> Columns { get; }
    protected abstract long RowCount { get; }
    protected abstract string EmptyText { get; }

    protected long FirstRow { get; private set; }
    protected int VisibleRows => Math.Max(1, (int)((Bounds.Height - HeaderHeight) / RowHeight));
    protected long MaxFirstRow => Math.Max(0, RowCount - VisibleRows);
    protected Ink Ink => _ink ??= new Ink(this);

    public long SelectedRow { get; protected set; } = -1;

    protected abstract void DrawRows(DrawingContext context, long first, int count);
    protected virtual void OnScrolledByUser(bool atEnd) { }
    protected virtual void OnRowPressed(long row, double x, PointerPressedEventArgs e) { }
    protected virtual void OnSelectionChanged() { }

    /// <summary>Updates the scroll bar after the number of rows changed and redraws.</summary>
    public void UpdateRows(bool scrollToEnd = false)
    {
        if (scrollToEnd || FirstRow > MaxFirstRow) FirstRow = MaxFirstRow;
        _updating = true;
        _scrollBar.Maximum = MaxFirstRow;
        _scrollBar.ViewportSize = VisibleRows;
        _scrollBar.LargeChange = VisibleRows;
        _scrollBar.SmallChange = 1;
        _scrollBar.Value = FirstRow;
        _scrollBar.IsEnabled = MaxFirstRow > 0;
        _updating = false;
        InvalidateVisual();
    }

    public void ScrollTo(long row)
    {
        FirstRow = Math.Clamp(row, 0, MaxFirstRow);
        OnScrolledByUser(false);
        UpdateRows();
    }

    public void Select(long row, bool reveal)
    {
        SelectedRow = row;
        if (reveal && row >= 0 && (row < FirstRow || row >= FirstRow + VisibleRows)) ScrollTo(row - VisibleRows / 3);
        OnSelectionChanged();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width - ScrollBarWidth;
        // Painting the background also makes the whole area receive pointer input.
        context.FillRectangle(Ink["Pane"], new Rect(Bounds.Size));
        if (RowCount == 0)
        {
            var text = Ink.Text(EmptyText, "Muted", 13);
            text.MaxTextWidth = Math.Max(50, width - 40);
            text.TextAlignment = TextAlignment.Center;
            context.DrawText(text, new Point(20, HeaderHeight + Math.Max(8, (Bounds.Height - HeaderHeight - text.Height) / 2)));
        }
        else
        {
            var count = (int)Math.Min(VisibleRows + 1, RowCount - FirstRow);
            DrawRows(context, FirstRow, count);
        }

        context.FillRectangle(Ink["Header"], new Rect(0, 0, Bounds.Width, HeaderHeight));
        context.DrawLine(Ink.Pen("Line"), new Point(0, HeaderHeight - .5), new Point(Bounds.Width, HeaderHeight - .5));
        for (var i = 0; i < Columns.Count; i++)
        {
            var (x, w) = CellBounds(i);
            if (w <= 0) continue;
            var title = Ink.Text(Columns[i].Title, "Muted");
            title.MaxTextWidth = w;
            title.MaxLineCount = 1;
            title.Trimming = TextTrimming.CharacterEllipsis;
            context.DrawText(title, new Point(Columns[i].AlignRight ? x + w - Math.Min(w, title.Width) : x, (HeaderHeight - title.Height) / 2));
        }
    }

    protected double RowTop(int visibleIndex) => HeaderHeight + visibleIndex * RowHeight;

    protected void DrawRowBackground(DrawingContext context, int visibleIndex, string? brush)
    {
        var top = RowTop(visibleIndex);
        if (brush != null) context.FillRectangle(Ink[brush], new Rect(0, top, Bounds.Width - ScrollBarWidth, RowHeight));
        context.DrawLine(Ink.Pen("RowLine"), new Point(0, top + RowHeight - .5), new Point(Bounds.Width - ScrollBarWidth, top + RowHeight - .5));
    }

    protected void DrawCell(DrawingContext context, int visibleIndex, int column, string text, double indent = 0, string brush = "Text")
    {
        var (x, width) = CellBounds(column);
        Ink.Mono(context, text, x + indent, RowTop(visibleIndex) + 3, width - indent, brush, Columns[column].AlignRight);
    }

    protected (double X, double Width) CellBounds(int column)
    {
        double x = 0;
        for (var i = 0; i < column; i++) x += Columns[i].Width;
        var width = column == Columns.Count - 1
            ? Math.Max(Columns[column].Width, Bounds.Width - ScrollBarWidth - x)
            : Columns[column].Width;
        return (x + CellPadding, width - 2 * CellPadding);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _scrollBar.Measure(availableSize);
        return new Size(
            double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 200 : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _scrollBar.Arrange(new Rect(finalSize.Width - ScrollBarWidth, HeaderHeight, ScrollBarWidth, Math.Max(0, finalSize.Height - HeaderHeight)));
        return finalSize;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) UpdateRows();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        MoveView((long)-Math.Round(e.Delta.Y * 3));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var position = e.GetPosition(this);
        if (position.Y < HeaderHeight)
        {
            _resizing = BorderAt(position.X);
            if (_resizing >= 0) e.Pointer.Capture(this);
            return;
        }
        if (position.X > Bounds.Width - ScrollBarWidth) return;
        var row = FirstRow + (long)((position.Y - HeaderHeight) / RowHeight);
        if (row >= RowCount) return;
        Select(row, reveal: false);
        OnRowPressed(row, position.X, e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_resizing >= 0)
        {
            double left = 0;
            for (var i = 0; i < _resizing; i++) left += Columns[i].Width;
            Columns[_resizing].Width = Math.Max(30, position.X - left);
            InvalidateVisual();
            return;
        }
        Cursor = position.Y < HeaderHeight && BorderAt(position.X) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _resizing = -1;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        long? target = e.Key switch
        {
            Key.Up => SelectedRow - 1,
            Key.Down => SelectedRow + 1,
            Key.PageUp => SelectedRow - VisibleRows,
            Key.PageDown => SelectedRow + VisibleRows,
            Key.Home => 0,
            Key.End => RowCount - 1,
            _ => null,
        };
        if (target == null || RowCount == 0) return;
        var row = Math.Clamp(target.Value, 0, RowCount - 1);
        Select(row, reveal: false);
        if (row < FirstRow) ScrollTo(row);
        else if (row >= FirstRow + VisibleRows) ScrollTo(row - VisibleRows + 1);
        if (e.Key == Key.End) OnScrolledByUser(true);
        e.Handled = true;
    }

    private void MoveView(long rows)
    {
        FirstRow = Math.Clamp(FirstRow + rows, 0, MaxFirstRow);
        OnScrolledByUser(FirstRow >= MaxFirstRow);
        UpdateRows();
    }

    private int BorderAt(double x)
    {
        double edge = 0;
        for (var i = 0; i < Columns.Count - 1; i++)
        {
            edge += Columns[i].Width;
            if (Math.Abs(edge - x) < 5) return i;
        }
        return -1;
    }
}
