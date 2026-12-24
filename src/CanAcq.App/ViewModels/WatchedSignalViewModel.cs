using System.Globalization;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CanAcq.App.ViewModels;

/// <summary>What the graphics pane needs to draw one lane.</summary>
public interface IPlotLane
{
    string SignalName { get; }
    string Unit { get; }
    int ColorIndex { get; }
    SignalSeries? Series { get; }
    bool IsStepped { get; }
    bool IsAvailable { get; }
    string Problem { get; }
    string Format(double physical);
    string FormatNumber(double value);
}

/// <summary>A signal or formula chosen for the data and graphics panes. It stays listed when its database is missing.</summary>
public sealed partial class WatchedSignalViewModel(WatchedSignal definition, int colorIndex) : ObservableObject, IPlotLane
{
    public WatchedSignal Definition { get; } = definition;
    public string MessageName => Definition.Message;
    public string SignalName => Definition.Signal;
    public bool IsFormula => Definition.Formula.Length > 0;
    public int ColorIndex { get; } = colorIndex;
    public string ColorKey => "StudioSeries" + (ColorIndex % 8 + 1);

    public MessageDefinition? Message { get; private set; }
    public SignalDefinition? Signal { get; private set; }
    public Expression? Expression { get; private set; }
    public SeriesSampler? Sampler { get; private set; }
    public SignalSeries? Series => Sampler?.Series;
    public string Problem { get; private set; } = "";
    public bool IsAvailable => Problem.Length == 0;
    public string Unit => IsFormula ? Definition.Unit : Signal?.Unit ?? "";
    public bool IsStepped => Signal?.ValueNames.Count > 0;

    public string ToolTip => Problem.Length > 0 ? Problem
        : IsFormula ? Definition.Formula
        : string.Join("\n", new[] { $"{MessageName}.{SignalName}", Signal!.Comment }.Where(s => s.Length > 0));

    [ObservableProperty] private bool _plotted = definition.Plotted;
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private string _minimumText = "";
    [ObservableProperty] private string _maximumText = "";

    /// <summary>Connects to the current databases and data.</summary>
    public void Bind(DatabaseSet databases, Dataset? data)
    {
        (Message, Signal, Expression, Sampler, Problem) = (null, null, null, null, "");
        if (IsFormula)
        {
            try
            {
                Expression = Expression.Parse(Definition.Formula, databases);
                Sampler = data?.Watch(Expression);
            }
            catch (ExpressionException e) { Problem = e.Message; }
        }
        else if (databases.FindSignal(MessageName, SignalName) is var (message, signal))
        {
            (Message, Signal) = (message, signal);
            Sampler = data?.Watch(message, signal);
        }
        else Problem = $"{MessageName}.{SignalName} is not in the loaded databases.";
        OnPropertyChanged(nameof(Unit));
        OnPropertyChanged(nameof(ToolTip));
        Refresh();
    }

    public void Unbind(Dataset? data)
    {
        if (Expression != null) data?.Unwatch(Expression);
        else if (Message != null && Signal != null) data?.Unwatch(Message, Signal);
        Sampler = null;
    }

    public void Refresh()
    {
        if (!IsAvailable || Series?.Last is not { } last)
        {
            ValueText = IsAvailable ? "" : "not found";
            MinimumText = MaximumText = "";
            return;
        }
        ValueText = Format(last.Value);
        MinimumText = FormatNumber(Series.Minimum);
        MaximumText = FormatNumber(Series.Maximum);
    }

    /// <summary>Shows the name of a value if the database defines one.</summary>
    public string Format(double physical) => Signal?.NameOf(Signal.ToRaw(physical)) ?? FormatNumber(physical);

    public string FormatNumber(double value) => Signal?.Format(value) ?? value.ToString("G5", CultureInfo.InvariantCulture);
}
