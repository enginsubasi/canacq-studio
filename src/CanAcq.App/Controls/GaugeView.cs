using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace CanAcq.App.Controls;

/// <summary>A round gauge with the value in its center.</summary>
public sealed class GaugeView : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<GaugeView, double>(nameof(Value));
    public static readonly StyledProperty<double> LowProperty = AvaloniaProperty.Register<GaugeView, double>(nameof(Low));
    public static readonly StyledProperty<double> HighProperty = AvaloniaProperty.Register<GaugeView, double>(nameof(High), 100);
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<GaugeView, string>(nameof(Text), "");
    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<GaugeView, string>(nameof(Unit), "");
    private Ink? _ink;

    static GaugeView() => AffectsRender<GaugeView>(ValueProperty, LowProperty, HighProperty, TextProperty, UnitProperty);

    public GaugeView() => ActualThemeVariantChanged += (_, _) => { _ink = null; InvalidateVisual(); };

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Low { get => GetValue(LowProperty); set => SetValue(LowProperty, value); }
    public double High { get => GetValue(HighProperty); set => SetValue(HighProperty, value); }
    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(150, 124);

    public override void Render(DrawingContext context)
    {
        var ink = _ink ??= new Ink(this);
        var share = High > Low ? Math.Clamp((Value - Low) / (High - Low), 0, 1) : 0;
        DrawArc(context, 1, ink["Line"]);
        if (share > 0) DrawArc(context, share, ink["Series1"]);
        var value = ink.Text(Text, size: 26, weight: FontWeight.SemiBold);
        context.DrawText(value, new Point(Bounds.Width / 2 - value.Width / 2, 48));
        var unit = ink.Text(Unit, "Muted", 12.5);
        context.DrawText(unit, new Point(Bounds.Width / 2 - unit.Width / 2, 82));
    }

    private void DrawArc(DrawingContext context, double share, IBrush brush)
    {
        const double radius = 58, start = 210, sweep = 240;
        var center = new Point(Bounds.Width / 2, 68);
        Point At(double part)
        {
            var angle = (start - sweep * part) * Math.PI / 180;
            return new Point(center.X + radius * Math.Cos(angle), center.Y - radius * Math.Sin(angle));
        }
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(At(0), false);
            path.ArcTo(At(share), new Size(radius, radius), 0, sweep * share > 180, SweepDirection.Clockwise);
            path.EndFigure(false);
        }
        context.DrawGeometry(null, new ImmutablePen((IImmutableBrush)brush, 9, null, PenLineCap.Round), geometry);
    }
}
