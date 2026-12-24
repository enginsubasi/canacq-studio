using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace CanAcq.App.Views;

public sealed record PickerEntry(string Name, string Details, string Comment, object Value)
{
    public string? ToolTip => Comment.Length > 0 ? Comment : null;

    public bool Matches(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
        Name.Contains(word, StringComparison.OrdinalIgnoreCase)
        || Details.Contains(word, StringComparison.OrdinalIgnoreCase)
        || Comment.Contains(word, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A searchable list with multiple selection. The selection survives changes of the search text.</summary>
public partial class PickerWindow : Window
{
    private readonly List<PickerEntry> _entries = [];
    private readonly HashSet<PickerEntry> _chosen = [];
    private bool _filtering;

    public PickerWindow() => InitializeComponent();

    public PickerWindow(string title, IEnumerable<PickerEntry> entries) : this()
    {
        Title = title;
        _entries.AddRange(entries);
        Search.TextChanged += (_, _) => ApplyFilter();
        List.SelectionChanged += (_, e) =>
        {
            if (_filtering) return;
            foreach (var entry in e.RemovedItems.OfType<PickerEntry>()) _chosen.Remove(entry);
            foreach (var entry in e.AddedItems.OfType<PickerEntry>()) _chosen.Add(entry);
            UpdateSummary();
        };
        ApplyFilter();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Search.Focus();
    }

    private void ApplyFilter()
    {
        _filtering = true;
        var visible = _entries.Where(e => e.Matches(Search.Text ?? "")).ToList();
        List.ItemsSource = visible;
        foreach (var entry in visible.Where(_chosen.Contains)) List.SelectedItems?.Add(entry);
        _filtering = false;
        UpdateSummary();
    }

    private void UpdateSummary() => Summary.Text = $"{_chosen.Count} selected of {_entries.Count}";

    private void OnAccept(object? sender, RoutedEventArgs e) => Close((IReadOnlyList<object>)[.. _entries.Where(_chosen.Contains).Select(x => x.Value)]);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is not PickerEntry entry) return;
        _chosen.Add(entry);
        OnAccept(sender, e);
    }
}
