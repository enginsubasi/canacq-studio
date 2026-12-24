using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace CanAcq.App.Controls;

/// <summary>Moves the surrounding pane into a window of its own, for example on a second screen, and back when that window closes.</summary>
public sealed class DetachButton : Button
{
    private Window? _window;

    public DetachButton()
    {
        Content = "Detach";
        ToolTip.SetTip(this, "Show this pane in its own window");
    }

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>Title of the window.</summary>
    public string Title { get; set; } = "";

    protected override void OnClick()
    {
        base.OnClick();
        if (_window != null) _window.Close();
        else Detach();
    }

    private void Detach()
    {
        if (this.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("pane")) is not { Parent: Grid home } pane) return;
        if (TopLevel.GetTopLevel(this) is not Window main) return;
        var index = home.Children.IndexOf(pane);
        var back = new Button { Content = "Bring back", HorizontalAlignment = HorizontalAlignment.Center };
        var placeholder = new StackPanel
        {
            Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = $"{Title} is shown in its own window.", Classes = { "muted" }, HorizontalAlignment = HorizontalAlignment.Center }, back },
        };
        Grid.SetRow(placeholder, Grid.GetRow(pane));
        Grid.SetColumn(placeholder, Grid.GetColumn(pane));
        var size = pane.Bounds.Size;
        home.Children[index] = placeholder;

        var window = _window = new Window
        {
            Title = $"{Title} - CANAcq Studio", Width = Math.Max(400, size.Width), Height = Math.Max(300, size.Height),
            DataContext = main.DataContext, Content = pane, Icon = main.Icon,
        };
        Content = "Attach";
        back.Click += (_, _) => window.Close();
        void CloseWithMain(object? sender, EventArgs e) => window.Close();
        main.Closed += CloseWithMain;
        window.Closing += (_, _) =>
        {
            main.Closed -= CloseWithMain;
            window.Content = null;
            var at = home.Children.IndexOf(placeholder);
            if (at >= 0) home.Children[at] = pane;
            Content = "Detach";
            _window = null;
        };
        window.Show();
    }
}
