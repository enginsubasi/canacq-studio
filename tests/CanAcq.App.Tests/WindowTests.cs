using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CanAcq.App.ViewModels;
using CanAcq.Core.Projects;
using CanAcq.Core.Protocol;

namespace CanAcq.App.Tests;

public class WindowTests
{
    private static async Task StartSimulation(WorkspaceViewModel workspace, string port = "sim", CanMode mode = CanMode.Silent)
    {
        workspace.SelectedPort = workspace.Ports.First(p => p.Name == port);
        workspace.SelectedMode = workspace.Modes.First(m => m.Value == mode);
        await workspace.StartAsync();
        Assert.True(workspace.IsRunning, workspace.Message);
    }

    private static void AddSampleSignals(WorkspaceViewModel workspace)
    {
        Assert.True(workspace.AddDatabase(Ui.SamplePath), workspace.Message);
        workspace.AddSignal("Vehicle_Status", "VehicleSpeed");
        workspace.AddSignal("Motor_Status", "MotorTorque");
        workspace.AddSignal("Pack_Status", "PackVoltage");
        workspace.AddSignal("Vehicle_Status", "GearSelected", plotted: false);
    }

    [Fact]
    public Task Live_measurement_shows_everything() => Ui.Run(async (window, _, _) =>
    {
        var workspace = window.Workspace;
        Ui.Capture(window, "empty");
        AddSampleSignals(workspace);
        workspace.AddTransmitRow();
        workspace.ClearMessage();
        await StartSimulation(workspace, mode: CanMode.Normal);
        workspace.TransmitEnabled = true;
        workspace.TransmitRows[0].Active = true;
        await Task.Delay(3500);
        workspace.Trace.Toggle(1);
        Ui.Capture(window, "live");
        Assert.InRange(workspace.Statistics!.FramesPerSecond, 2300, 3100);
        Assert.True(workspace.TransmitRows[0].Item.Sent > 20);
        Assert.Equal("D", workspace.Signals[3].ValueText);
        Assert.True(workspace.Trace.RowCount > 5000);
        Assert.False(workspace.HasLoss);
        workspace.IsChronological = false;
        Ui.Capture(window, "fixed");
        Assert.InRange(workspace.Trace.RowCount, 20, 60);
    });

    [Fact]
    public Task Full_load_keeps_the_window_responsive() => Ui.Run(async (window, _, _) =>
    {
        var workspace = window.Workspace;
        AddSampleSignals(workspace);
        await StartSimulation(workspace, "sim-full");
        var times = new List<double>();
        for (var i = 0; i < 25; i++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            workspace.Tick(force: true);
            Ui.Render();
            times.Add(clock.Elapsed.TotalMilliseconds);
            await Task.Delay(50);
        }
        times.Sort();
        Ui.Capture(window, "full-load");
        // Headless rendering draws the whole window on the CPU, about half of this time without any pane.
        Assert.True(times[times.Count / 2] < 100, $"Median refresh {times[times.Count / 2]:F1} ms");
        Assert.InRange(workspace.Statistics!.FramesPerSecond, 20_000, 22_000);
        Assert.True(workspace.Data!.Statistics.Backlog < 5_000);
        Console.WriteLine($"refresh median {times[times.Count / 2]:F1} ms, max {times[^1]:F1} ms");
    });

    [Fact]
    public Task Silent_mode_blocks_transmitting() => Ui.Run(async (window, _, _) =>
    {
        var workspace = window.Workspace;
        workspace.AddTransmitRow();
        await StartSimulation(workspace);
        Assert.False(workspace.CanTransmit);
        workspace.TransmitEnabled = true;
        Assert.False(workspace.TransmitEnabled);
        workspace.SendOnce(workspace.TransmitRows[0]);
        await Task.Delay(100);
        Assert.Equal(0, workspace.TransmitRows[0].Item.Sent);
        Assert.Contains("off", workspace.Message);
    });

    [Fact]
    public Task Recording_from_the_middle_contains_the_whole_measurement() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        var file = Path.Combine(folder, "run.asc");
        await StartSimulation(workspace);
        await Task.Delay(300);
        dialogs.Files.Enqueue(file);
        await workspace.ToggleRecordingAsync();
        Assert.True(workspace.IsRecording);
        await Task.Delay(300);
        workspace.Stop();
        var total = workspace.Data!.Frames.Count;
        Assert.True(total > 1000);
        Assert.False(workspace.IsRecording);

        // The measurement is saved, so opening the file must not ask.
        await workspace.OpenRecordingAsync(file);
        Assert.Empty(dialogs.Questions);
        Assert.Equal(total, workspace.Data!.Frames.Count);
        AddSampleSignals(workspace);
        await Ui.WaitFor(() => workspace.Signals[0].Sampler!.Backlog == 0, "signals");
        Ui.Capture(window, "offline");
        Assert.NotEqual("", workspace.Signals[0].ValueText);
    });

    [Fact]
    public Task Unsaved_data_is_protected() => Ui.Run(async (window, dialogs, _) =>
    {
        var workspace = window.Workspace;
        await StartSimulation(workspace);
        await Task.Delay(100);
        workspace.Stop();
        var before = workspace.Data;
        dialogs.Answers.Enqueue(2);
        await workspace.StartAsync();
        Assert.False(workspace.IsRunning);
        Assert.Same(before, workspace.Data);
        dialogs.Answers.Enqueue(1);
        await workspace.StartAsync();
        Assert.True(workspace.IsRunning);
        Assert.Equal(["Unsaved measurement", "Unsaved measurement"], dialogs.Questions);
    });

    [Fact]
    public Task Missing_port_gives_a_clear_message() => Ui.Run(async (window, _, _) =>
    {
        var workspace = window.Workspace;
        workspace.SelectedPort = new PortChoice("COM250", "COM250");
        await workspace.StartAsync();
        Assert.False(workspace.IsRunning);
        Assert.True(workspace.MessageIsError);
        Assert.NotEqual("", workspace.Message);
    });

    [Fact]
    public Task Project_restores_the_workspace_but_never_the_transmit_switch() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        AddSampleSignals(workspace);
        dialogs.Messages = d => [d.Messages.First(m => m.Name == "Bench_Request")];
        await workspace.AddTransmitFromDatabaseAsync();
        workspace.FilterText = "Motor*";
        workspace.SelectedMode = workspace.Modes.First(m => m.Value == CanMode.Normal);
        dialogs.Files.Enqueue(Path.Combine(folder, "a.canacq"));
        await workspace.SaveProjectAsync();
        Assert.StartsWith("a - ", workspace.Title);

        workspace.ApplyProject(new ProjectFile());
        Assert.Empty(workspace.Signals);
        workspace.OpenProject(Path.Combine(folder, "a.canacq"));
        Assert.Equal(4, workspace.Signals.Count);
        Assert.Equal("7A0", Assert.Single(workspace.TransmitRows).IdText);
        Assert.Equal("Motor*", workspace.FilterText);
        Assert.Equal(CanMode.Normal, workspace.SelectedMode!.Value);
        Assert.False(workspace.TransmitEnabled);
        Assert.False(workspace.MessageIsError, workspace.Message);
    });

    [Fact]
    public Task Filter_and_search_work_in_the_trace() => Ui.Run(async (window, _, _) =>
    {
        var workspace = window.Workspace;
        workspace.AddDatabase(Ui.SamplePath);
        await StartSimulation(workspace);
        await Task.Delay(400);
        workspace.Stop();
        var all = workspace.Trace.RowCount;
        workspace.FilterText = "Motor_Status";
        await Ui.WaitFor(() => workspace.Data!.FilterIndex!.Backlog == 0, "the filter");
        workspace.Tick(force: true);
        Assert.InRange(workspace.Trace.RowCount, 10, all / 10);
        Assert.All(Enumerable.Range(0, 10), i => Assert.Equal(0x110u, workspace.Trace.GetRow(i)!.Value.Frame.Id));

        workspace.Trace.Toggle(2);
        Assert.True(workspace.Trace.GetRow(3)!.Value.IsSignal);
        Assert.Equal("DcCurrent", workspace.Trace.GetRow(5)!.Value.Signal!.Value.Signal.Name);
        Assert.False(workspace.Trace.GetRow(6)!.Value.IsSignal);
        workspace.Trace.Toggle(2);

        workspace.FilterText = "Moto";
        Assert.Contains("Moto", workspace.FilterError);
        workspace.FilterText = "";
        workspace.Tick(force: true);
        Assert.Equal(all, workspace.Trace.RowCount);
        workspace.SearchText = "200";
        var row = await workspace.FindNextAsync(-1);
        Assert.Equal(0x200u, workspace.Trace.GetRow(row!.Value)!.Value.Frame.Id);
        var next = await workspace.FindNextAsync(row.Value);
        Assert.True(next > row);
    });

    [Fact]
    public Task Mouse_and_wheel_work_on_the_trace_and_graphics() => Ui.Run(async (window, _, _) =>
    {
        var workspace = window.Workspace;
        AddSampleSignals(workspace);
        await StartSimulation(workspace);
        await Task.Delay(2500);
        Ui.Capture(window, "input");
        var trace = window.FindControl<Controls.TraceView>("TraceTable")!;
        Assert.True(trace.Following);
        var point = trace.TranslatePoint(new Point(200, 100), window)!.Value;
        window.MouseWheel(point, new(0, 5));
        Assert.False(trace.Following);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.True(trace.SelectedRow >= 0);
        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        Assert.True(trace.Following);

        var plot = window.FindControl<Controls.PlotView>("Plot")!;
        var center = plot.TranslatePoint(new Point(80, 100), window)!.Value;
        var span = workspace.Plot.SpanNs;
        window.MouseWheel(center, new(0, 2));
        Assert.True(workspace.Plot.SpanNs < span);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Assert.NotNull(workspace.Plot.Cursor1);
        window.MouseDown(center + new Point(30, 0), MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(center + new Point(30, 0), MouseButton.Left, RawInputModifiers.Shift);
        Assert.True(workspace.Plot.Cursor2 > workspace.Plot.Cursor1);
        Ui.Capture(window, "cursors");
    });

    [Theory]
    [InlineData("GG", "00", "", "hexadecimal")]
    [InlineData("800", "00", "", "extended")]
    [InlineData("100", "0", "", "pairs")]
    [InlineData("100", "00 11 22 33 44 55 66 77 88", "", "pairs")]
    [InlineData("100", "00", "0.1", "at least 1")]
    [InlineData("100", "0011", "12,5", "")]
    public void Transmit_input_is_checked(string id, string data, string period, string error)
    {
        var row = new TransmitRowViewModel(new TransmitEntry { Id = "1", Active = true }) { IdText = id, DataText = data, PeriodText = period };
        Assert.Equal(error.Length == 0, row.IsValid);
        Assert.Contains(error, row.Error);
        Assert.Equal(row.IsValid, row.Item.Active);
    }
}
