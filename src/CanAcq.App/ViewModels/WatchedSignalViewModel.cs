using System.Globalization;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CanAcq.App.ViewModels;

/// <summary>A signal chosen for the data and graphics panes. It stays listed when its database is missing.</summary>
public sealed partial class WatchedSignalViewModel(string messageName, string signalName, int colorIndex) : ObservableObject
{
    public string MessageName { get; } = messageName;
    public string SignalName { get; } = signalName;
    public int ColorIndex { get; } = colorIndex;
    public string ColorKey => "StudioSeries" + (ColorIndex % 8 + 1);

    public MessageDefinition? Message { get; private set; }
    public SignalDefinition? Signal { get; private set; }
    public SignalSampler? Sampler { get; private set; }
    public SignalSeries? Series => Sampler?.Series;
    public string Unit => Signal?.Unit ?? "";
    public string ToolTip => Signal == null
        ? $"{MessageName} is not in the loaded databases."
        : string.Join("\n", new[] { $"{MessageName}.{SignalName}", Signal.Comment }.Where(s => s.Length > 0));

    [ObservableProperty] private bool _plotted = true;
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private string _minimumText = "";
    [ObservableProperty] private string _maximumText = "";

    /// <summary>Connects to the current database and data.</summary>
    public void Bind(DatabaseSet databases, Dataset? data)
    {
        var found = databases.FindSignal(MessageName, SignalName);
        Message = found?.Message;
        Signal = found?.Signal;
        Sampler = data != null && found is var (message, signal) ? data.Watch(message, signal) : null;
        OnPropertyChanged(nameof(Unit));
        OnPropertyChanged(nameof(ToolTip));
        Refresh();
    }

    public void Refresh()
    {
        if (Signal == null)
        {
            ValueText = "not found";
            MinimumText = MaximumText = "";
            return;
        }
        if (Series?.Last is not { } last)
        {
            ValueText = MinimumText = MaximumText = "";
            return;
        }
        ValueText = Format(last.Value);
        MinimumText = Signal.Format(Series.Minimum);
        MaximumText = Signal.Format(Series.Maximum);
    }

    public string Format(double physical)
    {
        if (Signal == null) return physical.ToString(CultureInfo.InvariantCulture);
        return Signal.NameOf(Signal.ToRaw(physical)) ?? Signal.Format(physical);
    }
}
