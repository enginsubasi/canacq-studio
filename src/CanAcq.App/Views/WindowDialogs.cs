using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CanAcq.App.Services;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CanAcq.Core.Recording;

namespace CanAcq.App.Views;

/// <summary>Shows real dialogs on top of a window.</summary>
public sealed class WindowDialogs(Window owner) : IDialogs
{
    public async Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool many, params FileKind[] kinds)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = many, FileTypeFilter = Convert(kinds),
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<string?> SaveFileAsync(string title, string suggestedName, params FileKind[] kinds)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = suggestedName, FileTypeChoices = Convert(kinds),
            DefaultExtension = kinds[0].Patterns[0].TrimStart('*', '.'), ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<int> AskAsync(string title, string message, params string[] buttons)
    {
        var dialog = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i], IsDefault = i == 0, IsCancel = i == buttons.Length - 1, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == 0) button.Classes.Add("primary");
            button.Click += (_, _) => dialog.Close(index);
            row.Children.Add(button);
        }
        dialog.Content = new StackPanel
        {
            Margin = new(24, 20), Spacing = 20, MaxWidth = 460,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, row },
        };
        return await dialog.ShowDialog<int?>(owner) ?? -1;
    }

    public async Task<IReadOnlyList<(MessageDefinition, SignalDefinition)>> PickSignalsAsync(DatabaseSet databases)
    {
        var entries = databases.Messages.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(m => m.Signals.Where(s => s.IsValid)
                .Select(s => new PickerEntry(s.Name, m.Name + (s.Unit.Length > 0 ? $", {s.Unit}" : ""), s.Comment, (m, s))));
        var picked = await new PickerWindow("Add signals", entries).ShowDialog<IReadOnlyList<object>?>(owner);
        return [.. (picked ?? []).Cast<(MessageDefinition, SignalDefinition)>()];
    }

    public async Task<IReadOnlyList<MessageDefinition>> PickMessagesAsync(DatabaseSet databases)
    {
        var entries = databases.Messages.OrderBy(m => m.Key)
            .Select(m => new PickerEntry(m.Name, $"{m.Id:X}{(m.IsExtended ? "x" : "")}" + (m.CycleMs > 0 ? $", {m.CycleMs} ms" : ""), m.Comment, m));
        var picked = await new PickerWindow("Add messages", entries).ShowDialog<IReadOnlyList<object>?>(owner);
        return [.. (picked ?? []).Cast<MessageDefinition>()];
    }

    public Task<PanelElement?> EditPanelElementAsync(DatabaseSet databases) => new PanelElementWindow(databases).ShowDialog<PanelElement?>(owner);

    public Task<WatchedSignal?> EditFormulaAsync(DatabaseSet databases) => new FormulaWindow(databases).ShowDialog<WatchedSignal?>(owner);

    public Task<IntegritySettings?> EditIntegrityAsync(IntegritySettings settings, DatabaseSet databases) =>
        new IntegrityWindow(settings, databases).ShowDialog<IntegritySettings?>(owner);

    public Task<IReadOnlyList<TriggerDefinition>?> EditTriggersAsync(IReadOnlyList<TriggerDefinition> triggers, DatabaseSet databases) =>
        new TriggerWindow(triggers, databases).ShowDialog<IReadOnlyList<TriggerDefinition>?>(owner);

    private static FilePickerFileType[] Convert(FileKind[] kinds) =>
        [.. kinds.Select(k => new FilePickerFileType(k.Name) { Patterns = k.Patterns })];
}
