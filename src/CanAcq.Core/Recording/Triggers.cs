using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Recording;

public enum TriggerKind
{
    /// <summary>A formula over signals becomes true.</summary>
    Condition,

    /// <summary>A frame matches a filter.</summary>
    Frame,

    /// <summary>A message stays away longer than allowed.</summary>
    MissingMessage,
}

public sealed record TriggerDefinition
{
    public TriggerKind Kind { get; init; }

    /// <summary>A formula, a frame filter, or the filter of the message that must not be missing.</summary>
    public string Text { get; init; } = "";

    /// <summary>Longest allowed gap for <see cref="TriggerKind.MissingMessage"/>.</summary>
    public double LimitMs { get; init; } = 100;

    public double BeforeMs { get; init; } = 2000;
    public double AfterMs { get; init; } = 5000;

    public string Describe() => Kind switch
    {
        TriggerKind.Condition => Text, TriggerKind.Frame => $"Frame {Text}", _ => $"{Text} missing for {LimitMs:0.###} ms",
    };
}

public readonly record struct TriggerEvent(long TimeNs, long Position, string Name);

/// <summary>Decides for every frame whether a trigger fires.</summary>
public sealed class TriggerEvaluator
{
    private readonly ExpressionState? _state;
    private readonly FrameFilter _filter = FrameFilter.All;
    private readonly long _limitNs;
    private bool _wasTrue;
    private long _lastSeenNs = -1;
    private bool _reported;

    /// <exception cref="ExpressionException">The definition does not fit the databases.</exception>
    public TriggerEvaluator(TriggerDefinition definition, DatabaseSet databases)
    {
        Definition = definition;
        _limitNs = (long)(definition.LimitMs * 1e6);
        if (definition.Kind == TriggerKind.Condition)
        {
            var expression = Expression.Parse(definition.Text, databases);
            if (expression.Inputs.Count == 0) throw new ExpressionException("The condition must use at least one signal.");
            _state = new ExpressionState(expression);
        }
        else
        {
            if (!FrameFilter.TryParse(definition.Text, databases, out _filter, out var error)) throw new ExpressionException(error);
            if (_filter.IsEmpty) throw new ExpressionException("Enter an ID or a message name.");
            if (definition.Kind == TriggerKind.MissingMessage && _limitNs <= 0) throw new ExpressionException("The limit must be greater than zero.");
        }
    }

    public TriggerDefinition Definition { get; }

    public bool Fires(in CanFrame frame)
    {
        switch (Definition.Kind)
        {
            case TriggerKind.Condition:
                if (!_state!.Update(frame, out var result)) return false;
                var isTrue = result != 0 && !double.IsNaN(result);
                var fires = isTrue && !_wasTrue;
                _wasTrue = isTrue;
                return fires;
            case TriggerKind.Frame:
                return _filter.Matches(frame);
            default:
                if (_filter.Matches(frame))
                {
                    var late = _lastSeenNs >= 0 && !_reported && frame.TimeNs - _lastSeenNs > _limitNs;
                    _lastSeenNs = frame.TimeNs;
                    _reported = false;
                    return late;
                }
                // Other traffic tells that time has passed even if the message never returns.
                if (_lastSeenNs < 0 || _reported || frame.TimeNs - _lastSeenNs <= _limitNs) return false;
                return _reported = true;
        }
    }
}

/// <summary>
/// Records only the time around trigger events. The time before an event is taken from the stored frames,
/// so it needs no extra memory. Overlapping sections are joined and frames keep their times.
/// </summary>
public sealed class TriggeredRecorder : FrameFollower
{
    private const int MaximumEvents = 10_000;
    private readonly PagedStore<CanFrame> _frames;
    private readonly IRecordingWriter _writer;
    private readonly TriggerEvaluator[] _triggers;
    private readonly List<TriggerEvent> _events = [];
    private readonly CanFrame[] _buffer = new CanFrame[4096];
    private long _written;
    private long _recordUntilNs = -1;
    private long _recorded;

    public TriggeredRecorder(PagedStore<CanFrame> frames, IRecordingWriter writer, IEnumerable<TriggerEvaluator> triggers) : base(frames)
    {
        _frames = frames;
        _writer = writer;
        _triggers = [.. triggers];
    }

    public long RecordedFrames => Interlocked.Read(ref _recorded);

    public IReadOnlyList<TriggerEvent> Events
    {
        get { lock (_events) return [.. _events]; }
    }

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        var first = Position;
        for (var i = 0; i < frames.Length; i++)
        {
            ref readonly var frame = ref frames[i];
            var position = first + i;
            foreach (var trigger in _triggers)
            {
                if (!trigger.Fires(frame)) continue;
                var before = FindTime(frame.TimeNs - (long)(trigger.Definition.BeforeMs * 1e6), position);
                CopyRange(before, position);
                _recordUntilNs = Math.Max(_recordUntilNs, frame.TimeNs + (long)(trigger.Definition.AfterMs * 1e6));
                lock (_events)
                    if (_events.Count < MaximumEvents) _events.Add(new TriggerEvent(frame.TimeNs, position, trigger.Definition.Describe()));
            }
            if (frame.TimeNs <= _recordUntilNs) CopyRange(position, position + 1);
        }
    }

    protected override void OnStopped() => _writer.Dispose();

    /// <summary>Writes a range of stored frames, leaving out what is already written.</summary>
    private void CopyRange(long from, long to)
    {
        from = Math.Max(from, _written);
        while (from < to)
        {
            var count = _frames.Read(from, _buffer.AsSpan(0, (int)Math.Min(_buffer.Length, to - from)));
            if (count == 0) return;
            _writer.Write(_buffer.AsSpan(0, count));
            Interlocked.Add(ref _recorded, count);
            from += count;
            _written = from;
        }
    }

    /// <summary>The position of the first frame at or after a time, not beyond a limit.</summary>
    private long FindTime(long timeNs, long limit)
    {
        long low = Math.Min(_written, limit), high = limit;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_frames[middle].TimeNs < timeNs) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}
