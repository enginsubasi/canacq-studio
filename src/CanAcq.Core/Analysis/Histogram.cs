using CanAcq.Core.Storage;

namespace CanAcq.Core.Analysis;

/// <summary>How often values fall into equally wide ranges, with basic statistics.</summary>
public sealed record Histogram(
    double Low, double Width, IReadOnlyList<long> Counts, long Total, double Minimum, double Maximum, double Mean, double Deviation)
{
    public static Histogram Empty { get; } = new(0, 1, [], 0, 0, 0, 0, 0);

    /// <summary>Goes through the values twice: once for the range, once to count.</summary>
    public static Histogram Create(Func<IEnumerable<double>> values, int bins = 40)
    {
        long total = 0;
        double low = double.PositiveInfinity, high = double.NegativeInfinity, mean = 0, squares = 0;
        foreach (var value in values())
        {
            total++;
            low = Math.Min(low, value);
            high = Math.Max(high, value);
            var delta = value - mean;
            mean += delta / total;
            squares += delta * (value - mean);
        }
        if (total == 0) return Empty;
        var width = (high - low) / bins;
        if (width <= 0) return new Histogram(low - .5, 1, [total], total, low, high, mean, 0);
        var counts = new long[bins];
        foreach (var value in values()) counts[Math.Min(bins - 1, (int)((value - low) / width))]++;
        return new Histogram(low, width, counts, total, low, high, mean, Math.Sqrt(squares / total));
    }

    /// <summary>Times between frames of one message, in milliseconds.</summary>
    public static Histogram OfCycleTimes(PagedStore<CanFrame> frames, uint key, int bins = 40, CancellationToken cancel = default)
    {
        return Create(Gaps, bins);

        IEnumerable<double> Gaps()
        {
            var buffer = new CanFrame[4096];
            long position = 0, previous = -1;
            while (frames.Read(position, buffer) is var count and > 0)
            {
                cancel.ThrowIfCancellationRequested();
                for (var i = 0; i < count; i++)
                {
                    if (buffer[i].Key != key || buffer[i].IsTransmitted || buffer[i].IsError) continue;
                    if (previous >= 0) yield return (buffer[i].TimeNs - previous) / 1e6;
                    previous = buffer[i].TimeNs;
                }
                position += count;
            }
        }
    }
}

/// <summary>Pairs the samples of two signals for an X/Y plot.</summary>
public static class ScatterPairs
{
    /// <summary>For every sample of Y, takes the latest X. Returns at most <paramref name="limit"/> evenly chosen points.</summary>
    public static IReadOnlyList<(double X, double Y)> Create(SignalSeries x, SignalSeries y, long fromNs, long toNs, int limit = 4000)
    {
        var samples = new List<Sample>();
        y.CopyRange(fromNs, toNs, limit / 4, samples);
        var pairs = new List<(double, double)>(samples.Count);
        foreach (var sample in samples)
            if (sample.TimeNs >= fromNs && sample.TimeNs <= toNs && x.At(sample.TimeNs) is { } match) pairs.Add((match.Value, sample.Value));
        return pairs;
    }
}
