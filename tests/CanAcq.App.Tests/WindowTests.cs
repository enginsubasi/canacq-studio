using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CanAcq.App.ViewModels;
using CanAcq.Core.Projects;
using CanAcq.Core.Protocol;
using CanAcq.Core.Recording;
using CanAcq.Core.Transmit;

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
    [Trait("Category", "Timing")]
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
        Assert.False(workspace.Trace.GetRow(8)!.Value.IsSignal);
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

    private static void OpenAnalyze(MainWindow window)
    {
        window.FindControl<TabControl>("Tabs")!.SelectedIndex = 1;
        Ui.Render();
        window.FindControl<Views.AnalyzeView>("Analyze")!.RefreshAll();
    }

    [Fact]
    public Task Analysis_shows_triggers_formulas_and_a_comparison() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        AddSampleSignals(workspace);
        dialogs.Formula = new WatchedSignal { Signal = "MotorPower", Formula = "MotorTorque * MotorSpeed * 2 * pi / 60000", Unit = "kW" };
        await workspace.AddFormulaAsync();
        Assert.True(workspace.Signals[4].IsAvailable, workspace.Signals[4].Problem);

        await StartSimulation(workspace);
        dialogs.Triggers = [new TriggerDefinition { Text = "MotorTorque > 60", BeforeMs = 200, AfterMs = 300 }];
        dialogs.Files.Enqueue(Path.Combine(folder, "events.mf4"));
        await workspace.RecordOnTriggerAsync();
        Assert.True(workspace.IsRecording, workspace.Message);
        await Task.Delay(3200);
        dialogs.Files.Enqueue(Path.Combine(folder, "all.mf4"));
        workspace.Stop();
        await workspace.SaveMeasurementAsync();
        var trigger = Assert.Single(workspace.TriggerEvents);
        Assert.NotEqual("", workspace.Signals[4].ValueText);

        dialogs.Files.Enqueue(Path.Combine(folder, "events.mf4"));
        await workspace.OpenComparisonAsync();
        Assert.NotNull(workspace.Comparison);
        Assert.InRange(workspace.Comparison.Frames.Count, 1200, 1500);
        Assert.InRange(workspace.Comparison.Frames[0].TimeNs, trigger.TimeNs - 200_000_000, trigger.TimeNs - 190_000_000);
        OpenAnalyze(window);
        await Task.Delay(200);
        workspace.Plot.Fit();
        workspace.Plot.Cursor1 = 1_000_000_000;
        workspace.Plot.Cursor2 = 2_500_000_000;
        OpenAnalyze(window);
        await Task.Delay(200);
        Ui.Capture(window, "analyze");
        Assert.Contains(workspace.CompareRows(), r => r.Cells[0] == "MotorTorque max");
    });

    [Fact]
    public Task Replay_sends_a_recording_only_with_the_switch_on() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        var file = Path.Combine(folder, "short.blf");
        using (var writer = new BlfWriter(file, DateTime.Now))
            writer.Write([.. Enumerable.Range(0, 50).Select(i => Core.CanFrame.Create(0x55, [(byte)i], timeNs: i * 5_000_000L))]);
        workspace.SelectedPort = workspace.Ports.First(p => p.Name == "sim");
        workspace.SelectedMode = workspace.Modes.First(m => m.Value == CanMode.LoopbackSilent);
        await workspace.StartAsync();
        await workspace.ReplayAsync();
        Assert.False(workspace.IsReplaying);
        workspace.TransmitEnabled = true;
        dialogs.Files.Enqueue(file);
        await workspace.ReplayAsync();
        Assert.True(workspace.IsReplaying, workspace.Message);
        await Ui.WaitFor(() => { workspace.Tick(force: true); return !workspace.IsReplaying; }, "the replay");
        Assert.Contains("50 frames", workspace.Message);
    });

    [Fact]
    public Task Stimulation_edits_signals_answers_frames_and_runs_a_script() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        workspace.AddDatabase(Ui.SamplePath);
        dialogs.Messages = d => [d.Messages.First(m => m.Name == "Torque_Command")];
        await workspace.AddTransmitFromDatabaseAsync();
        var row = workspace.TransmitRows[0];
        row.Signals[0].ValueText = "120";
        Assert.StartsWith("B0 04", row.DataText);
        row.DataText = "0A 00 00 00 00 00 00 00";
        Assert.Equal("1.0", row.Signals[0].ValueText);
        row.Signals[0].Kind = row.Signals[0].Kinds.First(k => k.Value == WaveformKind.Sine);
        row.Active = true;

        workspace.AddReply();
        (workspace.ReplyRows[0].WhenText, workspace.ReplyRows[0].Active) = ("Vehicle_Status", true);
        foreach (var (kind, message, signal, high) in new[]
        {
            (PanelElementKind.Gauge, "Vehicle_Status", "VehicleSpeed", 120.0), (PanelElementKind.Lamp, "Vehicle_Status", "VehicleState", 4),
            (PanelElementKind.Value, "Pack_Status", "PackVoltage", 500), (PanelElementKind.Slider, "Torque_Command", "SpeedLimit", 250),
            (PanelElementKind.Switch, "Torque_Command", "EnableFlag", 1), (PanelElementKind.Button, "Bench_Request", "RequestCode", 1),
        }) workspace.AddPanelElement(new PanelElement { Kind = kind, Message = message, Signal = signal, High = high });

        await StartSimulation(workspace, mode: CanMode.Normal);
        workspace.TransmitEnabled = true;
        await workspace.ToggleScriptAsync();
        Assert.True(workspace.IsScriptRunning, string.Join("\n", workspace.ScriptOutput));
        workspace.PanelElements[3].Value = 100;
        Assert.Equal("100.00", row.Signals[1].ValueText);
        await Task.Delay(1500);
        window.FindControl<TabControl>("Tabs")!.SelectedIndex = 2;
        Ui.Capture(window, "stimulate");
        Assert.True(workspace.ReplyRows[0].Rule!.Sent > 20);
        Assert.Equal("Ready", workspace.PanelElements[1].Text);
        Assert.True(workspace.PanelElements[1].IsOn);
        var torque = workspace.Statistics!.Messages.Single(m => m.Last is { Id: 0x101, IsTransmitted: true });
        Assert.True(torque.Rate > 60);

        dialogs.Files.Enqueue(Path.Combine(folder, "s.cs"));
        await workspace.SaveScriptAsync();
        dialogs.Files.Enqueue(Path.Combine(folder, "p.canacq"));
        await workspace.SaveProjectAsync();
        workspace.Stop();
        Assert.False(workspace.IsScriptRunning);
        workspace.ApplyProject(new ProjectFile());
        Assert.Empty(workspace.PanelElements);
        workspace.OpenProject(Path.Combine(folder, "p.canacq"));
        Assert.Equal(6, workspace.PanelElements.Count);
        Assert.Equal(WaveformKind.Sine, workspace.TransmitRows[0].Signals[0].Kind.Value);
        Assert.Equal("Vehicle_Status", workspace.ReplyRows[0].WhenText);
        Assert.Equal("s.cs", workspace.ScriptName);
        Assert.False(workspace.IsScriptRunning);
    });

    [Fact]
    public Task Diagnostics_reads_values_and_clears_codes_only_after_confirmation() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        await StartSimulation(workspace, "sim-obd-off", CanMode.Normal);
        await workspace.ConnectVehicleAsync();
        Assert.False(workspace.IsVehicleConnected);
        Assert.Contains("Transmit", workspace.Message);
        workspace.TransmitEnabled = true;
        await workspace.ConnectVehicleAsync();
        Assert.True(workspace.IsVehicleConnected, workspace.Message);
        Assert.Contains("SAMPLE00000000000", workspace.VehicleText);
        await workspace.ReadCodesAsync();
        Assert.Equal(3, workspace.TroubleCodes.Count);
        await workspace.ReadIdentifierAsync();
        Assert.Contains("SAMPLE", workspace.IdentifierResult);
        workspace.TogglePolling();
        await Task.Delay(800);
        window.FindControl<TabControl>("Tabs")!.SelectedIndex = 3;
        Ui.Capture(window, "diagnose");
        Assert.All(workspace.Pids.Where(p => p.IsSelected), p => Assert.NotEqual("", p.ValueText));
        Assert.Equal("P0301", Assert.Single(workspace.FreezeFrames).Code);
        await workspace.ReadMonitorTestsAsync();
        Assert.Equal(6, workspace.MonitorTests.Count);
        dialogs.Files.Enqueue(Path.Combine(folder, "live.csv"));
        await workspace.SaveLiveValuesAsync();
        Assert.Contains(File.ReadAllLines(Path.Combine(folder, "live.csv")), l => l.Contains(",Coolant temperature,89,"));

        await workspace.ClearCodesAsync();
        Assert.Equal(3, workspace.TroubleCodes.Count);
        dialogs.Answers.Enqueue(0);
        await workspace.ClearCodesAsync();
        Assert.Equal(3, workspace.TroubleCodes.Count);
        dialogs.Answers.Enqueue(0);
        dialogs.Files.Enqueue(Path.Combine(folder, "report.txt"));
        await workspace.ClearCodesAsync();
        Assert.Empty(workspace.TroubleCodes);
        Assert.Contains("P0301", File.ReadAllText(Path.Combine(folder, "report.txt")));
        workspace.TransmitEnabled = false;
        await Ui.WaitFor(() => !workspace.IsPolling, "polling to stop");
        workspace.Stop();
        Assert.False(workspace.IsVehicleConnected);
    });

    [Fact]
    public Task Control_units_are_found_and_cleared_one_by_one() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        await StartSimulation(workspace, "sim-obd-off", CanMode.Normal);
        workspace.TransmitEnabled = true;
        await workspace.ConnectVehicleAsync();
        await workspace.FindUnitsAsync();
        Assert.Equal(["01", "02", "03", "15", "17", "19", "5F"], workspace.Units.Select(u => u.Unit.Number));
        Assert.All(workspace.Units, u => Assert.NotNull(u.Codes));
        workspace.SelectedUnit = workspace.Units.Single(u => u.Unit.Number == "03");
        window.FindControl<TabControl>("Tabs")!.SelectedIndex = 3;
        Ui.Render();
        var results = window.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "Results");
        results.SelectedIndex = 3;
        Ui.Capture(window, "units");

        dialogs.Answers.Enqueue(1);
        await workspace.ClearUnitCodesAsync();
        Assert.Single(workspace.SelectedUnit.Codes!);
        dialogs.Answers.Enqueue(0);
        dialogs.Files.Enqueue(Path.Combine(folder, "units.txt"));
        await workspace.ClearUnitCodesAsync();
        Assert.Empty(workspace.SelectedUnit.Codes!);
        Assert.Single(workspace.Units.Single(u => u.Unit.Number == "17").Codes!);
        var report = File.ReadAllText(Path.Combine(folder, "units.txt"));
        Assert.Contains("49421", report);
        Assert.Contains("extended data 01030228", report);
    });

    [Fact]
    public Task Codes_are_not_cleared_while_the_engine_runs() => Ui.Run(async (window, dialogs, _) =>
    {
        var workspace = window.Workspace;
        await StartSimulation(workspace, "sim-obd", CanMode.Normal);
        workspace.TransmitEnabled = true;
        await workspace.ConnectVehicleAsync();
        await workspace.ReadCodesAsync();
        // An answer waits, but the question must not even be asked.
        dialogs.Answers.Enqueue(0);
        await workspace.ClearCodesAsync();
        Assert.Contains("engine is running", workspace.Message);
        Assert.Single(dialogs.Answers);
        Assert.Equal(3, workspace.TroubleCodes.Count);
    });

    [Fact]
    public Task Calibration_measures_and_writes_only_after_permission() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        Assert.True(workspace.LoadEcuDescription(Path.Combine(Path.GetDirectoryName(Ui.SamplePath)!, "demo_ecu.a2l")), workspace.Message);
        await StartSimulation(workspace, "sim-xcp", CanMode.Normal);
        workspace.TransmitEnabled = true;
        await workspace.ToggleEcuAsync();
        Assert.True(workspace.IsEcuConnected, workspace.Message);
        window.FindControl<TabControl>("Tabs")!.SelectedIndex = 4;
        Ui.Render();
        workspace.SelectedCharacteristic = workspace.Characteristics.First(c => c.Name == "MAP_TorqueLimit");
        await Ui.WaitFor(() => workspace.SelectedCharacteristic.Values != null, "the map");
        var original = workspace.SelectedCharacteristic.Values!.ToArray();
        Assert.False(await workspace.ChangeSelectedAsync([.. original.Select(v => v * .9)]));

        dialogs.Files.Enqueue(Path.Combine(folder, "first.cancal"));
        await workspace.SaveCalibrationAsync();
        await workspace.ToggleWritingAsync();
        Assert.False(workspace.IsWritingAllowed);
        dialogs.Answers.Enqueue(0);
        await workspace.ToggleWritingAsync();
        Assert.True(workspace.IsWritingAllowed);
        Assert.Equal(("Page 0", 2), (workspace.EcuPageText, workspace.EcuEvents.Count));
        dialogs.Answers.Enqueue(0);
        await workspace.SwitchPageAsync();
        Assert.Equal("Page 1", workspace.EcuPageText);
        dialogs.Answers.Enqueue(0);
        await workspace.SwitchPageAsync();
        Assert.Equal("Page 0", workspace.EcuPageText);
        dialogs.Answers.Enqueue(0);
        await workspace.StoreCalibrationAsync();
        Assert.Contains("stored", workspace.Message);
        Assert.Equal(original, workspace.SelectedCharacteristic.Values!);
        workspace.CellText = "+5";
        await window.FindControl<Views.CalibrateView>("Calibrate")!.SetAsync();
        Assert.Equal(original[0] + 5, workspace.SelectedCharacteristic.Values![0], 6);
        Assert.True(await workspace.ChangeSelectedAsync([.. original.Select(v => Math.Round(v * .9, 1))]), workspace.Message);
        await workspace.ToggleEcuMeasurementAsync();
        Assert.True(workspace.IsEcuMeasuring, workspace.Message);
        await Task.Delay(2500);
        Ui.Capture(window, "calibrate");
        Assert.NotEqual("", workspace.EcuMeasurements[0].ValueText);

        await workspace.UndoCalibrationAsync();
        await workspace.UndoCalibrationAsync();
        Assert.False(workspace.SelectedCharacteristic.IsChanged);
        await workspace.ChangeSelectedAsync([.. original.Select(_ => 7.0)]);
        dialogs.Files.Enqueue(Path.Combine(folder, "first.cancal"));
        dialogs.Answers.Enqueue(0);
        await workspace.LoadCalibrationAsync();
        Assert.False(workspace.SelectedCharacteristic.IsChanged, workspace.Message);
        await workspace.ToggleEcuAsync();
        Assert.False(workspace.IsEcuConnected);
        Assert.False(workspace.IsWritingAllowed);
    });

    [Fact]
    public Task Dark_theme_reaches_every_tab() => Ui.Run(async (window, _, _) =>
    {
        var application = Application.Current!;
        try
        {
            application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            AddSampleSignals(window.Workspace);
            await StartSimulation(window.Workspace);
            await Task.Delay(1200);
            var tabs = window.FindControl<TabControl>("Tabs")!;
            for (var i = 0; i < tabs.ItemCount; i++)
            {
                tabs.SelectedIndex = i;
                Ui.Capture(window, $"dark-{i}");
            }
        }
        finally { application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light; }
    });

    /// <summary>Runs only with an adapter, in mode 0x03, so nothing reaches a connected bus.</summary>
    [Fact]
    public Task Adapter_works_through_the_window() => Ui.Run(async (window, dialogs, folder) =>
    {
        if (Environment.GetEnvironmentVariable("CANACQ_HARDWARE_PORT") is not { Length: > 0 } port) return;
        var workspace = window.Workspace;
        workspace.AddDatabase(Ui.SamplePath);
        workspace.AddSignal("Torque_Command", "TorqueRequest");
        dialogs.Messages = d => [d.Messages.First(m => m.Name == "Torque_Command")];
        await workspace.AddTransmitFromDatabaseAsync();
        var row = workspace.TransmitRows[0];
        row.Signals[0].Kind = row.Signals[0].Kinds.First(k => k.Value == WaveformKind.Sine);
        row.Active = true;
        await StartSimulation(workspace, port, CanMode.LoopbackSilent);
        workspace.TransmitEnabled = true;
        await Task.Delay(3000);
        workspace.TransmitEnabled = false;
        await Task.Delay(200);
        workspace.Tick(force: true);
        Ui.Capture(window, "adapter");
        workspace.Stop();
        workspace.Tick(force: true);
        var messages = workspace.Data!.Statistics.Snapshot(0).Messages;
        Assert.InRange(messages.Single(m => m.Last.IsTransmitted).Count, 250, 330);
        Assert.Equal(messages.Single(m => m.Last.IsTransmitted).Count, messages.Single(m => !m.Last.IsTransmitted).Count);
        Assert.False(workspace.HasLoss);
        Assert.False(workspace.MessageIsError, workspace.Message);
    });

    [Fact]
    public Task Panes_can_be_detached_and_brought_back() => Ui.Run(async (window, _, _) =>
    {
        await StartSimulation(window.Workspace);
        var trace = window.FindControl<Controls.TraceView>("TraceTable")!;
        var button = window.GetVisualDescendants().OfType<Controls.DetachButton>().First(b => b.Title == "Trace");
        var click = typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        click.Invoke(button, null);
        await Task.Delay(300);
        var own = Assert.IsType<Window>(TopLevel.GetTopLevel(trace));
        Assert.NotSame(window, own);
        window.Workspace.Tick(force: true);
        Ui.Save(own, "detached");
        Assert.True(trace.Following);
        own.Close();
        Assert.Same(window, TopLevel.GetTopLevel(trace));
        Ui.Capture(window, "attached");
    });

    [Fact]
    public Task Dialog_windows_open_and_check_input() => Ui.Run((window, _, _) =>
    {
        window.Workspace.AddDatabase(Ui.SamplePath);
        var databases = window.Workspace.Databases;
        foreach (var dialog in new Window[]
        {
            new Views.FormulaWindow(databases), new Views.TriggerWindow([], databases), new Views.PanelElementWindow(databases),
            new Views.PickerWindow("Add signals", [new Views.PickerEntry("A", "b", "", 1)]),
        })
        {
            dialog.Show();
            Ui.Render();
            Ui.Save(dialog, dialog.GetType().Name);
            dialog.Close();
        }
        var row = new TriggerRowViewModel(new TriggerDefinition { Text = "MotorTorque > 5" }, databases);
        Assert.True(row.IsValid);
        row.Text = "MotorTorque >";
        Assert.False(row.IsValid);
        return Task.CompletedTask;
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

    [Fact]
    public Task Missing_frames_and_wrong_checksums_are_shown_and_reported() => Ui.Run(async (window, dialogs, folder) =>
    {
        var workspace = window.Workspace;
        Assert.Equal("not checked", workspace.MissingText);
        workspace.AddDatabase(Ui.SamplePath);
        var path = Path.Combine(folder, "lossy.asc");
        using (var writer = RecordingFormat.ForFile(path).CreateWriter(path, DateTime.Now))
            writer.Write([.. Enumerable.Range(0, 20_000).Select(i => (Number: i, Frame: CanAcq.Core.Device.DemoTraffic.Generate(i, i / 2700.0) with { TimeNs = (long)(i / 2700.0 * 1e9) }))
                .Where(f => f.Number != 5401)
                .Select(f => f.Number == 8101 ? f.Frame with { Data = f.Frame.Data ^ 1 } : f.Frame)]);
        await workspace.OpenRecordingAsync(path);
        await Ui.WaitFor(() => { workspace.Tick(force: true); return workspace.Data!.Integrity is { Backlog: 0 }; }, "the counter check");
        workspace.Tick(force: true);
        Assert.Equal("AliveCounter", workspace.Integrity.Counter);
        Assert.Equal("1", workspace.MissingText);
        Assert.Equal("not checked", workspace.ChecksumText);

        dialogs.Integrity = new() { Counter = "AliveCounter", Checksum = "Checksum", Method = CanAcq.Core.Analysis.ChecksumMethod.Xor };
        await workspace.EditIntegrityAsync();
        await Ui.WaitFor(() => { workspace.Tick(force: true); return workspace.ChecksumText == "1"; }, "the checksum check");
        Assert.Equal("1", workspace.MissingText);
        Ui.Capture(window, "integrity");

        var report = Path.Combine(folder, "report.html");
        dialogs.Files.Enqueue(report);
        await workspace.SaveReportAsync();
        Assert.False(workspace.MessageIsError, workspace.Message);
        Assert.Contains("Missing frames", File.ReadAllText(report));

        var project = Path.Combine(folder, "test.canacq");
        workspace.ToProject().Save(project);
        workspace.SetIntegrity(null);
        workspace.OpenProject(project);
        Assert.Equal(dialogs.Integrity, workspace.Integrity);
    });

    [Fact]
    public Task Counter_dialog_offers_the_signals_of_the_database() => Ui.Run(async (window, _, _) =>
    {
        window.Workspace.AddDatabase(Ui.SamplePath);
        var dialog = new Views.IntegrityWindow(window.Workspace.Integrity, window.Workspace.Databases);
        dialog.Show();
        Ui.Render();
        Ui.Save(dialog, "integrity-dialog");
        Assert.Equal("AliveCounter (7 messages)", dialog.FindControl<ComboBox>("CounterBox")!.SelectedItem!.ToString());
        Assert.False(dialog.FindControl<TextBox>("StartBox")!.IsEnabled);
        dialog.FindControl<ComboBox>("ChecksumBox")!.SelectedIndex = 1;
        dialog.FindControl<TextBox>("StartBox")!.Text = "5G";
        Ui.Render();
        Assert.False(dialog.FindControl<Button>("Accept")!.IsEnabled);
        dialog.FindControl<TextBox>("StartBox")!.Text = "55";
        Ui.Render();
        Assert.True(dialog.FindControl<Button>("Accept")!.IsEnabled);
        dialog.Close();
        await Task.CompletedTask;
    });
}
