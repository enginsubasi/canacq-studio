using CanAcq.Core.Storage;

namespace CanAcq.Core.Analysis;

/// <summary>Statistics of one message in one direction.</summary>
public sealed record MessageStatistics(
    CanFrame Last, long Count, double Rate, double LastCycleMs, double MinCycleMs, double AverageCycleMs, double MaxCycleMs)
{
    public uint Key => Last.Key;
}

public sealed record BusSnapshot(
    long Total, double FramesPerSecond, double BusLoad, double PeakLoad, IReadOnlyList<MessageStatistics> Messages);

/// <summary>Counts, rates, cycle times, and the bus load estimated from the frames seen.</summary>
public sealed class BusStatistics(
    PagedStore<CanFrame> frames, int bitsPerSecond, bool sentFramesUseBus = true) : FrameFollower(frames)
{
    private const long SecondNs = 1_000_000_000;

    private sealed class Entry
    {
        public CanFrame Last;
        public long Count;
        public long FirstNs;
        public long LastCycleNs;
        public long MinNs = long.MaxValue;
        public long MaxNs;
        public SecondCounter Seconds;
    }

    /// <summary>Counts events in the current and the previous full second.</summary>
    private struct SecondCounter
    {
        private long _second;
        private long _current;
        private long _previous;

        public void Add(long timeNs, long amount)
        {
            Advance(timeNs / SecondNs);
            _current += amount;
        }

        public long Previous(long nowNs)
        {
            var copy = this;
            copy.Advance(Math.Max(_second, nowNs / SecondNs));
            return copy._previous;
        }

        private void Advance(long second)
        {
            if (second == _second) return;
            _previous = second == _second + 1 ? _current : 0;
            _current = 0;
            _second = second;
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<(uint Key, bool Transmitted), Entry> _entries = [];
    private SecondCounter _allFrames;
    private SecondCounter _allBits;
    private long _total;
    private double _peakLoad;
    private readonly List<double> _loadHistory = [];

    public BusSnapshot Snapshot(long nowNs)
    {
        lock (_gate)
        {
            var load = Load(nowNs);
            var messages = _entries.Values.Select(e => new MessageStatistics(
                e.Last, e.Count, e.Seconds.Previous(nowNs),
                e.LastCycleNs / 1e6,
                e.Count > 1 ? e.MinNs / 1e6 : 0,
                e.Count > 1 ? (e.Last.TimeNs - e.FirstNs) / 1e6 / (e.Count - 1) : 0,
                e.MaxNs / 1e6)).ToArray();
            Array.Sort(messages, (a, b) => a.Key != b.Key
                ? a.Key.CompareTo(b.Key)
                : a.Last.IsTransmitted.CompareTo(b.Last.IsTransmitted));
            return new BusSnapshot(_total, _allFrames.Previous(nowNs), load, Math.Max(_peakLoad, load), messages);
        }
    }

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        lock (_gate)
        {
            foreach (ref readonly var frame in frames)
            {
                if (frame.IsError) continue;
                var second = frame.TimeNs / SecondNs;
                if (second != _lastSecond)
                {
                    var load = Load(frame.TimeNs);
                    _peakLoad = Math.Max(_peakLoad, load);
                    AddHistory(second, load);
                    _lastSecond = second;
                }
                _total++;
                // In loopback modes the echo already represents the sent frame.
                if (sentFramesUseBus || !frame.IsTransmitted)
                {
                    _allFrames.Add(frame.TimeNs, 1);
                    _allBits.Add(frame.TimeNs, FrameBits.Count(frame));
                }

                var key = (frame.Key, frame.IsTransmitted);
                if (!_entries.TryGetValue(key, out var entry))
                {
                    if (_entries.Count >= MaxMessages) continue;
                    _entries[key] = entry = new Entry { FirstNs = frame.TimeNs };
                }
                else
                {
                    var cycle = frame.TimeNs - entry.Last.TimeNs;
                    entry.LastCycleNs = cycle;
                    entry.MinNs = Math.Min(entry.MinNs, cycle);
                    entry.MaxNs = Math.Max(entry.MaxNs, cycle);
                }
                entry.Count++;
                entry.Last = frame;
                entry.Seconds.Add(frame.TimeNs, 1);
            }
        }
    }

    /// <summary>Limits memory when a bus carries random extended IDs.</summary>
    public const int MaxMessages = 20_000;

    private long _lastSecond;

    /// <summary>Bus load of every full second since the start.</summary>
    public double[] LoadHistory
    {
        get { lock (_gate) return [.. _loadHistory]; }
    }

    private void AddHistory(long second, double load)
    {
        // Long pauses would only add zeros, so their number is limited.
        const int maximum = 1_000_000;
        while (_loadHistory.Count < second - 1 && _loadHistory.Count < maximum) _loadHistory.Add(0);
        if (_loadHistory.Count < maximum) _loadHistory.Add(load);
    }

    private double Load(long nowNs) => (double)_allBits.Previous(nowNs) / bitsPerSecond;
}
