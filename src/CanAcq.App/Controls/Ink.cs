using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace CanAcq.App.Controls;

/// <summary>Colors, fonts, and text helpers for the custom-drawn controls, taken from the current theme.</summary>
public sealed class Ink
{
    public const double FontSize = 12.5;
    private static readonly Typeface MonoTypeface = new(new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"));
    private static readonly Typeface SansTypeface = new(FontFamily.Default);

    private readonly StyledElement _owner;
    private readonly Dictionary<string, IBrush> _brushes = [];
    private readonly GlyphTypeface? _glyphs;
    private readonly double _advance;
    private readonly double _baseline;

    public Ink(StyledElement owner)
    {
        _owner = owner;
        if (!FontManager.Current.TryGetGlyphTypeface(MonoTypeface, out var glyphs)) return;
        _glyphs = glyphs;
        var scale = FontSize / glyphs.Metrics.DesignEmHeight;
        _baseline = -glyphs.Metrics.Ascent * scale;
        _advance = glyphs.CharacterToGlyphMap.TryGetGlyph('0', out var zero) && glyphs.TryGetHorizontalGlyphAdvance(zero, out var width)
            ? width * scale
            : 0;
    }

    public double CharacterWidth => _advance > 0 ? _advance : FontSize * 0.6;

    public IBrush this[string name]
    {
        get
        {
            if (_brushes.TryGetValue(name, out var brush)) return brush;
            brush = _owner.TryFindResource("Studio" + name, _owner.ActualThemeVariant, out var value) && value is IBrush found
                ? found.ToImmutable()
                : Brushes.Magenta;
            return _brushes[name] = brush;
        }
    }

    public IBrush Series(int index) => this["Series" + (index % 8 + 1)];

    public IPen Pen(string name, double thickness = 1) => new ImmutablePen((IImmutableBrush)this[name], thickness);

    public FormattedText Text(string text, string brush = "Text", double size = 12, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(SansTypeface.FontFamily, FontStyle.Normal, weight), size, this[brush]);

    /// <summary>Draws one line of monospaced text, cut to a width. Much cheaper than laying out text.</summary>
    public void Mono(DrawingContext context, string text, double x, double y, double width, string brush = "Text", bool alignRight = false)
    {
        var fit = (int)((width + 0.5) / CharacterWidth);
        if (fit <= 0 || text.Length == 0) return;
        if (text.Length > fit) text = fit > 1 ? string.Concat(text.AsSpan(0, fit - 1), "\u2026") : text[..1];
        if (alignRight) x += width - text.Length * CharacterWidth;

        var glyphs = new ushort[text.Length];
        var complete = _glyphs != null && _advance > 0;
        for (var i = 0; complete && i < text.Length; i++)
            complete = _glyphs!.CharacterToGlyphMap.TryGetGlyph(text[i], out glyphs[i]);
        if (complete)
        {
            using var run = new GlyphRun(_glyphs!, FontSize, text.AsMemory(), glyphs, new Point(x, y + _baseline));
            context.DrawGlyphRun(this[brush], run);
            return;
        }
        context.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoTypeface, FontSize, this[brush]), new Point(x, y));
    }
}
