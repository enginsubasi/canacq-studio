using System.Globalization;
using CanAcq.App.Services;
using CanAcq.Core;
using CanAcq.Core.Analysis;
using CanAcq.Core.Recording;
using CanAcq.Core.Transmit;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CanAcq.App.ViewModels;

/// <summary>Formulas, triggers, replay, and comparison.</summary>
public sealed partial class WorkspaceViewModel
{
    private Dataset? _replayData;
    private FrameReplayer? _replayer;

    [ObservableProperty] private IReadOnlyList<TriggerDefinition> _triggers = [];
    [ObservableProperty] private IReadOnlyList<TriggerEvent> _triggerEvents = [];
    [ObservableProperty] private bool _isReplaying;
    [ObservableProperty] private string _replayText = "";

    /// <summary>A second recording shown next to the current data.</summary>
    [ObservableProperty] private Dataset? _comparison;

    [RelayCommand]
    public async Task AddFormulaAsync()
    {
        if (RequireDatabase() && await _dialogs.EditFormulaAsync(Databases) is { } formula) AddSignal(formula);
    }

    // Triggers

    [RelayCommand]
    public async Task EditTriggersAsync()
    {
        if (await _dialogs.EditTriggersAsync(Triggers, Databases) is { } edited) Triggers = edited;
    }

    [RelayCommand]
    public async Task RecordOnTriggerAsync()
    {
        if (IsRecording)
        {
            ShowInfo("A recording is already running.");
            return;
        }
        if (Data == null || !IsRunning)
        {
            ShowInfo("Start a measurement first.");
            return;
        }
        if (Triggers.Count == 0) await EditTriggersAsync();
        if (Triggers.Count == 0) return;
        try
        {
            var evaluators = Triggers.Select(t => new TriggerEvaluator(t, Databases)).ToList();
            await StartRecordingAsync("Record on trigger to", (data, writer) => new TriggeredRecorder(data.Frames, writer, evaluators));
        }
        catch (ExpressionException e) { ShowError($"A trigger cannot be used: {e.Message}"); }
    }

    // Replay

    [RelayCommand]
    public async Task ReplayAsync()
    {
        if (IsReplaying)
        {
            StopReplay();
            return;
        }
        if (!TransmitEnabled)
        {
            ShowInfo("Replay sends a recording to the adapter. " + (CanTransmit ? "Turn on Transmit first." : TransmitHint));
            return;
        }
        var files = await _dialogs.OpenFilesAsync("Replay recording", false, FileKind.AnyRecording);
        if (files.Count == 0) return;
        Dataset? data = null;
        await RunBusyAsync($"Reading {Path.GetFileName(files[0])}", async progress =>
        {
            data = Dataset.Create(_sessionFolder, Path.GetFileName(files[0]), 500_000, null);
            await Task.Run(() => RecordingFormat.ForFile(files[0]).Read(files[0], data.Frames, progress, default));
            if (!TransmitEnabled || _measurement == null) return;
            if (!FrameFilter.TryParse(FilterText, Databases, out var filter, out _)) filter = FrameFilter.All;
            _replayData = data;
            _replayer = new FrameReplayer(_measurement, data.Frames, filter);
            _replayer.Start();
            IsReplaying = true;
            ShowInfo(filter.IsEmpty ? "Replaying all frames." : "Replaying the frames that match the trace filter.");
            data = null;
        });
        data?.Dispose();
    }

    private void StopReplay()
    {
        if (_replayer is not { } replayer) return;
        _replayer = null;
        replayer.Dispose();
        IsReplaying = false;
        ReplayText = "";
        if (replayer.Failure is { } failure) ShowError($"The replay stopped: {failure.Message}");
        else ShowInfo($"Replay ended after {replayer.Sent.ToString("N0", CultureInfo.InvariantCulture)} frames.");
        _replayData?.Dispose();
        _replayData = null;
    }

    private void RefreshReplay()
    {
        if (_replayer is not { } replayer) return;
        if (replayer.IsFinished)
        {
            StopReplay();
            return;
        }
        ReplayText = string.Create(CultureInfo.InvariantCulture, $"{replayer.Progress:P0}")
            + (replayer.DelayMs > 50 ? string.Create(CultureInfo.InvariantCulture, $", {replayer.DelayMs / 1000:F1} s behind") : "");
    }

    // Comparison

    [RelayCommand]
    public async Task OpenComparisonAsync()
    {
        var files = await _dialogs.OpenFilesAsync("Compare with", false, FileKind.AnyRecording);
        if (files.Count == 0) return;
        Dataset? data = null;
        await RunBusyAsync($"Opening {Path.GetFileName(files[0])}", async progress =>
        {
            data = Dataset.Create(_sessionFolder, Path.GetFileName(files[0]), Data?.BitsPerSecond ?? 500_000, null);
            var opened = data;
            await Task.Run(() =>
            {
                RecordingFormat.ForFile(files[0]).Read(files[0], opened.Frames, progress, default);
                opened.Statistics.WaitUntilCaughtUp(TimeSpan.FromMinutes(5));
            });
            CloseComparison();
            Comparison = data;
            data = null;
        });
        data?.Dispose();
    }

    [RelayCommand]
    public void CloseComparison()
    {
        Comparison?.Dispose();
        Comparison = null;
    }

    /// <summary>Rows for the comparison: messages first, then the chosen signals.</summary>
    public IReadOnlyList<(string[] Cells, bool Marked)> CompareRows()
    {
        if (Comparison is not { } other || Data is not { } data) return [];
        var rows = new List<(string[], bool)>();
        foreach (var signal in Signals.Where(s => s.IsAvailable && s.Series is { Total: > 0 }))
        {
            var sampler = signal.Expression is { } formula ? other.Watch(formula) : (SeriesSampler)other.Watch(signal.Message!, signal.Signal!);
            var (a, b) = (signal.Series!, sampler.Series);
            if (b.Total == 0) continue;
            foreach (var (name, x, y) in new[] { ("min", a.Minimum, b.Minimum), ("max", a.Maximum, b.Maximum), ("mean", a.Mean, b.Mean) })
                rows.Add(([$"{signal.SignalName} {name}", signal.FormatNumber(x), signal.FormatNumber(y), Signed(x - y, signal.FormatNumber)], false));
        }
        var left = data.Statistics.Snapshot(0).Messages.ToDictionary(m => (m.Key, m.Last.IsTransmitted));
        var right = other.Statistics.Snapshot(0).Messages.ToDictionary(m => (m.Key, m.Last.IsTransmitted));
        foreach (var key in left.Keys.Union(right.Keys).Order())
        {
            var (a, b) = (left.GetValueOrDefault(key), right.GetValueOrDefault(key));
            var name = Databases.Find(key.Key)?.Name ?? Controls.TraceView.FormatId((a ?? b)!.Last);
            var differs = a == null || b == null || Math.Abs(a.AverageCycleMs - b.AverageCycleMs) > 0.1 * Math.Max(a.AverageCycleMs, b.AverageCycleMs);
            rows.Add(([name + " cycle ms", Cycle(a), Cycle(b), a != null && b != null ? Signed(a.AverageCycleMs - b.AverageCycleMs, v => v.ToString("F2", CultureInfo.InvariantCulture)) : "only one"], differs));
        }
        return rows;

        static string Cycle(MessageStatistics? m) => m == null ? "absent" : m.AverageCycleMs.ToString("F2", CultureInfo.InvariantCulture);
        static string Signed(double value, Func<double, string> format) => (value > 0 ? "+" : "") + format(value);
    }

    /// <summary>Saves the statistics table for reports.</summary>
    [RelayCommand]
    public async Task ExportStatisticsAsync()
    {
        if (Data is not { Frames.Count: > 0 } data)
        {
            ShowInfo("There is nothing to export yet.");
            return;
        }
        if (await _dialogs.SaveFileAsync("Export statistics", SuggestName("-statistics.csv"), FileKind.Csv) is not { } path) return;
        try
        {
            var lines = data.Statistics.Snapshot(LastTime()).Messages.Select(m => string.Create(CultureInfo.InvariantCulture,
                $"{Controls.TraceView.FormatId(m.Last)},{Databases.Find(m.Last)?.Name},{(m.Last.IsTransmitted ? "tx" : "rx")},{m.Count},{m.AverageCycleMs:F3},{m.MinCycleMs:F3},{m.MaxCycleMs:F3}"));
            await File.WriteAllLinesAsync(path, lines.Prepend("id,message,direction,count,cycle_average_ms,cycle_min_ms,cycle_max_ms"));
            ShowInfo($"Exported to {Path.GetFileName(path)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError($"The export failed: {e.Message}"); }
    }
}
