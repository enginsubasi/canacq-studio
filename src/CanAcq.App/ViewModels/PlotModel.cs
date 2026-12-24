namespace CanAcq.App.ViewModels;

/// <summary>The visible time range and the cursors of the graphics pane, in nanoseconds.</summary>
public sealed class PlotModel
{
    private const long MinimumSpan = 100_000;
    private const long DefaultSpan = 10_000_000_000;

    /// <summary>All data ends here.</summary>
    public long EndNs { get; private set; }

    public long FromNs { get; private set; }
    public long SpanNs { get; private set; } = DefaultSpan;
    public long ToNs => FromNs + SpanNs;

    /// <summary>True while the range moves with new data.</summary>
    public bool Following { get; private set; } = true;

    public long? Cursor1 { get; set; }
    public long? Cursor2 { get; set; }

    public void Reset()
    {
        (EndNs, FromNs, SpanNs, Following, Cursor1, Cursor2) = (0, 0, DefaultSpan, true, null, null);
    }

    public void Advance(long endNs)
    {
        EndNs = Math.Max(0, endNs);
        if (Following) FromNs = Math.Max(0, EndNs - SpanNs);
    }

    public void Follow()
    {
        Following = true;
        Advance(EndNs);
    }

    public void Fit()
    {
        Following = false;
        FromNs = 0;
        SpanNs = Math.Max(MinimumSpan, EndNs);
    }

    public void SetRange(long fromNs, long toNs)
    {
        Following = false;
        SpanNs = Math.Max(MinimumSpan, Math.Abs(toNs - fromNs));
        FromNs = Clamp(Math.Min(fromNs, toNs));
    }

    /// <summary>Changes the span and keeps the given time where it is. While following, the newest data stays visible.</summary>
    public void Zoom(double factor, long aroundNs)
    {
        var limit = Math.Max(DefaultSpan, EndNs * 2);
        var span = (long)Math.Clamp(SpanNs * factor, MinimumSpan, limit);
        if (!Following) FromNs = Clamp(aroundNs - (long)((aroundNs - FromNs) * ((double)span / SpanNs)));
        SpanNs = span;
        if (Following) Advance(EndNs);
    }

    public void Pan(long deltaNs)
    {
        Following = false;
        FromNs = Clamp(FromNs + deltaNs);
    }

    private long Clamp(long from) => Math.Clamp(from, 0, Math.Max(0, EndNs - SpanNs / 10));
}
