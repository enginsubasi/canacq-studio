using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CanAcq.App.ViewModels;
using CanAcq.Core.Databases;
using CanAcq.Core.Recording;

namespace CanAcq.App.Views;

public partial class TriggerWindow : Window
{
    private readonly ObservableCollection<TriggerRowViewModel> _rows = [];
    private readonly DatabaseSet _databases = DatabaseSet.Empty;

    public TriggerWindow() => InitializeComponent();

    public TriggerWindow(IReadOnlyList<TriggerDefinition> triggers, DatabaseSet databases) : this()
    {
        _databases = databases;
        foreach (var trigger in triggers.DefaultIfEmpty(new TriggerDefinition())) _rows.Add(new TriggerRowViewModel(trigger, databases));
        Rows.ItemsSource = _rows;
    }

    private void OnAdd(object? sender, RoutedEventArgs e) => _rows.Add(new TriggerRowViewModel(new TriggerDefinition(), _databases));

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TriggerRowViewModel row }) _rows.Remove(row);
    }

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        // Invalid rows show their problem, so the window stays open.
        if (_rows.All(r => r.IsValid)) Close((IReadOnlyList<TriggerDefinition>)[.. _rows.Select(r => r.ToDefinition())]);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
