using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CanAcq.App.ViewModels;
using CanAcq.Core.Analysis;

namespace CanAcq.App.Controls;

/// <summary>
/// Draws one lane per signal on a common time axis. Wheel zooms, dragging pans, a click places cursor 1,
/// a click with Shift places cursor 2, and a double click shows everything.
/// </summary>
public sealed class PlotView : Control
{
    private const double Left = 56;
    private const double Right = 12;
    private const double Bottom = 22;
    private const double LaneTitle = 20;
    private const double CursorStrip = 16;

    private readonly List<Sample> _samples = [];
    private Ink? _ink;
    private IReadOnlyList<WatchedSignalViewModel> _lanes = [];
    private Point? _pressed;
    private long _pressedFrom;
    private bool _dragging;

    public PlotView()
    {
        ClipToBounds = true;
        Focusable = true;
        ActualThemeVariantChanged += (_, _) => { _ink = null; InvalidateVisual(); };
    }

    public PlotModel Model { get; set; } = new();

    /// <summary>Raised after the user changed the range or a cursor.</summary>
    public event Action? Changed;

    private Ink Ink => _ink ??= new Ink(this);
    private double PlotWidth => Math.Max(1, Bounds.Width - Left - Right);

    public void Show(IReadOnlyList<WatchedSignalViewModel> lanes)
    {
        _lanes = lanes;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Ink["Pane"], new Rect(Bounds.Size));
        if (_lanes.Count == 0)
        {
            var hint = Ink.Text("Load a database, then add signals to plot them here.", "Muted", 13);
            hint.MaxTextWidth = Math.Max(50, Bounds.Width - 40);
            hint.TextAlignment = TextAlignment.Center;
            context.DrawText(hint, new Point(20, Math.Max(8, (Bounds.Height - hint.Height) / 2)));
            return;
        }

        var top = Model.Cursor1 != null ? CursorStrip : 0;
        var laneHeight = (Bounds.Height - Bottom - top) / _lanes.Count;
        DrawTimeAxis(context);
        for (var i = 0; i < _lanes.Count; i++) DrawLane(context, _lanes[i], top + i * laneHeight, laneHeight);
        DrawCursor(context, Model.Cursor1, "1");
        DrawCursor(context, Model.Cursor2, "2");
        // Titles come last so that a cursor line never crosses the numbers it explains.
        for (var i = 0; i < _lanes.Count; i++) DrawLaneTitle(context, _lanes[i], top + i * laneHeight);
    }

    private void DrawTimeAxis(DrawingContext context)
    {
        var bottom = Bounds.Height - Bottom;
        var span = Model.SpanNs / 1e9;
        var step = AxisTicks.Step(span, (int)Math.Clamp(PlotWidth / 90, 2, 12));
        var first = Math.Ceiling(Model.FromNs / 1e9 / step) * step;
        for (var tick = 0; first + tick * step <= Model.ToNs / 1e9 + step * 1e-6; tick++)
        {
            var value = first + tick * step;
            var x = ToX((long)(value * 1e9));
            context.DrawLine(Ink.Pen("RowLine"), new Point(x, 0), new Point(x, bottom));
            var label = Ink.Text(AxisTicks.Format(value, step) + " s", "Muted", 11.5);
            var labelX = Math.Clamp(x - label.Width / 2, 0, Math.Max(0, Bounds.Width - label.Width - 6));
            context.DrawText(label, new Point(labelX, bottom + 4));
        }
    }

    private void DrawLane(DrawingContext context, WatchedSignalViewModel lane, double top, double height)
    {
        var plotTop = top + LaneTitle;
        var plotHeight = Math.Max(4, height - LaneTitle - 6);
        _samples.Clear();
        lane.Series?.CopyRange(Model.FromNs, Model.ToNs, (int)PlotWidth, _samples);
        var (low, high) = Range(_samples);
        var step = AxisTicks.Step(high - low, plotHeight > 70 ? 3 : 1);
        var lowTick = Math.Floor(low / step + 1e-9) * step;
        var highTick = Math.Ceiling(high / step - 1e-9) * step;
        if (highTick <= lowTick) highTick = lowTick + step;
        double ToY(double value) => plotTop + plotHeight * (highTick - value) / (highTick - lowTick);

        for (var tick = 0; lowTick + tick * step <= highTick + step * 1e-6; tick++)
        {
            var value = lowTick + tick * step;
            var y = Math.Round(ToY(value)) + .5;
            context.DrawLine(Ink.Pen("Line"), new Point(Left, y), new Point(Left + PlotWidth, y));
            if (_samples.Count == 0) continue;
            var label = Ink.Text(AxisTicks.Format(value, step), "Muted", 11.5);
            context.DrawText(label, new Point(Math.Max(0, Left - 8 - label.Width), y - label.Height / 2));
        }
        if (_samples.Count == 0) return;

        var pen = new ImmutablePen((IImmutableBrush)Ink.Series(lane.ColorIndex), 1.8, null, PenLineCap.Round, PenLineJoin.Round);
        var stepped = lane.Signal?.ValueNames.Count > 0;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(ToX(_samples[0].TimeNs), ToY(_samples[0].Value)), false);
            var previousY = ToY(_samples[0].Value);
            foreach (var sample in _samples.Skip(1))
            {
                var point = new Point(ToX(sample.TimeNs), ToY(sample.Value));
                if (stepped) path.LineTo(new Point(point.X, previousY));
                path.LineTo(point);
                previousY = point.Y;
            }
            path.EndFigure(false);
        }
        using (context.PushClip(new Rect(Left, plotTop - 2, PlotWidth, plotHeight + 4)))
            context.DrawGeometry(null, pen, geometry);

        foreach (var time in new[] { Model.Cursor1, Model.Cursor2 })
        {
            if (time is not { } t || lane.Series?.At(t) is not { } at || t < Model.FromNs || t > Model.ToNs) continue;
            context.DrawEllipse(pen.Brush, new ImmutablePen((IImmutableBrush)Ink["Pane"], 2), new Point(ToX(t), ToY(at.Value)), 5, 5);
        }
    }

    private void DrawLaneTitle(DrawingContext context, WatchedSignalViewModel lane, double top)
    {
        var name = Ink.Text(lane.SignalName, size: 12.5);
        var text = Ink.Text(LaneDetails(lane), "Muted", 12);
        text.MaxTextWidth = Math.Max(10, PlotWidth - name.Width - 24);
        text.MaxLineCount = 1;
        text.Trimming = TextTrimming.CharacterEllipsis;
        context.FillRectangle(Ink["Pane"], new Rect(Left, top + 3, Math.Min(PlotWidth, 28 + name.Width + text.Width), 16));
        context.FillRectangle(Ink.Series(lane.ColorIndex), new Rect(Left, top + 6, 10, 10), 2);
        context.DrawText(name, new Point(Left + 16, top + 3));
        context.DrawText(text, new Point(Left + 24 + name.Width, top + 3));
    }

    /// <summary>The latest value, or the values at the cursors and their difference.</summary>
    public string LaneDetails(WatchedSignalViewModel lane)
    {
        if (lane.Signal == null) return "not in the loaded databases";
        var unit = lane.Unit.Length > 0 ? " " + lane.Unit : "";
        var first = Model.Cursor1 is { } t1 ? lane.Series?.At(t1) : null;
        var second = Model.Cursor2 is { } t2 ? lane.Series?.At(t2) : null;
        if (first == null) return lane.Series?.Last is { } last ? lane.Format(last.Value) + unit : "";
        if (second == null) return $"1: {lane.Format(first.Value.Value)}{unit}";
        var difference = second.Value.Value - first.Value.Value;
        var sign = difference >= 0 ? "+" : "";
        return $"1: {lane.Format(first.Value.Value)}   2: {lane.Format(second.Value.Value)}   difference {sign}{lane.Signal.Format(difference)}{unit}";
    }

    private void DrawCursor(DrawingContext context, long? time, string name)
    {
        if (time is not { } t || t < Model.FromNs || t > Model.ToNs) return;
        var x = Math.Round(ToX(t)) + .5;
        var pen = new ImmutablePen((IImmutableBrush)Ink["Text"], 1, new ImmutableDashStyle([4, 3], 0));
        context.DrawLine(pen, new Point(x, 16), new Point(x, Bounds.Height - Bottom));
        context.FillRectangle(Ink["Text"], new Rect(x - 8, 0, 16, 16), 3);
        var label = Ink.Text(name, "Pane", 11.5, FontWeight.SemiBold);
        context.DrawText(label, new Point(x - label.Width / 2, 8 - label.Height / 2));
    }

    /// <summary>Describes the cursor times, or how to set a cursor.</summary>
    public static string DescribeCursors(PlotModel model)
    {
        static string Time(long ns) => (ns / 1e9).ToString("F6", CultureInfo.InvariantCulture) + " s";
        return (model.Cursor1, model.Cursor2) switch
        {
            ({ } a, { } b) => $"1: {Time(a)}   2: {Time(b)}   difference {Time(b - a)}",
            ({ } a, null) => $"1: {Time(a)}",
            _ => "",
        };
    }

    private static (double Low, double High) Range(List<Sample> samples)
    {
        if (samples.Count == 0) return (0, 1);
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var sample in samples)
        {
            low = Math.Min(low, sample.Value);
            high = Math.Max(high, sample.Value);
        }
        if (high > low) return (low, high);
        var margin = Math.Max(1, Math.Abs(low) * 0.05);
        return (low - margin, high + margin);
    }

    private double ToX(long timeNs) => Left + (double)(timeNs - Model.FromNs) / Model.SpanNs * PlotWidth;

    private long ToTime(double x) => Model.FromNs + (long)(Math.Clamp((x - Left) / PlotWidth, 0, 1) * Model.SpanNs);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Model.Zoom(Math.Pow(0.8, e.Delta.Y), ToTime(e.GetPosition(this).X));
        e.Handled = true;
        NotifyChanged();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (e.ClickCount == 2)
        {
            Model.Fit();
            _pressed = null;
            NotifyChanged();
            return;
        }
        _pressed = e.GetPosition(this);
        _pressedFrom = Model.FromNs;
        _dragging = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressed is not { } start) return;
        var moved = e.GetPosition(this).X - start.X;
        if (!_dragging && Math.Abs(moved) < 4) return;
        _dragging = true;
        Model.Pan(_pressedFrom - (long)(moved / PlotWidth * Model.SpanNs) - Model.FromNs);
        NotifyChanged();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed is { } start && !_dragging)
        {
            // There is nothing to measure after the last sample.
            var time = Math.Min(ToTime(start.X), Model.EndNs);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && Model.Cursor1 != null) Model.Cursor2 = time;
            else Model.Cursor1 = time;
            NotifyChanged();
        }
        _pressed = null;
    }

    private void NotifyChanged()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }
}
