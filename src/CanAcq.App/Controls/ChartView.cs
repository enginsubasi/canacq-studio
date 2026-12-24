using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CanAcq.Core.Analysis;

namespace CanAcq.App.Controls;

/// <summary>Common frame of the small charts: axes with round values and a readout for the pointer position.</summary>
public abstract class ChartView : Control
{
    protected const double Left = 58;
    protected const double Top = 26;
    protected const double Bottom = 42;
    private const double Right = 14;
    private Ink? _ink;

    protected ChartView()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => { _ink = null; InvalidateVisual(); };
    }

    protected Ink Ink => _ink ??= new Ink(this);
    protected Point? Pointer { get; private set; }
    protected Rect PlotArea => new(Left, Top, Math.Max(1, Bounds.Width - Left - Right), Math.Max(1, Bounds.Height - Top - Bottom));
    protected string XTitle { get; set; } = "";
    protected string YTitle { get; set; } = "";
    protected string EmptyText { get; set; } = "";
    protected abstract bool IsEmpty { get; }

    protected abstract void DrawContent(DrawingContext context);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Ink["Pane"], new Rect(Bounds.Size));
        if (IsEmpty)
        {
            var hint = Ink.Text(EmptyText, "Muted", 13);
            hint.MaxTextWidth = Math.Max(50, Bounds.Width - 40);
            hint.TextAlignment = TextAlignment.Center;
            context.DrawText(hint, new Point(20, Math.Max(8, (Bounds.Height - hint.Height) / 2)));
            return;
        }
        DrawContent(context);
        context.DrawText(Ink.Text(YTitle, "Muted"), new Point(10, 5));
        var x = Ink.Text(XTitle, "Muted");
        context.DrawText(x, new Point(Math.Max(0, PlotArea.Right - x.Width), Bounds.Height - 18));
    }

    protected (double Low, double High) DrawAxis(DrawingContext context, double low, double high, bool vertical)
    {
        var area = PlotArea;
        if (!(high > low)) (low, high) = (low - Math.Max(1, Math.Abs(low) * .05), low + Math.Max(1, Math.Abs(low) * .05));
        var step = AxisTicks.Step(high - low, (int)Math.Clamp((vertical ? area.Height / 45 : area.Width / 75), 1, 10));
        low = Math.Floor(low / step + 1e-9) * step;
        high = Math.Ceiling(high / step - 1e-9) * step;
        for (var i = 0; low + i * step <= high + step * 1e-6; i++)
        {
            var value = low + i * step;
            var share = (value - low) / (high - low);
            var label = Ink.Text(AxisTicks.Format(value, step), "Muted", 11.5);
            if (vertical)
            {
                var y = Math.Round(area.Bottom - share * area.Height) + .5;
                context.DrawLine(Ink.Pen("Line"), new Point(area.Left, y), new Point(area.Right, y));
                context.DrawText(label, new Point(Math.Max(0, area.Left - 8 - label.Width), y - label.Height / 2));
            }
            else context.DrawText(label, new Point(Math.Min(area.Left + share * area.Width - label.Width / 2, Bounds.Width - label.Width - 2), area.Bottom + 5));
        }
        return (low, high);
    }

    protected void DrawReadout(DrawingContext context, string text)
    {
        var label = Ink.Text(text);
        context.DrawText(label, new Point(Math.Max(0, PlotArea.Right - label.Width), 5));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Pointer = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Pointer = null;
        InvalidateVisual();
    }
}

public sealed class HistogramView : ChartView
{
    private Histogram _data = Histogram.Empty;

    public HistogramView() => (YTitle, EmptyText) = ("Count", "Choose a message or signal.");

    protected override bool IsEmpty => _data.Total == 0;

    public void Show(Histogram data, string title)
    {
        _data = data;
        XTitle = title;
        InvalidateVisual();
    }

    protected override void DrawContent(DrawingContext context)
    {
        var area = PlotArea;
        var (_, top) = DrawAxis(context, 0, _data.Counts.Max(), vertical: true);
        var end = _data.Low + _data.Width * _data.Counts.Count;
        var (low, high) = DrawAxis(context, _data.Low, end, vertical: false);
        double ToX(double value) => area.Left + (value - low) / (high - low) * area.Width;
        var readout = $"mean {_data.Mean:G5}   deviation {_data.Deviation:G4}   min {_data.Minimum:G5}   max {_data.Maximum:G5}";
        for (var i = 0; i < _data.Counts.Count; i++)
        {
            if (_data.Counts[i] == 0) continue;
            var from = _data.Low + i * _data.Width;
            var (left, right) = (ToX(from), ToX(from + _data.Width));
            // Rare values must stay visible next to very common ones.
            var height = Math.Max(2, _data.Counts[i] / top * area.Height);
            var hovered = Pointer is { } p && p.X >= left && p.X < right && p.Y > Top;
            context.FillRectangle(Ink[hovered ? "Accent" : "Series1"], new Rect(left + .5, area.Bottom - height, Math.Max(1, right - left - 1.5), height), 2);
            if (hovered) readout = $"{from:G5} to {from + _data.Width:G5}: {_data.Counts[i]:N0}";
        }
        DrawReadout(context, readout);
    }
}

public sealed class ScatterView : ChartView
{
    private IReadOnlyList<(double X, double Y)> _points = [];

    public ScatterView() => EmptyText = "Choose two signals.";

    protected override bool IsEmpty => _points.Count == 0;

    public void Show(IReadOnlyList<(double X, double Y)> points, string x, string y)
    {
        (_points, XTitle, YTitle) = (points, x, y);
        InvalidateVisual();
    }

    protected override void DrawContent(DrawingContext context)
    {
        var area = PlotArea;
        var (bottom, top) = DrawAxis(context, _points.Min(p => p.Y), _points.Max(p => p.Y), vertical: true);
        var (left, right) = DrawAxis(context, _points.Min(p => p.X), _points.Max(p => p.X), vertical: false);
        var ring = new ImmutablePen((IImmutableBrush)Ink["Pane"], .6);
        (double Distance, Point At, (double X, double Y) Value)? nearest = null;
        foreach (var (x, y) in _points)
        {
            var at = new Point(area.Left + (x - left) / (right - left) * area.Width, area.Bottom - (y - bottom) / (top - bottom) * area.Height);
            context.DrawEllipse(Ink["Series1"], ring, at, 3, 3);
            if (Pointer is not { } p) continue;
            var distance = Math.Pow(p.X - at.X, 2) + Math.Pow(p.Y - at.Y, 2);
            if (distance < 400 && (nearest == null || distance < nearest.Value.Distance)) nearest = (distance, at, (x, y));
        }
        if (nearest is not { } hit) return;
        context.DrawEllipse(null, Ink.Pen("Text", 1.5), hit.At, 6, 6);
        DrawReadout(context, $"{hit.Value.X:G5} / {hit.Value.Y:G5}");
    }
}

/// <summary>Bus load over the whole measurement with trigger marks. A click or drag chooses the visible time.</summary>
public sealed class OverviewView : Control
{
    private Ink? _ink;
    private double[] _load = [];
    private IReadOnlyList<long> _marks = [];
    private ViewModels.PlotModel? _model;

    public OverviewView()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => { _ink = null; InvalidateVisual(); };
    }

    public event Action? Changed;

    private Ink Ink => _ink ??= new Ink(this);

    public void Show(ViewModels.PlotModel model, double[] load, IReadOnlyList<long> marks)
    {
        (_model, _load, _marks) = (model, load, marks);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Ink["Pane"], new Rect(Bounds.Size));
        if (_model is not { EndNs: > 0 } model) return;
        var bottom = Bounds.Height - 20;
        double ToX(double ns) => ns / model.EndNs * Bounds.Width;
        var columns = (int)Math.Max(1, Bounds.Width / 3);
        for (var c = 0; c < columns && _load.Length > 0; c++)
        {
            var from = (int)((double)c / columns * _load.Length);
            var to = Math.Clamp((int)((double)(c + 1) / columns * _load.Length), from + 1, _load.Length);
            var peak = 0.0;
            for (var i = from; i < to; i++) peak = Math.Max(peak, _load[i]);
            var height = Math.Clamp(peak, 0, 1) * (bottom - 4);
            context.FillRectangle(Ink["Line"], new Rect(c * 3, bottom - height, 2, height));
        }
        foreach (var mark in _marks) context.FillRectangle(Ink["Series4"], new Rect(ToX(mark) - 1, 0, 2, bottom));

        var visible = new Rect(ToX(model.FromNs), 1, Math.Max(3, ToX(model.SpanNs)), bottom - 2).Intersect(new Rect(0, 0, Bounds.Width, bottom));
        using (context.PushOpacity(.2)) context.FillRectangle(Ink["Accent"], visible);
        context.DrawRectangle(null, Ink.Pen("Accent", 1.5), visible);

        var seconds = model.EndNs / 1e9;
        var step = AxisTicks.Step(seconds, (int)Math.Clamp(Bounds.Width / 110, 1, 12));
        for (var i = 0; i * step <= seconds; i++)
        {
            var label = Ink.Text(AxisTicks.Format(i * step, step) + " s", "Muted", 11.5);
            context.DrawText(label, new Point(Math.Clamp(ToX(i * step * 1e9) - label.Width / 2, 0, Math.Max(0, Bounds.Width - label.Width)), bottom + 2));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Pointer.Capture(this);
        MoveTo(e.GetPosition(this).X);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ReferenceEquals(e.Pointer.Captured, this)) MoveTo(e.GetPosition(this).X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
    }

    private void MoveTo(double x)
    {
        if (_model == null || Bounds.Width <= 0) return;
        var center = (long)(x / Bounds.Width * _model.EndNs);
        _model.SetRange(center - _model.SpanNs / 2, center - _model.SpanNs / 2 + _model.SpanNs);
        InvalidateVisual();
        Changed?.Invoke();
    }
}
