using CanAcq.Core;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Storage;

namespace CanAcq.App.ViewModels;

public enum TraceMode
{
    Chronological,
    FixedPosition,
}

/// <summary>One visible line: a frame, or one of the signals of the frame above it.</summary>
public readonly record struct TraceRow(
    CanFrame Frame, long Position, double DeltaMs, MessageDefinition? Message, SignalValue? Signal, bool Expandable, bool Expanded)
{
    public bool IsSignal => Signal != null;
}

/// <summary>Maps visible rows to frames without keeping rows in memory. Knows nothing about drawing.</summary>
public sealed class TraceModel
{
    private readonly SortedList<long, int> _expandedRows = [];
    private readonly HashSet<(uint Key, bool Transmitted)> _expandedMessages = [];
    private readonly List<TraceRow> _fixedRows = [];
    private Dataset? _data;
    private DatabaseSet _databases = DatabaseSet.Empty;
    private TraceMode _mode;
    private bool _paused;
    private long _frameRows;

    public Dataset? Data
    {
        get => _data;
        set
        {
            _data = value;
            _paused = false;
            Collapse();
            _expandedMessages.Clear();
            _data?.SetFilter(Filter);
            Refresh();
        }
    }

    public DatabaseSet Databases
    {
        get => _databases;
        set { _databases = value; Collapse(); Refresh(); }
    }

    public FrameFilter Filter { get; private set; } = FrameFilter.All;

    public TraceMode Mode
    {
        get => _mode;
        set { _mode = value; Refresh(force: true); }
    }

    /// <summary>Freezes the view. Capturing continues.</summary>
    public bool Paused
    {
        get => _paused;
        set { _paused = value; Refresh(); }
    }

    public long RowCount { get; private set; }

    public void SetFilter(FrameFilter filter)
    {
        Filter = filter;
        _data?.SetFilter(filter);
        Collapse();
        Refresh(force: true);
    }

    public void Refresh(bool force = false)
    {
        if (_data == null)
        {
            _frameRows = RowCount = 0;
            _fixedRows.Clear();
            return;
        }
        if (_paused && !force) return;
        if (_mode == TraceMode.FixedPosition)
        {
            BuildFixedRows(_data.Statistics.Snapshot(0).Messages);
            RowCount = _fixedRows.Count;
        }
        else
        {
            _frameRows = _data.FilterIndex?.Positions.Count ?? _data.Frames.Count;
            RowCount = _frameRows + _expandedRows.Values.Sum(v => (long)v);
        }
    }

    public void GetRows(long first, int count, List<TraceRow> output)
    {
        output.Clear();
        if (_data == null || count <= 0) return;
        first = Math.Max(0, first);
        if (_mode == TraceMode.FixedPosition)
        {
            for (var i = first; i < Math.Min(first + count, _fixedRows.Count); i++) output.Add(_fixedRows[(int)i]);
            return;
        }

        var (frameRow, signalLine) = Locate(first);
        while (output.Count < count && frameRow < _frameRows)
        {
            if (!TryGetFrame(frameRow, out var frame, out var position)) break;
            var message = _databases.Find(frame);
            var expanded = _expandedRows.TryGetValue(frameRow, out _);
            if (signalLine < 0)
            {
                var delta = frameRow > 0 && TryGetFrame(frameRow - 1, out var previous, out _) ? (frame.TimeNs - previous.TimeNs) / 1e6 : 0;
                output.Add(new TraceRow(frame, position, delta, message, null, message is { Signals.Count: > 0 }, expanded));
                signalLine = 0;
            }
            if (expanded && message != null)
                foreach (var value in message.Decode(frame).Skip(signalLine))
                {
                    if (output.Count >= count) break;
                    output.Add(new TraceRow(frame, position, 0, message, value, false, false));
                }
            frameRow++;
            signalLine = -1;
        }
    }

    public TraceRow? GetRow(long row)
    {
        var rows = new List<TraceRow>(1);
        GetRows(row, 1, rows);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>Shows or hides the signals below a frame.</summary>
    public void Toggle(long row)
    {
        if (GetRow(row) is not { IsSignal: false, Expandable: true, Message: { } message } target) return;
        if (_mode == TraceMode.FixedPosition)
        {
            var key = (target.Frame.Key, target.Frame.IsTransmitted);
            if (!_expandedMessages.Remove(key)) _expandedMessages.Add(key);
        }
        else
        {
            var frameRow = Locate(row).FrameRow;
            if (!_expandedRows.Remove(frameRow)) _expandedRows[frameRow] = message.Decode(target.Frame).Count();
        }
        Refresh(force: true);
    }

    /// <summary>Finds the next matching frame after a visible row and returns its row, or null.</summary>
    public long? FindNext(FrameFilter filter, long afterRow, CancellationToken cancel = default)
    {
        if (_mode == TraceMode.FixedPosition)
        {
            for (var i = afterRow + 1; i < _fixedRows.Count; i++)
                if (!_fixedRows[(int)i].IsSignal && filter.Matches(_fixedRows[(int)i].Frame)) return i;
            return null;
        }
        for (var row = afterRow < 0 ? 0 : Locate(afterRow).FrameRow + 1; row < _frameRows; row++)
        {
            if ((row & 0xFFFF) == 0) cancel.ThrowIfCancellationRequested();
            if (TryGetFrame(row, out var frame, out _) && filter.Matches(frame)) return ToVisible(row);
        }
        return null;
    }

    private void Collapse() => _expandedRows.Clear();

    private bool TryGetFrame(long frameRow, out CanFrame frame, out long position)
    {
        position = frameRow;
        frame = default;
        if (_data!.FilterIndex is { } index)
        {
            if (frameRow >= index.Positions.Count) return false;
            position = index.Positions[frameRow];
        }
        return _data.Frames.Read(position, new Span<CanFrame>(ref frame)) == 1;
    }

    /// <summary>Returns the frame row at a visible row and which of its signal lines that is, or -1 for the frame itself.</summary>
    private (long FrameRow, int SignalLine) Locate(long visible)
    {
        long hidden = 0;
        foreach (var (row, lines) in _expandedRows)
        {
            var start = row + hidden;
            if (visible <= start) break;
            if (visible <= start + lines) return (row, (int)(visible - start - 1));
            hidden += lines;
        }
        return (visible - hidden, -1);
    }

    private long ToVisible(long frameRow)
    {
        foreach (var (row, lines) in _expandedRows)
        {
            if (row >= frameRow) break;
            frameRow += lines;
        }
        return frameRow;
    }

    private void BuildFixedRows(IReadOnlyList<MessageStatistics> messages)
    {
        _fixedRows.Clear();
        foreach (var statistics in messages)
        {
            var frame = statistics.Last;
            if (!Filter.Matches(frame)) continue;
            var message = _databases.Find(frame);
            var expanded = _expandedMessages.Contains((frame.Key, frame.IsTransmitted));
            _fixedRows.Add(new TraceRow(frame, statistics.Count, statistics.LastCycleMs, message, null, message is { Signals.Count: > 0 }, expanded));
            if (!expanded || message == null) continue;
            foreach (var value in message.Decode(frame))
                _fixedRows.Add(new TraceRow(frame, statistics.Count, 0, message, value, false, false));
        }
    }
}
