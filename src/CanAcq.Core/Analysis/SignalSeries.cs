using CanAcq.Core.Databases;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Analysis;

public readonly record struct Sample(long TimeNs, double Value);

/// <summary>
/// Samples of one signal in bounded memory. When full, groups of four samples are reduced to their
/// minimum and maximum, so peaks stay visible while the time resolution of old data drops.
/// </summary>
public sealed class SignalSeries(int capacity = 1 << 19)
{
    private readonly object _gate = new();
    private Sample[] _samples = new Sample[Math.Min(1024, capacity)];
    private int _count;
    private Sample _last;

    public long Total { get; private set; }
    public double Minimum { get; private set; } = double.PositiveInfinity;
    public double Maximum { get; private set; } = double.NegativeInfinity;
    public double Mean { get; private set; }

    /// <summary>True once old samples were merged.</summary>
    public bool IsReduced { get; private set; }

    public Sample? Last
    {
        get { lock (_gate) return Total == 0 ? null : _last; }
    }

    public int Count
    {
        get { lock (_gate) return _count; }
    }

    public void Add(long timeNs, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        lock (_gate)
        {
            if (_count == _samples.Length)
            {
                if (_count < capacity) Array.Resize(ref _samples, Math.Min(capacity, _count * 2));
                else Reduce();
            }
            _last = new Sample(timeNs, value);
            _samples[_count++] = _last;
            Total++;
            Mean += (value - Mean) / Total;
            Minimum = Math.Min(Minimum, value);
            Maximum = Math.Max(Maximum, value);
        }
    }

    /// <summary>The most recent sample at or before a time.</summary>
    public Sample? At(long timeNs)
    {
        lock (_gate)
        {
            var index = UpperBound(timeNs) - 1;
            return index < 0 ? null : _samples[index];
        }
    }

    /// <summary>
    /// Copies the samples of a time range, plus one neighbor on each side, reduced to about four per column.
    /// </summary>
    public void CopyRange(long fromNs, long toNs, int columns, List<Sample> output)
    {
        output.Clear();
        lock (_gate)
        {
            if (_count == 0 || toNs <= fromNs || columns <= 0) return;
            var start = Math.Max(0, UpperBound(fromNs) - 1);
            var end = Math.Min(_count, UpperBound(toNs) + 1);
            if (end - start <= columns * 4)
            {
                for (var i = start; i < end; i++) output.Add(_samples[i]);
                return;
            }
            var width = (double)(toNs - fromNs) / columns;
            for (var i = start; i < end;)
            {
                var column = (long)Math.Floor((_samples[i].TimeNs - fromNs) / width);
                int first = i, low = i, high = i;
                for (i++; i < end && (long)Math.Floor((_samples[i].TimeNs - fromNs) / width) == column; i++)
                {
                    if (_samples[i].Value < _samples[low].Value) low = i;
                    if (_samples[i].Value > _samples[high].Value) high = i;
                }
                var last = i - 1;
                var (a, b) = low < high ? (low, high) : (high, low);
                output.Add(_samples[first]);
                if (a != first) output.Add(_samples[a]);
                if (b != a && b != first) output.Add(_samples[b]);
                if (last != b && last != first) output.Add(_samples[last]);
            }
        }
    }

    private void Reduce()
    {
        var target = 0;
        for (var i = 0; i < _count; i += 4)
        {
            int low = i, high = i;
            for (var k = i + 1; k < Math.Min(i + 4, _count); k++)
            {
                if (_samples[k].Value < _samples[low].Value) low = k;
                if (_samples[k].Value >= _samples[high].Value) high = k;
            }
            var (first, second) = (_samples[Math.Min(low, high)], _samples[Math.Max(low, high)]);
            var distinct = low != high;
            _samples[target++] = first;
            if (distinct) _samples[target++] = second;
        }
        _count = target;
        IsReduced = true;
    }

    private int UpperBound(long timeNs)
    {
        int low = 0, high = _count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_samples[middle].TimeNs <= timeNs) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}

/// <summary>Fills a series from frames.</summary>
public abstract class SeriesSampler(PagedStore<CanFrame> frames) : FrameFollower(frames)
{
    public SignalSeries Series { get; } = new();
}

/// <summary>Collects every value of one signal.</summary>
public sealed class SignalSampler(PagedStore<CanFrame> frames, MessageDefinition message, SignalDefinition signal)
    : SeriesSampler(frames)
{
    public MessageDefinition Message { get; } = message;
    public SignalDefinition Signal { get; } = signal;

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        foreach (ref readonly var frame in frames)
            if (frame.Key == Message.Key && Message.TryDecode(frame, Signal, out var value))
                Series.Add(frame.TimeNs, value.Physical);
    }
}

/// <summary>Computes an expression whenever one of its inputs arrives.</summary>
public sealed class ExpressionSampler(PagedStore<CanFrame> frames, Expression expression) : SeriesSampler(frames)
{
    private readonly ExpressionState _state = new(expression);

    public Expression Expression { get; } = expression;

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        foreach (ref readonly var frame in frames)
            if (_state.Update(frame, out var result)) Series.Add(frame.TimeNs, result);
    }
}
