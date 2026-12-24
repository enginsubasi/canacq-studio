using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;

namespace CanAcq.App.Views;

public partial class PanelElementWindow : Window
{
    private readonly DatabaseSet _databases = DatabaseSet.Empty;

    public PanelElementWindow() => InitializeComponent();

    public PanelElementWindow(DatabaseSet databases) : this()
    {
        _databases = databases;
        KindBox.ItemsSource = Enum.GetValues<PanelElementKind>();
        SignalBox.ItemsSource = databases.Messages.SelectMany(m => m.Signals.Where(s => s.IsValid).Select(s => $"{m.Name}.{s.Name}")).Order().ToList();
        KindBox.SelectionChanged += (_, _) => Help.Text = Kind switch
        {
            PanelElementKind.Lamp => "Lights up when the received value is in the upper half between Low and High.",
            PanelElementKind.Button => "Sends High while pressed and Low when released.",
            PanelElementKind.Switch => "Sends High when on and Low when off.",
            PanelElementKind.Slider => "Sets the signal in the transmit list between Low and High.",
            _ => "Shows the received value.",
        };
        KindBox.SelectedIndex = 0;
        SignalBox.TextChanged += (_, _) => OnSignalChanged();
        LowBox.TextChanged += (_, _) => Check();
        HighBox.TextChanged += (_, _) => Check();
        Check();
    }

    private PanelElementKind Kind => KindBox.SelectedItem is PanelElementKind kind ? kind : PanelElementKind.Value;

    private (MessageDefinition Message, SignalDefinition Signal)? Selected =>
        SignalBox.Text?.Split('.') is [var message, var signal] ? _databases.FindSignal(message, signal) : null;

    private void OnSignalChanged()
    {
        if (Selected is var (_, signal))
        {
            var range = signal.Maximum > signal.Minimum;
            LowBox.Text = (range ? signal.Minimum : 0).ToString(CultureInfo.InvariantCulture);
            HighBox.Text = (range ? signal.Maximum : 1).ToString(CultureInfo.InvariantCulture);
        }
        Check();
    }

    private void Check() => Accept.IsEnabled = Selected != null && Number(LowBox.Text) is { } low && Number(HighBox.Text) is { } high && high > low;

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        var (message, signal) = Selected!.Value;
        Close(new PanelElement
        {
            Kind = Kind, Message = message.Name, Signal = signal.Name, Label = LabelBox.Text?.Trim() ?? "",
            Low = Number(LowBox.Text)!.Value, High = Number(HighBox.Text)!.Value,
        });
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private static double? Number(string? text) =>
        double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
