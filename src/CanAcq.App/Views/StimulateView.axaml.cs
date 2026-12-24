using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CanAcq.App.ViewModels;

namespace CanAcq.App.Views;

/// <summary>Signal values, auto replies, the panel, and the script.</summary>
public partial class StimulateView : UserControl
{
    public StimulateView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (Workspace is { } workspace)
                workspace.ScriptOutput.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(OutputScroll.ScrollToEnd, DispatcherPriority.Background);
        };
    }

    private WorkspaceViewModel? Workspace => DataContext as WorkspaceViewModel;

    private void OnSendOnce(object? sender, RoutedEventArgs e)
    {
        if (Workspace is { SelectedTransmitRow: { } row } workspace) workspace.SendOnce(row);
    }

    private void OnRemoveReply(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ReplyRowViewModel row }) Workspace?.RemoveReply(row);
    }

    private void OnRemoveElement(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PanelElementViewModel element }) Workspace?.RemovePanelElement(element);
    }

    private void OnPanelButtonLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PanelElementViewModel { IsButton: true } element, Tag: null } button) return;
        // Loaded comes again when the pane moves to another window.
        button.Tag = element;
        button.PropertyChanged += (_, change) =>
        {
            // Holding the button keeps the high value, with the mouse as well as with the keyboard.
            if (change.Property == Button.IsPressedProperty) element.Press(button.IsPressed);
        };
    }
}
