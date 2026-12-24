using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CanAcq.App.Controls;
using CanAcq.App.ViewModels;
using CanAcq.Core.Analysis;
using CanAcq.Core.Recording;

namespace CanAcq.App.Views;

/// <summary>Offline and live analysis of the current data.</summary>
public partial class AnalyzeView : UserControl
{
    private sealed record HistogramChoice(string Label, uint? MessageKey, WatchedSignalViewModel? Signal)
    {
        public override string ToString() => Label;
    }

    private WorkspaceViewModel? _workspace;
    private CancellationTokenSource? _histogramWork;
    private int _refreshes;

    public AnalyzeView()
    {
        InitializeComponent();
        CursorTable.Setup("Click in the graphics to set cursor 1, Shift+click for cursor 2.",
            new RowColumn("Signal", 130), new RowColumn("Cursor 1", 90, true), new RowColumn("Cursor 2", 90, true), new RowColumn("Difference", 100, true));
        TriggerTable.Setup("Events appear while recording on trigger.", new RowColumn("Time (s)", 110, true), new RowColumn("Trigger", 280));
        CompareTable.Setup("Choose a second recording to compare it with the current data.",
            new RowColumn("Value", 200), new RowColumn("Current", 82, true), new RowColumn("Other", 82, true), new RowColumn("Change", 80, true));
        Plot.Changed += RefreshRange;
        Overview.Changed += RefreshRange;
    }

    public void Attach(WorkspaceViewModel workspace)
    {
        _workspace = workspace;
        Plot.Model = workspace.Plot;
        workspace.Refreshed += OnRefreshed;
        workspace.ContentChanged += () => _refreshes = 0;
        workspace.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(WorkspaceViewModel.Comparison)) RefreshSlow(); };
    }

    /// <summary>Updates everything, for example after the tab was opened.</summary>
    public void RefreshAll()
    {
        if (_workspace == null) return;
        RefreshRange();
        RefreshSlow();
    }

    private void OnRefreshed()
    {
        // Hidden charts cost nothing.
        if (!IsEffectivelyVisible) return;
        RefreshRange();
        if (_refreshes++ % 15 == 0) RefreshSlow();
    }

    private void RefreshRange()
    {
        if (_workspace is not { } workspace) return;
        var plotted = workspace.Signals.Where(s => s.Plotted).ToList();
        Plot.Show(plotted);
        Overview.Show(workspace.Plot, workspace.Data?.Statistics.LoadHistory ?? [], [.. workspace.TriggerEvents.Select(e => e.TimeNs)]);
        ShowCursors(workspace);
        ShowScatter(workspace);
    }

    private void RefreshSlow()
    {
        if (_workspace is not { } workspace) return;
        TriggerTable.Show([.. workspace.TriggerEvents.Select(e => (new[] { (e.TimeNs / 1e9).ToString("F6", CultureInfo.InvariantCulture), e.Name }, false))]);
        CompareTable.Show(workspace.CompareRows());
        UpdateHistogramChoices(workspace);
        ShowHistogram();
    }

    private void ShowCursors(WorkspaceViewModel workspace)
    {
        var (t1, t2) = (workspace.Plot.Cursor1, workspace.Plot.Cursor2);
        if (t1 == null)
        {
            CursorTable.Show([]);
            return;
        }
        static string Time(long? ns) => ns is { } t ? (t / 1e9).ToString("F6", CultureInfo.InvariantCulture) : "";
        var rows = new List<(string[], bool)> { ([ "Time (s)", Time(t1), Time(t2), Time(t2 - t1)], false) };
        foreach (var signal in workspace.Signals.Where(s => s.Plotted && s.IsAvailable))
        {
            var a = signal.Series?.At(t1.Value);
            var b = t2 is { } second ? signal.Series?.At(second) : null;
            var difference = a is { } x && b is { } y ? signal.FormatNumber(y.Value - x.Value) : "";
            rows.Add(([signal.SignalName, a is { } va ? signal.Format(va.Value) : "", b is { } vb ? signal.Format(vb.Value) : "", difference], false));
        }
        CursorTable.Show(rows);
    }

    private void ShowScatter(WorkspaceViewModel workspace)
    {
        var usable = workspace.Signals.Where(s => s.IsAvailable).ToList();
        if (ScatterX.SelectedItem == null && usable.Count > 0) ScatterX.SelectedItem = usable[0];
        if (ScatterY.SelectedItem == null && usable.Count > 1) ScatterY.SelectedItem = usable[1];
        if (ScatterX.SelectedItem is not WatchedSignalViewModel { Series: { } x } signalX
            || ScatterY.SelectedItem is not WatchedSignalViewModel { Series: { } y } signalY)
        {
            Scatter.Show([], "", "");
            return;
        }
        static string Title(WatchedSignalViewModel s) => s.Unit.Length > 0 ? $"{s.SignalName} ({s.Unit})" : s.SignalName;
        Scatter.Show(ScatterPairs.Create(x, y, workspace.Plot.FromNs, workspace.Plot.ToNs), Title(signalX), Title(signalY));
    }

    private void UpdateHistogramChoices(WorkspaceViewModel workspace)
    {
        var choices = (workspace.Statistics?.Messages ?? []).Where(m => !m.Last.IsTransmitted && m.Count > 2)
            .Select(m => new HistogramChoice($"Cycle time {TraceView.FormatId(m.Last)} {workspace.Databases.Find(m.Last)?.Name}".TrimEnd(), m.Key, null))
            .Concat(workspace.Signals.Where(s => s.IsAvailable).Select(s => new HistogramChoice($"Values of {s.SignalName}", null, s))).ToList();
        if (HistogramSource.ItemsSource is IReadOnlyList<HistogramChoice> old && old.SequenceEqual(choices)) return;
        var selected = HistogramSource.SelectedItem as HistogramChoice;
        HistogramSource.ItemsSource = choices;
        HistogramSource.SelectedItem = choices.FirstOrDefault(c => c == selected) ?? choices.FirstOrDefault();
    }

    private async void ShowHistogram()
    {
        if (_workspace?.Data is not { } data || HistogramSource.SelectedItem is not HistogramChoice choice)
        {
            Histogram.Show(Core.Analysis.Histogram.Empty, "");
            return;
        }
        _histogramWork?.Cancel();
        var work = _histogramWork = new CancellationTokenSource();
        try
        {
            if (choice.MessageKey is { } key)
            {
                var result = await Task.Run(() => Core.Analysis.Histogram.OfCycleTimes(data.Frames, key, cancel: work.Token));
                if (work == _histogramWork) Histogram.Show(result, "Cycle time (ms)");
            }
            else if (choice.Signal?.Series is { } series)
            {
                var samples = new List<Sample>();
                series.CopyRange(0, long.MaxValue / 2, int.MaxValue / 8, samples);
                var unit = choice.Signal.Unit;
                Histogram.Show(Core.Analysis.Histogram.Create(() => samples.Select(s => s.Value)), choice.Signal.SignalName + (unit.Length > 0 ? $" ({unit})" : ""));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { /* Newer data or another choice took over. */ }
    }

    private void OnScatterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_workspace != null) ShowScatter(_workspace);
    }

    private void OnHistogramChanged(object? sender, SelectionChangedEventArgs e) => ShowHistogram();
    private void OnLive(object? sender, RoutedEventArgs e) => Change(p => p.Follow());
    private void OnFit(object? sender, RoutedEventArgs e) => Change(p => p.Fit());
    private void OnClearCursors(object? sender, RoutedEventArgs e) => Change(p => (p.Cursor1, p.Cursor2) = (null, null));

    private void Change(Action<PlotModel> change)
    {
        if (_workspace == null) return;
        change(_workspace.Plot);
        RefreshRange();
    }
}
