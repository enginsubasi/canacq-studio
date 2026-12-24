using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CanAcq.App.ViewModels;
using CanAcq.Core.Calibration;

namespace CanAcq.App.Controls;

/// <summary>Shows a value, curve, or map as a table. Darker cells hold larger values; changed cells are underlined.</summary>
public sealed class CharacteristicGrid : Control
{
    private const double CellWidth = 74, CellHeight = 27, HeaderWidth = 86;
    private Ink? _ink;
    private CharacteristicViewModel? _model;
    private (int Row, int Column) _anchor;
    private (int Row, int Column) _end;

    public CharacteristicGrid()
    {
        Focusable = true;
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => { _ink = null; InvalidateVisual(); };
    }

    public event Action? SelectionChanged;

    /// <summary>Raised when the user starts typing a value.</summary>
    public event Action<string>? TextTyped;

    /// <summary>The selected cells as rows and columns, both ends included.</summary>
    public (int Top, int Left, int Bottom, int Right) Selection =>
        (Math.Min(_anchor.Row, _end.Row), Math.Min(_anchor.Column, _end.Column), Math.Max(_anchor.Row, _end.Row), Math.Max(_anchor.Column, _end.Column));

    public void Show(CharacteristicViewModel? model)
    {
        if (model != _model) (_anchor, _end) = ((0, 0), (0, 0));
        _model = model;
        InvalidateMeasure();
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    protected override Size MeasureOverride(Size availableSize) => _model?.Values == null
        ? new Size(200, 60)
        : new Size(HeaderWidth + CellWidth * _model.Definition.Columns + 2, CellHeight * (_model.Definition.Rows + 1) + 2);

    public override void Render(DrawingContext context)
    {
        var ink = _ink ??= new Ink(this);
        context.FillRectangle(ink["Pane"], new Rect(Bounds.Size));
        if (_model is not { Values: { } values } model) return;
        var c = model.Definition;
        var low = values.Min();
        var high = values.Max();

        var corner = c.Shape == A2lShape.Map ? $"{c.Axes[1].Name} \\ {c.Axes[0].Name}" : c.Shape == A2lShape.Curve ? c.Axes[0].Name : "";
        Label(corner, 4, 0, HeaderWidth - 8, "Muted", false);
        for (var column = 0; column < c.Columns; column++)
            if (model.Axes.Count > 0) Label(c.Axes[0].Conversion.Format(model.Axes[0][column]), HeaderWidth + column * CellWidth, 0, CellWidth - 8, "Muted", true);
        for (var row = 0; row < c.Rows; row++)
        {
            var top = (row + 1) * CellHeight;
            if (model.Axes.Count > 1) Label(c.Axes[1].Conversion.Format(model.Axes[1][row]), 4, top, HeaderWidth - 14, "Muted", true);
            else if (c.Shape == A2lShape.Curve || c.Shape == A2lShape.Value) Label(c.Conversion.Unit, 4, top, HeaderWidth - 14, "Muted", true);
            for (var column = 0; column < c.Columns; column++)
            {
                var index = c.Index(row, column);
                var cell = new Rect(HeaderWidth + column * CellWidth, top, CellWidth - 2, CellHeight - 2);
                context.FillRectangle(ink["Header"], cell);
                // Text stays readable because the tint never gets strong.
                if (high > low)
                    using (context.PushOpacity(0.08 + 0.37 * (values[index] - low) / (high - low))) context.FillRectangle(ink["Series1"], cell);
                Label(c.Conversion.Format(values[index]), cell.X, top, CellWidth - 10, "Text", true);
                if (model.Reference is { } reference && Math.Abs(reference[index] - values[index]) > 1e-9)
                    context.FillRectangle(ink["Live"], new Rect(cell.X, cell.Bottom - 3, cell.Width, 3));
            }
        }
        var s = Selection;
        context.DrawRectangle(null, ink.Pen("Text", 2), new Rect(
            HeaderWidth + s.Left * CellWidth, (s.Top + 1) * CellHeight, (s.Right - s.Left + 1) * CellWidth - 2, (s.Bottom - s.Top + 1) * CellHeight - 2));

        void Label(string text, double x, double y, double width, string brush, bool right) => ink.Mono(context, text, x, y + 5, width, brush, right);
    }

    /// <summary>Applies a function to the selected cells and returns all values.</summary>
    public double[]? Edit(Func<double, double> change)
    {
        if (_model is not { Values: { } values } model) return null;
        var result = values.ToArray();
        var s = Selection;
        for (var row = s.Top; row <= s.Bottom; row++)
            for (var column = s.Left; column <= s.Right; column++)
            {
                var index = model.Definition.Index(row, column);
                result[index] = Math.Clamp(change(result[index]), model.Definition.Low, model.Definition.High);
            }
        return result;
    }

    /// <summary>Fills the selection between its corner cells, linearly along the axis values.</summary>
    public double[]? Interpolate()
    {
        if (_model is not { Values: { } values } model) return null;
        var c = model.Definition;
        var s = Selection;
        var result = values.ToArray();
        double Share(int axis, int from, int to, int at)
        {
            if (from == to) return 0;
            var points = axis < model.Axes.Count ? model.Axes[axis] : null;
            return points != null && points[to] != points[from] ? (points[at] - points[from]) / (points[to] - points[from]) : (double)(at - from) / (to - from);
        }
        double Corner(int row, int column) => values[c.Index(row, column)];
        for (var row = s.Top; row <= s.Bottom; row++)
            for (var column = s.Left; column <= s.Right; column++)
            {
                var (y, x) = (Share(1, s.Top, s.Bottom, row), Share(0, s.Left, s.Right, column));
                result[c.Index(row, column)] = (1 - y) * ((1 - x) * Corner(s.Top, s.Left) + x * Corner(s.Top, s.Right))
                    + y * ((1 - x) * Corner(s.Bottom, s.Left) + x * Corner(s.Bottom, s.Right));
            }
        return result;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (CellAt(e.GetPosition(this)) is not { } cell) return;
        _end = cell;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _anchor = cell;
        e.Pointer.Capture(this);
        Changed();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!ReferenceEquals(e.Pointer.Captured, this) || CellAt(e.GetPosition(this)) is not { } cell || cell == _end) return;
        _end = cell;
        Changed();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        (int, int)? step = e.Key switch { Key.Up => (-1, 0), Key.Down => (1, 0), Key.Left => (0, -1), Key.Right => (0, 1), _ => null };
        if (step is not var (rows, columns) || _model == null) return;
        _end = (Math.Clamp(_end.Row + rows, 0, _model.Definition.Rows - 1), Math.Clamp(_end.Column + columns, 0, _model.Definition.Columns - 1));
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _anchor = _end;
        e.Handled = true;
        Changed();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Text is not { Length: 1 } text || !(char.IsAsciiDigit(text[0]) || text[0] is '-' or '.' or ',')) return;
        e.Handled = true;
        TextTyped?.Invoke(text);
    }

    private (int, int)? CellAt(Point point)
    {
        if (_model?.Values == null) return null;
        var column = (int)Math.Floor((point.X - HeaderWidth) / CellWidth);
        var row = (int)Math.Floor(point.Y / CellHeight) - 1;
        return row < 0 || column < 0 || row >= _model.Definition.Rows || column >= _model.Definition.Columns ? null : (row, column);
    }

    private void Changed()
    {
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }
}

/// <summary>Working values of a curve, or of one row of a map, next to the reference.</summary>
public sealed class CurveView : ChartView
{
    private double[] _x = [], _working = [], _reference = [];

    public CurveView() => EmptyText = "Curves and rows of maps are drawn here.";

    protected override bool IsEmpty => _x.Length < 2;

    public void Show(double[] x, double[] working, double[] reference, string xTitle, string yTitle)
    {
        (_x, _working, _reference, XTitle, YTitle) = (x, working, reference, xTitle, yTitle);
        InvalidateVisual();
    }

    protected override void DrawContent(DrawingContext context)
    {
        var area = PlotArea;
        var all = _working.Concat(_reference).ToList();
        var (bottom, top) = DrawAxis(context, all.Min(), all.Max(), vertical: true);
        var (left, right) = DrawAxis(context, _x.Min(), _x.Max(), vertical: false);
        Point At(double x, double y) => new(area.Left + (x - left) / (right - left) * area.Width, area.Bottom - (y - bottom) / (top - bottom) * area.Height);
        foreach (var (values, brush) in new[] { (_reference, "Series2"), (_working, "Series1") })
        {
            for (var i = 1; i < _x.Length; i++) context.DrawLine(Ink.Pen(brush, 2), At(_x[i - 1], values[i - 1]), At(_x[i], values[i]));
            for (var i = 0; i < _x.Length; i++) context.DrawEllipse(Ink[brush], Ink.Pen("Pane", 1.5), At(_x[i], values[i]), 4, 4);
        }
        // Legend at the right of the title line.
        var reference = Ink.Text("Reference");
        var working = Ink.Text("Working");
        var x2 = area.Right - reference.Width;
        context.DrawText(reference, new Point(x2, 5));
        context.FillRectangle(Ink["Series2"], new Rect(x2 - 16, 11, 11, 3));
        var x1 = x2 - 30 - working.Width;
        context.DrawText(working, new Point(x1, 5));
        context.FillRectangle(Ink["Series1"], new Rect(x1 - 16, 11, 11, 3));
        if (Pointer is not { } p) return;
        var near = Enumerable.Range(0, _x.Length).MinBy(i => Math.Abs(At(_x[i], 0).X - p.X));
        var text = Ink.Text(string.Create(CultureInfo.InvariantCulture, $"{_x[near]:G5}: {_working[near]:G5}, reference {_reference[near]:G5}"));
        context.DrawText(text, new Point(Math.Clamp(At(_x[near], 0).X - text.Width / 2, area.Left, Math.Max(area.Left, area.Right - text.Width)), area.Top + 2));
    }
}
