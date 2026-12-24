using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CanAcq.App.ViewModels;
using CanAcq.Core.Calibration;

namespace CanAcq.App.Views;

/// <summary>Parameters and measurements of an ECU.</summary>
public partial class CalibrateView : UserControl
{
    private WorkspaceViewModel? _workspace;

    public CalibrateView()
    {
        InitializeComponent();
        Table.SelectionChanged += ShowSelection;
        Table.TextTyped += text =>
        {
            if (_workspace is not { IsWritingAllowed: true }) return;
            CellBox.Text = text;
            CellBox.Focus();
            CellBox.CaretIndex = text.Length;
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not WorkspaceViewModel workspace || workspace == _workspace) return;
            _workspace = workspace;
            Plot.Model = workspace.EcuPlot;
            workspace.CalibrationChanged += ShowValues;
            workspace.Refreshed += () =>
            {
                if (IsEffectivelyVisible) Plot.Show([.. workspace.EcuMeasurements.Where(m => m.IsSelected)]);
            };
            ShowValues();
        };
    }

    private void ShowValues()
    {
        var selected = _workspace?.SelectedCharacteristic;
        var hasValues = selected?.Values != null;
        GridHint.IsVisible = !hasValues;
        ObjectTitle.Text = selected == null ? "Values" : selected.Name + (selected.Definition.Conversion.Unit.Length > 0 ? $" ({selected.Definition.Conversion.Unit})" : "");
        Table.Show(hasValues ? selected : null);
        ShowSelection();
    }

    /// <summary>Draws the row of the selected cell and offers its value for editing.</summary>
    private void ShowSelection()
    {
        if (_workspace?.SelectedCharacteristic is not { Values: { } values, Reference: { } reference } selected)
        {
            Curve.Show([], [], [], "", "");
            CurveTitle.Text = "Curve";
            return;
        }
        var c = selected.Definition;
        var row = Table.Selection.Top;
        _workspace.CellText = c.Conversion.Format(values[c.Index(row, Table.Selection.Left)]);
        if (c.Shape == A2lShape.Value) Curve.Show([], [], [], "", "");
        else
        {
            var columns = Enumerable.Range(0, c.Columns).ToList();
            Curve.Show(selected.Axes[0], [.. columns.Select(i => values[c.Index(row, i)])], [.. columns.Select(i => reference[c.Index(row, i)])],
                Title(c.Axes[0].Name, c.Axes[0].Conversion.Unit), Title("", c.Conversion.Unit));
        }
        CurveTitle.Text = c.Shape == A2lShape.Map ? $"Row {c.Axes[1].Conversion.Format(selected.Axes[1][row])} {c.Axes[1].Conversion.Unit}" : "Curve";

        static string Title(string name, string unit) => unit.Length == 0 ? name : name.Length == 0 ? unit : $"{name} ({unit})";
    }

    private async void OnSet(object? sender, RoutedEventArgs e) => await SetAsync();

    private async void OnCellKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SetAsync();
        Table.Focus();
    }

    /// <summary>Understands a value name, a number, and changes such as +5, -5 after a number exists, *1.1, or /2.</summary>
    public async Task SetAsync()
    {
        if (_workspace?.SelectedCharacteristic is not { } selected) return;
        var text = (_workspace.CellText ?? "").Trim().Replace(',', '.');
        Func<double, double>? change = null;
        foreach (var (key, name) in selected.Definition.Conversion.Names)
            if (name.Equals(text, StringComparison.OrdinalIgnoreCase)) change = _ => selected.Definition.Conversion.ToPhysical(key);
        if (change == null && text.Length > 1 && text[0] is '+' or '*' or '/' && Number(text[1..]) is { } operand)
            change = text[0] switch { '+' => v => v + operand, '*' => v => v * operand, _ => v => v / operand };
        else if (change == null && Number(text) is { } value) change = _ => value;
        if (change != null && Table.Edit(change) is { } values) await _workspace.ChangeSelectedAsync(values);

        static double? Number(string t) => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    }

    private async void OnInterpolate(object? sender, RoutedEventArgs e)
    {
        if (_workspace != null && Table.Interpolate() is { } values) await _workspace.ChangeSelectedAsync(values);
    }

    private void OnLive(object? sender, RoutedEventArgs e) => _workspace?.EcuPlot.Follow();
}
