using System.Collections.ObjectModel;
using System.Globalization;
using CanAcq.App.Services;
using CanAcq.Core.Analysis;
using CanAcq.Core.Calibration;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;
using CanAcq.Core.Diagnostics;
using CanAcq.Core.Projects;
using CanAcq.Core.Protocol;
using CanAcq.Core.Recording;
using CanAcq.Core.Storage;
using CanAcq.Core.Transmit;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CanAcq.App.ViewModels;

public sealed record PortChoice(string Name, string Label, double SimulatedRate = 0)
{
    public bool IsSimulated => SimulatedRate > 0;
    public override string ToString() => Label;
}

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>State and commands of the main window. All members are used from the UI thread.</summary>
public sealed partial class WorkspaceViewModel : ObservableObject, IDisposable
{
    private static readonly PortChoice[] Simulations =
    [
        new("sim", "Simulation, typical load", DemoTraffic.TypicalRate),
        new("sim-full", "Simulation, 21,000 frames/s", 21_000),
        new("sim-obd", "Simulation, vehicle with running engine", 400),
        new("sim-obd-off", "Simulation, vehicle with ignition only", 400),
        new("sim-xcp", "Simulation, ECU with XCP", 400),
    ];

    private readonly IDialogs _dialogs;
    private readonly string _sessionFolder;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private Measurement? _measurement;
    private TransmitScheduler? _scheduler;
    private FrameFollower? _recorder;
    private int _tick;
    private int _idleTicks;
    private bool _saved = true;

    public WorkspaceViewModel(IDialogs dialogs, string? sessionFolder = null)
    {
        _dialogs = dialogs;
        _sessionFolder = sessionFolder ?? Dataset.DefaultFolder;
        RefreshPorts();
        InterruptedSessions = Dataset.FindInterrupted(_sessionFolder);
    }

    // Connection

    public ObservableCollection<PortChoice> Ports { get; } = [];
    public IReadOnlyList<int> BaudRates => SerialLink.SupportedBaudRates;
    public IReadOnlyList<Choice<CanBitRate>> BitRates { get; } =
        [.. CanBitRates.All.Select(r => new Choice<CanBitRate>(r, $"{r.BitsPerSecond() / 1000} kbit/s"))];
    public IReadOnlyList<Choice<CanMode>> Modes { get; } =
    [
        new(CanMode.Silent, "Silent: listen only"), new(CanMode.Normal, "Normal: listen and transmit"),
        new(CanMode.Loopback, "Loopback: self-test, drives the bus"), new(CanMode.LoopbackSilent, "Loopback + silent: isolated self-test"),
    ];

    [ObservableProperty] private PortChoice? _selectedPort;
    [ObservableProperty] private int _baudRate = SerialLink.DefaultBaudRate;
    [ObservableProperty] private Choice<CanBitRate>? _selectedBitRate;
    [ObservableProperty] private Choice<CanMode>? _selectedMode;
    [ObservableProperty] private bool _extendedOnly;
    [ObservableProperty] private bool _autoRetransmit = true;
    [ObservableProperty] private string _filterIdText = "0";
    [ObservableProperty] private string _filterMaskText = "0";

    // State

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped), nameof(CanTransmit), nameof(TransmitHint))]
    private bool _isRunning;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _busyProgress;
    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private bool _transmitEnabled;
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _recordingText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _messageIsError;
    [ObservableProperty] private string _title = "CANAcq Studio";
    [ObservableProperty] private string? _projectPath;
    [ObservableProperty] private IReadOnlyList<string> _interruptedSessions = [];

    public bool IsStopped => !IsRunning;
    public bool CanTransmit => _measurement is { IsRunning: true } m && m.Config.Mode != CanMode.Silent;
    public string TransmitHint => !IsRunning
        ? "Start a measurement in Normal mode to transmit."
        : CanTransmit ? "Allows sending frames to the adapter. On a busy bus the adapter misses some received frames around every frame it sends." : "Silent mode cannot transmit. Stop and choose Normal mode.";

    // Data

    public Dataset? Data { get; private set; }
    public DatabaseSet Databases { get; private set; } = DatabaseSet.Empty;
    public ObservableCollection<CanDatabase> LoadedDatabases { get; } = [];
    public TraceModel Trace { get; } = new();
    public PlotModel Plot { get; } = new();
    public ObservableCollection<WatchedSignalViewModel> Signals { get; } = [];
    public ObservableCollection<TransmitRowViewModel> TransmitRows { get; } = [];
    public BusSnapshot? Statistics { get; private set; }

    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private string _filterError = "";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _isChronological = true;

    // Status bar

    [ObservableProperty] private string _rateText = "0";
    [ObservableProperty] private string _loadText = "0%";
    [ObservableProperty] private string _bufferText = "0%";
    [ObservableProperty] private string _lostText = "0";
    [ObservableProperty] private string _damagedText = "0";
    [ObservableProperty] private string _framesText = "0";
    [ObservableProperty] private string _timeText = "0.0 s";
    [ObservableProperty] private bool _hasLoss;

    /// <summary>Raised at a fixed rate and after every change that affects the views.</summary>
    public event Action? Refreshed;

    /// <summary>Raised when data or databases were replaced.</summary>
    public event Action? ContentChanged;

    // Measurement

    [RelayCommand]
    public void RefreshPorts()
    {
        var selected = SelectedPort?.Name;
        Ports.Clear();
        foreach (var name in SerialLink.GetPortNames()) Ports.Add(new PortChoice(name, name));
        foreach (var simulation in Simulations) Ports.Add(simulation);
        SelectedPort = Ports.FirstOrDefault(p => p.Name == selected) ?? Ports[0];
        SelectedBitRate ??= BitRates.First(b => b.Value == CanBitRate.Kbps500);
        SelectedMode ??= Modes[0];
    }

    [RelayCommand]
    public async Task StartStopAsync()
    {
        if (IsRunning) Stop();
        else await StartAsync();
    }

    public async Task StartAsync()
    {
        if (IsRunning || IsBusy) return;
        ClearMessage();
        if (!TryCreateConfig(out var config)) return;
        if (!await ConfirmDiscardAsync()) return;

        var port = SelectedPort!;
        IByteLink link = !port.IsSimulated ? new SerialLink(port.Name, BaudRate)
            : port.Name.StartsWith("sim-obd", StringComparison.Ordinal) ? CreateObdSimulation(port.SimulatedRate, engineRunning: port.Name == "sim-obd")
            : port.Name == "sim-xcp" ? CreateXcpSimulation(port.SimulatedRate)
            : DemoTraffic.CreateLink(port.SimulatedRate);
        var bitsPerSecond = config.BitRate.BitsPerSecond();
        var echoes = config.Mode is CanMode.Loopback or CanMode.LoopbackSilent;
        Dataset? data = null;
        try
        {
            data = Dataset.Create(_sessionFolder, port.Label, bitsPerSecond, DateTime.Now, sentFramesUseBus: !echoes);
            var measurement = new Measurement(link, config, data.Frames);
            measurement.Stopped += reason => Post(() => OnMeasurementStopped(measurement, reason));
            measurement.Start();
            _measurement = measurement;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            link.Dispose();
            data?.Dispose();
            ShowError(e is UnauthorizedAccessException && !port.IsSimulated
                ? $"{port.Name} is in use by another program. Close it and try again."
                : $"The measurement could not start: {e.Message}");
            return;
        }

        ReplaceData(data);
        _saved = false;
        _scheduler = new TransmitScheduler(_measurement);
        UpdateScheduler();
        _scheduler.Start();
        IsRunning = true;
        RestartReplies();
        if (IsRecording) IsRecording = false;
        if (port.IsSimulated && LoadedDatabases.Count == 0)
            ShowInfo("Simulated traffic. Load samples/EV_sample.dbc to decode it.");
    }

    private static SimulatedLink CreateObdSimulation(double rate, bool engineRunning)
    {
        SimulatedUnit[] units = [new SimulatedEcu { EngineRunning = engineRunning }, .. SimulatedUdsUnit.Vehicle()];
        return new SimulatedLink(i => DemoTraffic.Generate(i, i / rate), rate) { Respond = frame => units.SelectMany(u => u.Receive(frame)) };
    }

    private static SimulatedLink CreateXcpSimulation(double rate)
    {
        var slave = new SimulatedXcpSlave();
        return new SimulatedLink(i => DemoTraffic.Generate(i, i / rate), rate) { Respond = slave.Receive, Poll = slave.Poll };
    }

    public void Stop()
    {
        if (_measurement is not { } measurement) return;
        measurement.Stop();
        FinishMeasurement(measurement);
    }

    private void OnMeasurementStopped(Measurement measurement, Exception? reason)
    {
        if (measurement != _measurement) return;
        FinishMeasurement(measurement);
        if (reason != null)
            ShowError($"The measurement stopped unexpectedly: {reason.Message} The data received so far is kept.");
    }

    private void FinishMeasurement(Measurement measurement)
    {
        (_lastHealth, _lastLinkProblems) = (measurement.Health, measurement.LinkProblems);
        _measurement = null;
        TransmitEnabled = false;
        StopReplay();
        StopScript();
        StopReplies();
        DisconnectVehicle();
        DropEcu();
        IsRunning = false;
        // Only now is the last frame stored, so the recording is complete.
        StopRecording();
        _scheduler?.Dispose();
        _scheduler = null;
        measurement.Dispose();
        if (Data?.Frames.Count == 0) _saved = true;
        Tick(force: true);
    }

    private bool TryCreateConfig(out AdapterConfig config)
    {
        config = new AdapterConfig();
        if (SelectedPort == null || SelectedBitRate == null || SelectedMode == null)
        {
            ShowError("Choose a port, a bit rate, and a mode.");
            return false;
        }
        if (!TryParseHex(FilterIdText, out var id) || !TryParseHex(FilterMaskText, out var mask))
        {
            ShowError("The adapter filter and mask must be hexadecimal numbers up to 1FFFFFFF.");
            return false;
        }
        config = new AdapterConfig
        {
            BitRate = SelectedBitRate.Value, Mode = SelectedMode.Value, ExtendedFrames = ExtendedOnly,
            AutoRetransmit = AutoRetransmit, FilterId = id, FilterMask = mask,
        };
        return true;

        static bool TryParseHex(string text, out uint value) =>
            uint.TryParse(text.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            && value <= Core.CanFrame.MaxExtendedId;
    }

    // Transmit

    partial void OnTransmitEnabledChanged(bool value)
    {
        if (_measurement == null || !CanTransmit)
        {
            if (value) TransmitEnabled = false;
            return;
        }
        _measurement.TransmitEnabled = value;
    }

    [RelayCommand]
    public void AddTransmitRow() => AddRow(new TransmitRowViewModel(new TransmitEntry { Id = "100", Data = "00 00 00 00 00 00 00 00", PeriodMs = 100 }));

    [RelayCommand]
    public async Task AddTransmitFromDatabaseAsync()
    {
        if (!RequireDatabase()) return;
        foreach (var message in await _dialogs.PickMessagesAsync(Databases)) AddRow(TransmitRowViewModel.FromMessage(message));
    }

    [RelayCommand]
    public void RemoveTransmitRow(TransmitRowViewModel row)
    {
        TransmitRows.Remove(row);
        UpdateScheduler();
    }

    [RelayCommand]
    public void SendOnce(TransmitRowViewModel row)
    {
        if (!TransmitEnabled) ShowInfo("Transmitting is off. " + (CanTransmit ? "Turn on Transmit first." : TransmitHint));
        else if (!row.IsValid) ShowError(row.Error);
        else _scheduler?.SendOnce(row.Item);
    }

    private void AddRow(TransmitRowViewModel row)
    {
        row.Bind(Databases);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TransmitRowViewModel.IdText) or nameof(TransmitRowViewModel.Extended)) row.Bind(Databases);
        };
        TransmitRows.Add(row);
        SelectedTransmitRow ??= row;
        UpdateScheduler();
    }

    private void UpdateScheduler() => _scheduler?.SetItems(TransmitRows.Select(r => r.Item));

    // Recording

    [RelayCommand]
    public async Task ToggleRecordingAsync()
    {
        if (IsRecording)
        {
            StopRecording();
            return;
        }
        if (Data == null || !IsRunning)
        {
            ShowInfo("Start a measurement first. A stopped measurement can be saved from the File menu.");
            return;
        }
        await StartRecordingAsync("Record to", (data, writer) => new Recorder(data.Frames, writer));
    }

    /// <summary>Starts a recorder at the beginning of the measurement, so nothing before the click is missing.</summary>
    private async Task StartRecordingAsync(string title, Func<Dataset, IRecordingWriter, FrameFollower> create)
    {
        var data = Data!;
        var path = await _dialogs.SaveFileAsync(title, SuggestName(RecordingFormat.All[0].Extension), FileKind.Recordings);
        if (path == null || data != Data || !IsRunning || IsRecording) return;
        try
        {
            _recorder = create(data, CreateWriter(path, data));
            _recorder.Start();
            RecordingText = Path.GetFileName(path);
            IsRecording = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError($"The recording could not start: {e.Message}");
        }
    }

    private static IRecordingWriter CreateWriter(string path, Dataset data) =>
        RecordingFormat.ForFile(path).CreateWriter(path, data.StartedAt ?? DateTime.Now);

    private void StopRecording()
    {
        if (_recorder is not { } recorder) return;
        _recorder = null;
        recorder.Complete();
        var failure = recorder.Failure;
        try { recorder.Dispose(); }
        catch (IOException e) { failure ??= e; }
        IsRecording = false;
        if (failure != null) ShowError($"The recording is incomplete: {failure.Message}");
        else if (recorder is TriggeredRecorder triggered)
        {
            TriggerEvents = triggered.Events;
            ShowInfo($"{TriggerEvents.Count:N0} trigger events, {triggered.RecordedFrames:N0} frames recorded to {RecordingText}.");
        }
        else
        {
            // Recording may stop before the measurement does; then later frames are only in the session.
            _saved = !IsRunning;
            ShowInfo($"Recorded {recorder.Position:N0} frames to {RecordingText}.");
        }
    }

    // Files

    [RelayCommand]
    public async Task OpenRecordingAsync()
    {
        var files = await _dialogs.OpenFilesAsync("Open recording", false, FileKind.AnyRecording);
        if (files.Count > 0) await OpenRecordingAsync(files[0]);
    }

    public async Task OpenRecordingAsync(string path)
    {
        if (IsRunning)
        {
            ShowInfo("Stop the measurement before opening a recording.");
            return;
        }
        if (!await ConfirmDiscardAsync()) return;
        ClearMessage();
        var bits = SelectedBitRate?.Value.BitsPerSecond() ?? 500_000;
        Dataset? data = null;
        await RunBusyAsync($"Opening {Path.GetFileName(path)}", async progress =>
        {
            data = Dataset.Create(_sessionFolder, Path.GetFileName(path), bits, null);
            var info = await Task.Run(() => RecordingFormat.ForFile(path).Read(path, data.Frames, progress, default));
            data.Describe(Path.GetFileName(path), info.StartedAt);
            ReplaceData(data);
            _saved = true;
            Plot.Advance(LastTime());
            Plot.Fit();
            if (info.SkippedEntries > 0)
                ShowInfo($"{info.SkippedEntries:N0} entries were skipped because they are not classic CAN frames or are damaged.");
            data = null;
        });
        data?.Dispose();
        Tick(force: true);
    }

    [RelayCommand]
    public Task SaveMeasurementAsync() => SaveAsync();

    private async Task<bool> SaveAsync()
    {
        if (Data is not { Frames.Count: > 0 } data)
        {
            ShowInfo("There is nothing to save yet.");
            return false;
        }
        var path = await _dialogs.SaveFileAsync("Save measurement", SuggestName(RecordingFormat.All[0].Extension), FileKind.Recordings);
        if (path == null) return false;
        var saved = false;
        var stopped = !IsRunning;
        await RunBusyAsync($"Saving {Path.GetFileName(path)}", async _ =>
        {
            await Task.Run(() =>
            {
                using var recorder = new Recorder(data.Frames, CreateWriter(path, data));
                recorder.Start();
                recorder.WaitUntilCaughtUp(Timeout.InfiniteTimeSpan);
                if (recorder.Failure is { } failure) throw new IOException(failure.Message, failure);
            });
            saved = true;
            if (stopped) _saved = true;
            ShowInfo($"Saved to {Path.GetFileName(path)}.");
        });
        return saved;
    }

    [RelayCommand]
    public async Task ExportFramesAsync()
    {
        if (Data is not { Frames.Count: > 0 } data)
        {
            ShowInfo("There is nothing to export yet.");
            return;
        }
        var path = await _dialogs.SaveFileAsync("Export frames", SuggestName(".csv"), FileKind.Csv);
        if (path == null) return;
        var databases = Databases;
        await RunBusyAsync("Exporting frames", async _ =>
        {
            await Task.Run(() => CsvExport.WriteFrames(path, data.Frames, databases));
            ShowInfo($"Exported to {Path.GetFileName(path)}.");
        });
    }

    [RelayCommand]
    public async Task ExportSignalsAsync()
    {
        var signals = Signals.Where(s => s.Signal != null).Select(s => (s.Message!, s.Signal!)).ToList();
        if (Data is not { Frames.Count: > 0 } data || signals.Count == 0)
        {
            ShowInfo("Add signals and record or open data first.");
            return;
        }
        var path = await _dialogs.SaveFileAsync("Export signals", SuggestName("-signals.csv"), FileKind.Csv);
        if (path == null) return;
        await RunBusyAsync("Exporting signals", async _ =>
        {
            await Task.Run(() => CsvExport.WriteSignals(path, data.Frames, signals));
            ShowInfo($"Exported to {Path.GetFileName(path)}.");
        });
    }

    [RelayCommand]
    public async Task RecoverAsync()
    {
        if (InterruptedSessions.Count == 0 || IsRunning || IsBusy || !await ConfirmDiscardAsync()) return;
        var path = InterruptedSessions[0];
        InterruptedSessions = [.. InterruptedSessions.Skip(1)];
        try
        {
            ReplaceData(Dataset.Recover(path));
            _saved = false;
            Plot.Advance(LastTime());
            Plot.Fit();
            ShowInfo($"Recovered {Data!.Frames.Count:N0} frames. Save them to keep them.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError($"The session could not be recovered: {e.Message}");
        }
    }

    [RelayCommand]
    public async Task DiscardInterruptedAsync()
    {
        if (await _dialogs.AskAsync("Delete interrupted measurements", "The unsaved frames will be deleted for good.", "Delete", "Cancel") != 0) return;
        foreach (var path in InterruptedSessions)
        {
            try { Dataset.Discard(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError(e.Message); }
        }
        InterruptedSessions = [];
    }

    // Databases and signals

    [RelayCommand]
    public async Task AddDatabaseAsync()
    {
        foreach (var path in await _dialogs.OpenFilesAsync("Add database", true, FileKind.Dbc)) AddDatabase(path);
    }

    public bool AddDatabase(string path)
    {
        path = Path.GetFullPath(path);
        if (LoadedDatabases.Any(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase))) return true;
        try
        {
            var database = CanDatabase.Load(path);
            LoadedDatabases.Add(database);
            RebuildDatabases();
            var notes = database.Warnings.Concat(Databases.Conflicts).ToList();
            ShowInfo($"Loaded {database.Name}: {database.Messages.Count} messages, {database.Messages.Sum(m => m.Signals.Count)} signals."
                + (notes.Count > 0 ? $" {notes.Count} problems, first: {notes[0]}" : ""));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            ShowError($"{Path.GetFileName(path)} could not be loaded: {e.Message}");
            return false;
        }
    }

    [RelayCommand]
    public void RemoveDatabase(CanDatabase database)
    {
        LoadedDatabases.Remove(database);
        RebuildDatabases();
    }

    private void RebuildDatabases()
    {
        Databases = new DatabaseSet(LoadedDatabases);
        Trace.Databases = Databases;
        UpdateIntegrity();
        foreach (var signal in Signals) signal.Bind(Databases, Data);
        foreach (var row in TransmitRows) row.Bind(Databases);
        foreach (var element in PanelElements) element.Bind(Databases);
        ApplyFilter();
        ContentChanged?.Invoke();
        Tick(force: true);
    }

    [RelayCommand]
    public async Task AddSignalsAsync()
    {
        if (!RequireDatabase()) return;
        foreach (var (message, signal) in await _dialogs.PickSignalsAsync(Databases)) AddSignal(message.Name, signal.Name);
    }

    public void AddSignal(string message, string signal, bool plotted = true) =>
        AddSignal(new WatchedSignal { Message = message, Signal = signal, Plotted = plotted });

    public void AddSignal(WatchedSignal definition)
    {
        if (Signals.Any(s => s.Definition with { Plotted = true } == definition with { Plotted = true })) return;
        var color = Enumerable.Range(0, int.MaxValue).First(i => Signals.All(s => s.ColorIndex != i));
        var watched = new WatchedSignalViewModel(definition, color);
        watched.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(WatchedSignalViewModel.Plotted)) Refreshed?.Invoke(); };
        watched.Bind(Databases, Data);
        Signals.Add(watched);
        Refreshed?.Invoke();
    }

    [RelayCommand]
    public void RemoveSignal(WatchedSignalViewModel signal)
    {
        Signals.Remove(signal);
        signal.Unbind(Data);
        Refreshed?.Invoke();
    }

    private bool RequireDatabase()
    {
        if (Databases.Messages.Count > 0) return true;
        ShowInfo("Add a DBC database first.");
        return false;
    }

    // Trace

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnIsPausedChanged(bool value)
    {
        Trace.Paused = value;
        Refreshed?.Invoke();
    }

    partial void OnIsChronologicalChanged(bool value)
    {
        Trace.Mode = value ? TraceMode.Chronological : TraceMode.FixedPosition;
        Refreshed?.Invoke();
    }

    private void ApplyFilter()
    {
        if (!FrameFilter.TryParse(FilterText, Databases, out var filter, out var error))
        {
            // Keep the previous filter while the user is still typing.
            FilterError = error;
            return;
        }
        FilterError = "";
        if (filter.IsEmpty && Trace.Filter.IsEmpty) return;
        Trace.SetFilter(filter);
        Refreshed?.Invoke();
    }

    /// <summary>Finds the next frame matching the search text, wrapping around once.</summary>
    public async Task<long?> FindNextAsync(long afterRow)
    {
        if (string.IsNullOrWhiteSpace(SearchText) || Data == null) return null;
        if (!FrameFilter.TryParse(SearchText, Databases, out var filter, out var error))
        {
            ShowError(error);
            return null;
        }
        var row = await Trace.FindNextAsync(filter, afterRow);
        if (row == null) ShowInfo($"No frame matches '{SearchText}'.");
        return row;
    }

    // Project

    public ProjectFile ToProject() => new()
    {
        Connection = new ConnectionSettings
        {
            Port = SelectedPort?.Name ?? "", BaudRate = BaudRate, BitRate = SelectedBitRate?.Value ?? CanBitRate.Kbps500,
            Mode = SelectedMode?.Value ?? CanMode.Silent, ExtendedOnly = ExtendedOnly, AutoRetransmit = AutoRetransmit,
            FilterId = FilterIdText, FilterMask = FilterMaskText,
        },
        Databases = [.. LoadedDatabases.Select(d => d.Path)],
        Transmit = [.. TransmitRows.Select(r => r.ToEntry())],
        Signals = [.. Signals.Select(s => s.Definition with { Plotted = s.Plotted })],
        Triggers = Triggers,
        Replies = [.. ReplyRows.Select(r => r.ToEntry())],
        Panel = [.. PanelElements.Select(p => p.Definition)],
        Script = ScriptPath ?? "",
        EcuDescription = Ecu?.Path ?? "",
        TraceFilter = FilterText,
        Integrity = _integrity,
    };

    public void ApplyProject(ProjectFile project)
    {
        var connection = project.Connection;
        SelectedPort = Ports.FirstOrDefault(p => p.Name == connection.Port) ?? SelectedPort;
        BaudRate = BaudRates.Contains(connection.BaudRate) ? connection.BaudRate : SerialLink.DefaultBaudRate;
        SelectedBitRate = BitRates.FirstOrDefault(b => b.Value == connection.BitRate) ?? SelectedBitRate;
        SelectedMode = Modes.FirstOrDefault(m => m.Value == connection.Mode) ?? Modes[0];
        ExtendedOnly = connection.ExtendedOnly;
        AutoRetransmit = connection.AutoRetransmit;
        FilterIdText = connection.FilterId;
        FilterMaskText = connection.FilterMask;

        foreach (var signal in Signals.ToList()) RemoveSignal(signal);
        _integrity = project.Integrity;
        LoadedDatabases.Clear();
        RebuildDatabases();
        ClearMessage();
        var missing = project.Databases.Where(path => !AddDatabase(path)).ToList();
        foreach (var signal in project.Signals) AddSignal(signal);
        Triggers = project.Triggers;
        TransmitRows.Clear();
        foreach (var entry in project.Transmit) AddRow(new TransmitRowViewModel(entry));
        UpdateScheduler();
        ApplyAutomation(project);
        if (project.EcuDescription.Length > 0) LoadEcuDescription(project.EcuDescription);
        FilterText = project.TraceFilter;
        if (missing.Count > 0) ShowError($"Databases not found: {string.Join(", ", missing.Select(Path.GetFileName))}");
    }

    [RelayCommand]
    public async Task OpenProjectAsync()
    {
        var files = await _dialogs.OpenFilesAsync("Open project", false, FileKind.Project);
        if (files.Count > 0) OpenProject(files[0]);
    }

    public void OpenProject(string path)
    {
        if (IsRunning)
        {
            ShowInfo("Stop the measurement before opening a project.");
            return;
        }
        try
        {
            ApplyProject(ProjectFile.Load(path));
            SetProjectPath(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError($"The project could not be opened: {e.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveProjectAsync()
    {
        if (ProjectPath == null) await SaveProjectAsAsync();
        else SaveProject(ProjectPath);
    }

    [RelayCommand]
    public async Task SaveProjectAsAsync()
    {
        if (await _dialogs.SaveFileAsync("Save project", "project" + ProjectFile.Extension, FileKind.Project) is { } path) SaveProject(path);
    }

    private void SaveProject(string path)
    {
        try
        {
            ToProject().Save(path);
            SetProjectPath(path);
            ShowInfo($"Saved {Path.GetFileName(path)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError($"The project could not be saved: {e.Message}");
        }
    }

    private void SetProjectPath(string path)
    {
        ProjectPath = path;
        Title = $"{Path.GetFileNameWithoutExtension(path)} - CANAcq Studio";
    }

    // Refresh

    /// <summary>Called by the view at a fixed rate. The cost does not depend on the bus load.</summary>
    public void Tick(bool force = false)
    {
        _tick++;
        if (force || IsRunning || HasBacklog()) _idleTicks = 0;
        else if (++_idleTicks > 8) return;
        Trace.Refresh();
        Plot.Advance(IsRunning && _measurement != null ? _measurement.ElapsedNs : LastTime());
        if (_tick % 4 == 0 || force) RefreshNumbers();
        Refreshed?.Invoke();
    }

    /// <summary>True while background work still catches up with stored frames.</summary>
    private bool HasBacklog() => Data is { } data
        && (data.Statistics.Backlog > 0 || data.FilterIndex?.Backlog > 0 || data.Integrity?.Backlog > 0 || Signals.Any(s => s.Sampler?.Backlog > 0));

    private void RefreshNumbers()
    {
        var now = _measurement?.ElapsedNs ?? LastTime();
        Statistics = Data?.Statistics.Snapshot(now);
        RateText = (Statistics?.FramesPerSecond ?? 0).ToString("N0", CultureInfo.InvariantCulture);
        LoadText = (Statistics?.BusLoad ?? 0).ToString("P0", CultureInfo.InvariantCulture).Replace(" ", "");
        FramesText = (Data?.Frames.Count ?? 0).ToString("N0", CultureInfo.InvariantCulture);
        TimeText = (now / 1e9).ToString("F1", CultureInfo.InvariantCulture) + " s";
        if (_measurement is { } measurement)
        {
            var health = measurement.Health;
            BufferText = health.BufferLevel.ToString("P0", CultureInfo.InvariantCulture).Replace(" ", "");
            LostText = health.Overruns.ToString("N0", CultureInfo.InvariantCulture);
            DamagedText = health.DamagedPackets.ToString("N0", CultureInfo.InvariantCulture);
            HasLoss = health.Overruns > 0 || health.DamagedPackets > 0;
            if (TransmitEnabled && !measurement.TransmitEnabled) TransmitEnabled = false;
            if (_scheduler?.Failure is { } failure) ShowError($"Transmitting stopped: {failure.Message}");
        }
        RefreshIntegrity();
        if (_recorder?.Failure is not null) StopRecording();
        if (_recorder is TriggeredRecorder triggered) TriggerEvents = triggered.Events;
        RefreshReplay();
        RefreshAutomation();
        RefreshDiagnostics();
        RefreshCalibration();
        foreach (var signal in Signals) signal.Refresh();
        foreach (var row in TransmitRows) row.Refresh();
    }

    // Helpers

    /// <summary>Records an error nobody handled and tells the user, without stopping anything.</summary>
    public void ReportUnexpected(Exception error)
    {
        var log = Path.Combine(Path.GetDirectoryName(Dataset.DefaultFolder)!, "errors.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            if (new FileInfo(log) is { Exists: true, Length: > 1_000_000 }) File.Delete(log);
            File.AppendAllText(log, $"{DateTime.Now:O}\n{error}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The message below still appears. */ }
        ShowError($"An unexpected error occurred: {error.Message} Details are in {log}. A running measurement continues.");
    }

    [RelayCommand]
    public void ClearMessage() => Message = "";

    /// <summary>Asks before unsaved frames are lost. Returns false to cancel.</summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (_saved || Data is not { Frames.Count: > 0 } data) return true;
        var answer = await _dialogs.AskAsync("Unsaved measurement",
            $"The current measurement holds {data.Frames.Count.ToString("N0", CultureInfo.InvariantCulture)} frames that are not saved.",
            "Save", "Discard", "Cancel");
        return answer switch { 0 => await SaveAsync(), 1 => true, _ => false };
    }

    public void Dispose()
    {
        Stop();
        CloseComparison();
        Trace.Data = null;
        Data?.Dispose();
        Data = null;
    }

    private void ReplaceData(Dataset data)
    {
        var old = Data;
        Data = data;
        Trace.Data = data;
        (_lastHealth, _lastLinkProblems) = (null, []);
        UpdateIntegrity();
        IsPaused = false;
        TriggerEvents = [];
        Plot.Reset();
        foreach (var signal in Signals) signal.Bind(Databases, data);
        old?.Dispose();
        ContentChanged?.Invoke();
        Tick(force: true);
    }

    private long LastTime()
    {
        if (Data is not { Frames.Count: > 0 } data) return 0;
        return data.Frames[data.Frames.Count - 1].TimeNs;
    }

    private string SuggestName(string suffix) =>
        "measurement-" + (Data?.StartedAt ?? DateTime.Now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + suffix;

    private async Task RunBusyAsync(string text, Func<IProgress<double>, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyText = text;
        BusyProgress = 0;
        try { await work(new Progress<double>(p => BusyProgress = p)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException)
        {
            ShowError($"{text} failed: {e.Message}");
        }
        finally { IsBusy = false; }
    }

    private void ShowInfo(string text) => (MessageIsError, Message) = (false, text);
    private void ShowError(string text) => (MessageIsError, Message) = (true, text);

    private void Post(Action action)
    {
        if (_context != null) _context.Post(_ => action(), null);
        else action();
    }
}
