using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CanAcq.App.ViewModels;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;

namespace CanAcq.App.Views;

public partial class IntegrityWindow : Window
{
    private static readonly Choice<string> Nothing = new("", "None");

    private static readonly Choice<ChecksumMethod>[] Methods =
    [
        new(ChecksumMethod.Xor, "XOR of all bytes"), new(ChecksumMethod.Sum, "Sum of all bytes"),
        new(ChecksumMethod.Crc8J1850, "CRC-8 SAE J1850 (polynomial 1D, start FF)"), new(ChecksumMethod.Crc8Autosar, "CRC-8 AUTOSAR (polynomial 2F, start FF)"),
        new(ChecksumMethod.Crc8Ccitt, "CRC-8 (polynomial 07, start 00)"),
    ];

    public IntegrityWindow() => InitializeComponent();

    public IntegrityWindow(IntegritySettings settings, DatabaseSet databases) : this()
    {
        // Names used in many messages are the likely ones, so they come first.
        var names = databases.Messages.SelectMany(m => m.Signals.Where(s => s.IsValid)).GroupBy(s => s.Name)
            .Select(g => (Name: g.Key, Shortest: g.Min(s => s.Length), Count: g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Name).ToList();
        Fill(CounterBox, names.Where(n => n.Shortest is >= 2 and <= 16), settings.Counter);
        Fill(ChecksumBox, names.Where(n => n.Shortest <= 8), settings.Method == ChecksumMethod.None ? "" : settings.Checksum);
        MethodBox.ItemsSource = Methods;
        MethodBox.SelectedItem = Methods.FirstOrDefault(m => m.Value == settings.Method) ?? Methods[0];
        StartBox.Text = settings.Start.ToString("X2", CultureInfo.InvariantCulture);
        StartBox.TextChanged += (_, _) => Check();
        ChecksumBox.SelectionChanged += (_, _) => Check();
        Check();
    }

    private static void Fill(ComboBox box, IEnumerable<(string Name, int Shortest, int Count)> names, string selected)
    {
        var choices = names.Select(n => new Choice<string>(n.Name, $"{n.Name} ({n.Count} {(n.Count == 1 ? "message" : "messages")})")).Prepend(Nothing).ToList();
        box.ItemsSource = choices;
        box.SelectedItem = choices.FirstOrDefault(c => c.Value == selected) ?? Nothing;
    }

    private bool TryGetStart(out byte start) =>
        byte.TryParse(StartBox.Text?.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out start);

    private void Check()
    {
        var used = ChecksumBox.SelectedItem is Choice<string> { Value.Length: > 0 };
        MethodBox.IsEnabled = StartBox.IsEnabled = used;
        var valid = !used || TryGetStart(out _);
        Problem.Text = valid ? "" : "The start value must be a hexadecimal number from 00 to FF.";
        Accept.IsEnabled = valid;
    }

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        var checksum = ((Choice<string>)ChecksumBox.SelectedItem!).Value;
        TryGetStart(out var start);
        Close(new IntegritySettings
        {
            Counter = ((Choice<string>)CounterBox.SelectedItem!).Value, Checksum = checksum, Start = start,
            Method = checksum.Length > 0 ? ((Choice<ChecksumMethod>)MethodBox.SelectedItem!).Value : ChecksumMethod.None,
        });
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
