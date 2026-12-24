using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CanAcq.App.ViewModels;

/// <summary>One element of the panel: shows a received signal or controls a transmitted one.</summary>
public sealed partial class PanelElementViewModel(PanelElement definition, Action<PanelElementViewModel, double> send) : ObservableObject
{
    private MessageDefinition? _message;
    private SignalDefinition? _signal;

    [ObservableProperty] private double _value = definition.Low;
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _isOn;

    public PanelElement Definition { get; } = definition;
    public string Label => Definition.Label.Length > 0 ? Definition.Label : Definition.Signal;
    public string Unit => _signal?.Unit ?? "";
    public double Low => Definition.Low;
    public double High => Definition.High;
    public bool IsValue => Definition.Kind == PanelElementKind.Value;
    public bool IsGauge => Definition.Kind == PanelElementKind.Gauge;
    public bool IsLamp => Definition.Kind == PanelElementKind.Lamp;
    public bool IsSlider => Definition.Kind == PanelElementKind.Slider;
    public bool IsSwitch => Definition.Kind == PanelElementKind.Switch;
    public bool IsButton => Definition.Kind == PanelElementKind.Button;
    public bool IsInput => IsSlider || IsSwitch || IsButton;

    public void Bind(DatabaseSet databases)
    {
        (_message, _signal) = databases.FindSignal(Definition.Message, Definition.Signal) is var (m, s) ? (m, s) : (null, null);
        OnPropertyChanged(nameof(Unit));
        Text = _signal == null ? "not found" : IsInput ? _signal.Format(Value) : "";
    }

    /// <summary>Takes the latest received value.</summary>
    public void Refresh(IReadOnlyDictionary<uint, MessageStatistics> messages)
    {
        if (IsInput || _message == null || _signal == null) return;
        if (!messages.TryGetValue(_message.Key, out var statistics) || !_message.TryDecode(statistics.Last, _signal, out var value)) return;
        Value = value.Physical;
        Text = value.Text;
        // A lamp is on in the upper half of its range, so it works for flags as well as for limits.
        IsOn = value.Physical >= (Low + High) / 2;
    }

    public void Press(bool down) => Change(down ? High : Low);

    partial void OnValueChanged(double value)
    {
        if (IsSlider) Change(value);
    }

    partial void OnIsOnChanged(bool value)
    {
        if (IsSwitch) Change(value ? High : Low);
    }

    private void Change(double value)
    {
        if (_signal == null) return;
        Text = _signal.NameOf(_signal.ToRaw(value)) ?? _signal.Format(value);
        send(this, value);
    }
}
