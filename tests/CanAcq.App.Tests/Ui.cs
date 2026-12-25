using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CanAcq.App.Services;
using CanAcq.App.ViewModels;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CanAcq.Core.Recording;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CanAcq.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class FakeDialogs : IDialogs
{
    public Queue<string> Files { get; } = [];
    public Queue<int> Answers { get; } = [];
    public List<string> Questions { get; } = [];
    public Func<DatabaseSet, IReadOnlyList<(MessageDefinition, SignalDefinition)>> Signals { get; set; } = _ => [];
    public Func<DatabaseSet, IReadOnlyList<MessageDefinition>> Messages { get; set; } = _ => [];

    public Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool many, params FileKind[] kinds) =>
        Task.FromResult<IReadOnlyList<string>>(Files.TryDequeue(out var file) ? [file] : []);

    public Task<string?> SaveFileAsync(string title, string suggestedName, params FileKind[] kinds) =>
        Task.FromResult(Files.TryDequeue(out var file) ? file : null);

    public Task<int> AskAsync(string title, string message, params string[] buttons)
    {
        Questions.Add(title);
        return Task.FromResult(Answers.TryDequeue(out var answer) ? answer : -1);
    }

    public Task<IReadOnlyList<(MessageDefinition Message, SignalDefinition Signal)>> PickSignalsAsync(DatabaseSet databases) =>
        Task.FromResult<IReadOnlyList<(MessageDefinition Message, SignalDefinition Signal)>>(Signals(databases));

    public Task<IReadOnlyList<MessageDefinition>> PickMessagesAsync(DatabaseSet databases) => Task.FromResult(Messages(databases));

    public PanelElement? Element { get; set; }
    public Task<PanelElement?> EditPanelElementAsync(DatabaseSet databases) => Task.FromResult(Element);
    public WatchedSignal? Formula { get; set; }
    public IReadOnlyList<TriggerDefinition>? Triggers { get; set; }
    public IntegritySettings? Integrity { get; set; }
    public Task<IntegritySettings?> EditIntegrityAsync(IntegritySettings settings, DatabaseSet databases) => Task.FromResult(Integrity);
    public Task<WatchedSignal?> EditFormulaAsync(DatabaseSet databases) => Task.FromResult(Formula);

    public Task<IReadOnlyList<TriggerDefinition>?> EditTriggersAsync(IReadOnlyList<TriggerDefinition> triggers, DatabaseSet databases) =>
        Task.FromResult(Triggers);
}

/// <summary>Runs a test inside a headless application with real rendering.</summary>
public static class Ui
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));

    public static string SamplePath => Path.Combine(AppContext.BaseDirectory, "samples", "EV_sample.dbc");

    public static Task Run(Func<MainWindow, FakeDialogs, string, Task> test) => Session.Dispatch(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("canacq-ui-").FullName;
        var dialogs = new FakeDialogs();
        var window = new MainWindow(new WorkspaceViewModel(dialogs, Path.Combine(folder, "sessions"))) { Width = 1440, Height = 900 };
        try
        {
            window.Show();
            await test(window, dialogs, folder);
        }
        finally
        {
            window.Workspace.Dispose();
            dialogs.Answers.Clear();
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
        return true;
    }, CancellationToken.None);

    public static async Task WaitFor(Func<bool> condition, string what, double seconds = 10)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed.TotalSeconds < seconds, $"Timed out waiting for {what}.");
            await Task.Delay(15);
        }
    }

    public static void Render()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    /// <summary>Saves a picture when CANACQ_SCREENSHOTS names a folder. Always renders, so drawing errors surface.</summary>
    public static void Capture(MainWindow window, string name)
    {
        window.Workspace.Tick(force: true);
        Render();
        Save(window, name);
    }

    public static void Save(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("CANACQ_SCREENSHOTS") is { Length: > 0 } folder)
            frame.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
