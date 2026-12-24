using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CanAcq.Core.Projects;

namespace CanAcq.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            // A mistake in a view must not end a running measurement.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                window.Workspace.ReportUnexpected(e.Exception);
            };
            if (desktop.Args?.FirstOrDefault(a => a is "--demo" or "--demo-full") is { } demo)
                window.Opened += async (_, _) => await window.StartDemoAsync(fullLoad: demo == "--demo-full");
            // Files given on the command line are opened, so projects can be started from the file manager.
            foreach (var path in (desktop.Args ?? []).Where(File.Exists))
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension == ProjectFile.Extension) window.Workspace.OpenProject(path);
                else if (extension == ".dbc") window.Workspace.AddDatabase(path);
                else _ = window.Workspace.OpenRecordingAsync(path);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
