using System.Collections.ObjectModel;
using System.Globalization;
using CanAcq.App.Services;
using CanAcq.Core.Analysis;
using CanAcq.Core.Calibration;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CanAcq.App.ViewModels;

/// <summary>A value of the ECU that can be measured.</summary>
public sealed partial class EcuMeasurementViewModel(A2lMeasurement definition, int colorIndex) : ObservableObject, IPlotLane
{
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _valueText = "";

    public A2lMeasurement Definition { get; } = definition;
    public string SignalName => Definition.Name;
    public string Unit => Definition.Conversion.Unit;
    public string ToolTip => $"{Definition.Comment}\nAddress 0x{Definition.Address:X}";
    public int ColorIndex { get; } = colorIndex;
    public SignalSeries? Series { get; set; } = new();
    public bool IsStepped => Definition.Conversion.Names.Count > 0;
    public bool IsAvailable => true;
    public string Problem => "";
    public string Format(double physical) => Definition.Conversion.Format(physical);
    public string FormatNumber(double value) => value.ToString("F" + Definition.Conversion.Decimals, CultureInfo.InvariantCulture);
    public void Refresh() => ValueText = Series?.Last is { } last ? Format(last.Value) : "";
}

/// <summary>A parameter, curve, or map with the values in the ECU and those found when it was first read.</summary>
public sealed partial class CharacteristicViewModel(A2lCharacteristic definition) : ObservableObject
{
    [ObservableProperty] private string _state = "";

    public A2lCharacteristic Definition { get; } = definition;
    public string Name => Definition.Name;
    public string Kind => Definition.Shape switch { A2lShape.Value => "Value", A2lShape.Curve => $"Curve {Definition.Columns}", _ => $"Map {Definition.Columns}x{Definition.Rows}" };
    public string ToolTip => $"{Definition.Comment}\nLimits {Definition.Low} to {Definition.High} {Definition.Conversion.Unit}";
    public double[]? Values { get; private set; }
    public double[]? Reference { get; private set; }
    public IReadOnlyList<double[]> Axes { get; private set; } = [];
    public Stack<double[]> Undo { get; } = [];
    public bool IsChanged => Values != null && Reference != null && Values.Zip(Reference).Any(p => Math.Abs(p.First - p.Second) > 1e-9);

    public void Show(CharacteristicValues read)
    {
        (Values, Axes) = (read.Values, read.Axes);
        Reference ??= [.. read.Values];
        UpdateState();
    }

    public void SetValues(double[] values)
    {
        Values = values;
        UpdateState();
    }

    public void Forget()
    {
        (Values, Reference, Axes) = (null, null, []);
        Undo.Clear();
        UpdateState();
    }

    private void UpdateState() => State = Values == null ? "" : IsChanged ? "changed" : "read";
}

/// <summary>Measuring and calibrating an ECU over XCP.</summary>
public sealed partial class WorkspaceViewModel
{
    private XcpMaster? _xcp;
    private CharacteristicAccess? _access;
    private bool _softwareDiffers;

    [ObservableProperty] private A2lFile? _ecu;
    [ObservableProperty] private string _ecuInformation = "Open the A2L description of your ECU.";
    [ObservableProperty] private bool _isEcuConnected;
    [ObservableProperty] private bool _isEcuBusy;
    [ObservableProperty] private bool _isEcuMeasuring;
    [ObservableProperty] private bool _isWritingAllowed;
    [ObservableProperty] private string _objectFilter = "";
    [ObservableProperty] private CharacteristicViewModel? _selectedCharacteristic;
    [ObservableProperty] private string _cellText = "";
    [ObservableProperty] private bool _isEcuLocked;
    [ObservableProperty] private bool _hasEcuPages;
    [ObservableProperty] private string _ecuPageText = "";
    [ObservableProperty] private IReadOnlyList<XcpEvent> _ecuEvents = [];
    [ObservableProperty] private XcpEvent? _selectedEcuEvent;

    public IReadOnlyList<CharacteristicViewModel> Characteristics { get; private set; } = [];
    public IReadOnlyList<EcuMeasurementViewModel> EcuMeasurements { get; private set; } = [];
    public ObservableCollection<CharacteristicViewModel> VisibleCharacteristics { get; } = [];
    public PlotModel EcuPlot { get; } = new();

    /// <summary>Raised when the shown parameter or its values changed.</summary>
    public event Action? CalibrationChanged;

    partial void OnObjectFilterChanged(string value) => FilterObjects();

    [RelayCommand]
    public async Task OpenEcuDescriptionAsync()
    {
        if (IsEcuConnected)
        {
            ShowInfo("Disconnect from the ECU first.");
            return;
        }
        var files = await _dialogs.OpenFilesAsync("Open ECU description", false, FileKind.A2l);
        if (files.Count > 0) LoadEcuDescription(files[0]);
    }

    public bool LoadEcuDescription(string path)
    {
        try { Ecu = A2lReader.Load(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError($"{Path.GetFileName(path)} could not be read: {e.Message}");
            return false;
        }
        Characteristics = [.. Ecu.Characteristics.Select(c => new CharacteristicViewModel(c))];
        EcuMeasurements = [.. Ecu.Measurements.Select((m, i) => new EcuMeasurementViewModel(m, i) { IsSelected = i < 4 })];
        OnPropertyChanged(nameof(EcuMeasurements));
        SelectedCharacteristic = null;
        FilterObjects();
        EcuInformation = $"{Ecu.Module}: {Characteristics.Count} parameters, {EcuMeasurements.Count} measurements"
            + (Ecu.Xcp is { } xcp ? $", XCP {xcp.MasterId:X}/{xcp.SlaveId:X}" : ", no XCP on CAN settings");
        ShowInfo(Ecu.Warnings.Count > 0 ? $"{Ecu.Warnings.Count} objects or settings need attention, first: {Ecu.Warnings[0]}" : $"Loaded {Path.GetFileName(path)}.");
        return true;
    }

    private void FilterObjects()
    {
        VisibleCharacteristics.Clear();
        foreach (var c in Characteristics.Where(c => c.Name.Contains(ObjectFilter.Trim(), StringComparison.OrdinalIgnoreCase))) VisibleCharacteristics.Add(c);
    }

    [RelayCommand]
    public async Task ToggleEcuAsync()
    {
        if (IsEcuConnected)
        {
            var master = _xcp;
            await RunEcuAsync(() => { master?.Disconnect(); return true; });
            DropEcu();
            return;
        }
        if (Ecu?.Xcp is not { } settings)
        {
            ShowInfo(Ecu == null ? "Open an A2L file first." : "The A2L file does not describe XCP on CAN.");
            return;
        }
        if (_measurement is not { IsRunning: true } measurement || !TransmitEnabled)
        {
            ShowInfo("XCP sends commands to the ECU. " + (!CanTransmit ? TransmitHint : "Turn on Transmit first."));
            return;
        }
        var xcp = _xcp = new XcpMaster(measurement, settings.MasterId, settings.SlaveId, settings.Extended);
        xcp.Start();
        var description = Ecu;
        var (slave, matches, events, segments) = await RunEcuAsync(() =>
        {
            var slave = xcp.Connect();
            bool? matches = null;
            // Some ECUs do not let the identification be read; that is no reason not to connect.
            try { matches = xcp.MatchesSoftware(description); }
            catch (XcpException e) when (!e.IsTimeout) { }
            return ((XcpSlaveInformation?)slave, matches, xcp.ReadEvents(), xcp.ReadSegmentCount());
        });
        if (xcp != _xcp) return;
        if (slave == null)
        {
            DropEcu();
            return;
        }
        _access = new CharacteristicAccess(xcp);
        IsEcuConnected = true;
        IsEcuLocked = slave.IsCalibrationLocked || slave.IsDaqLocked;
        _softwareDiffers = matches == false;
        (EcuEvents, SelectedEcuEvent) = (events!, events!.FirstOrDefault());
        HasEcuPages = segments > 0;
        if (HasEcuPages) await ShowPageAsync(xcp);
        if (_softwareDiffers)
            ShowError($"The ECU runs other software than the A2L file describes ({Ecu.Identification!.Text}). Addresses may be wrong, so writing stays locked.");
        else if (slave.BigEndian != Ecu.BigEndian)
            ShowError("The ECU reports another byte order than the A2L file. Values may be wrong, so writing stays locked.");
        else if (IsEcuLocked) ShowInfo("Connected. The ECU requires seed and key. Press Unlock and choose the key library of the manufacturer.");
        else ShowInfo("Connected. Writing is locked until you allow it." + (matches == null ? " The A2L file does not tell which software it belongs to." : " The software matches the A2L file."));
        if (SelectedCharacteristic != null) await ReadSelectedAsync();
    }

    private void DropEcu()
    {
        IsWritingAllowed = false;
        IsEcuMeasuring = false;
        IsEcuConnected = false;
        (IsEcuLocked, HasEcuPages, EcuPageText, EcuEvents, SelectedEcuEvent) = (false, false, "", [], null);
        _xcp?.Dispose();
        (_xcp, _access) = (null, null);
        foreach (var c in Characteristics) c.Forget();
        CalibrationChanged?.Invoke();
    }

    partial void OnSelectedCharacteristicChanged(CharacteristicViewModel? value)
    {
        CalibrationChanged?.Invoke();
        if (value != null && IsEcuConnected) _ = ReadSelectedAsync();
    }

    [RelayCommand]
    public async Task ReadSelectedAsync()
    {
        if (_access is not { } access || SelectedCharacteristic is not { } selected) return;
        if (await RunEcuAsync(() => access.Read(selected.Definition)) is not { } values || access != _access) return;
        selected.Show(values);
        CalibrationChanged?.Invoke();
    }

    /// <summary>Turns writing on after a confirmation, or off.</summary>
    [RelayCommand]
    public async Task ToggleWritingAsync()
    {
        if (_xcp is not { Slave: { } slave } xcp) return;
        if (IsWritingAllowed)
        {
            IsWritingAllowed = xcp.WritingAllowed = false;
            return;
        }
        if (_softwareDiffers)
        {
            ShowError("Writing stays locked: the A2L file belongs to other software.");
            return;
        }
        if (slave.BigEndian != Ecu!.BigEndian)
        {
            ShowError("Writing stays locked: the ECU and the A2L file disagree about the byte order.");
            return;
        }
        if (await _dialogs.AskAsync("Allow writing to the ECU",
            "Changed values take effect in the running ECU immediately and can move actuators or damage hardware. Make sure that the A2L file belongs to exactly this software version and that nobody is in danger.",
            "Allow writing", "Cancel") != 0 || xcp != _xcp) return;
        IsWritingAllowed = xcp.WritingAllowed = true;
    }

    /// <summary>Writes new values of the selected parameter and shows what the ECU stored.</summary>
    public async Task<bool> ChangeSelectedAsync(double[] values, bool isUndo = false)
    {
        if (_access is not { } access || SelectedCharacteristic is not { Values: { } before } selected) return false;
        if (!IsWritingAllowed)
        {
            ShowInfo("Writing is locked. Allow it first.");
            return false;
        }
        var stored = await RunEcuAsync(() => access.Write(selected.Definition, values));
        if (access != _access) return false;
        if (stored == null)
        {
            // Part of the values may have arrived, so show what is really there.
            var message = Message;
            await ReadSelectedAsync();
            ShowError(message);
            return false;
        }
        if (!isUndo) selected.Undo.Push(before);
        selected.SetValues(stored);
        CalibrationChanged?.Invoke();
        return true;
    }

    [RelayCommand]
    public async Task UndoCalibrationAsync()
    {
        if (SelectedCharacteristic is not { } selected || !selected.Undo.TryPeek(out var before)) return;
        if (await ChangeSelectedAsync(before, isUndo: true)) selected.Undo.TryPop(out _);
    }

    [RelayCommand]
    public async Task RestoreReferenceAsync()
    {
        if (SelectedCharacteristic is { Reference: { } reference }) await ChangeSelectedAsync(reference);
    }

    // Access and memory

    /// <summary>Opens a key library. Tests replace it.</summary>
    public Func<string, SeedKeyLibrary?> OpenKeyLibrary { get; set; } = path => new SeedKeyLibrary(path);

    /// <summary>Computes keys without a library, for the simulated ECU and tests.</summary>
    public Func<byte, byte[], byte[]>? KeyFunction { get; set; }

    [RelayCommand]
    public async Task UnlockEcuAsync()
    {
        if (_xcp is not { Slave: { } slave } xcp || !IsEcuLocked) return;
        string? path = null;
        if (KeyFunction == null)
        {
            if (await _dialogs.AskAsync("Unlock the ECU",
                "Choose the key library (DLL) that the ECU's manufacturer gave you. Its program code runs on this computer with your rights, so use only a library you trust.",
                "Choose library", "Cancel") != 0) return;
            var files = await _dialogs.OpenFilesAsync("Open key library", false, FileKind.KeyLibrary);
            if (files.Count == 0) return;
            path = files[0];
        }
        var unlocked = await RunEcuAsync(() =>
        {
            using var library = path == null ? null : OpenKeyLibrary(path);
            foreach (var resource in new byte[] { 1, 4 }.Where(r => (slave.Protected & r) != 0)) xcp.Unlock(resource, KeyFunction ?? library!.ComputeKey);
            return true;
        });
        if (xcp != _xcp) return;
        if (xcp.Slave == null)
        {
            DropEcu();
            return;
        }
        IsEcuLocked = !unlocked;
        if (unlocked) ShowInfo("The ECU is unlocked. Writing still needs your permission here.");
    }

    private async Task ShowPageAsync(XcpMaster xcp)
    {
        var page = await RunEcuAsync(() => (byte?)xcp.ReadPage(XcpPageUser.Xcp));
        EcuPageText = page == null ? "" : $"Page {page}";
    }

    /// <summary>Changes between the first two pages, usually the working page and the reference page.</summary>
    [RelayCommand]
    public Task SwitchPageAsync() => ChangeMemoryAsync("Switch page",
        "The ECU continues with the other set of parameters at once. This can change its behavior suddenly.", "Switch",
        xcp => xcp.SelectPage((byte)(xcp.ReadPage(XcpPageUser.Xcp) == 0 ? 1 : 0)), "The ECU now uses the other page.");

    [RelayCommand]
    public Task CopyReferencePageAsync() => ChangeMemoryAsync("Reset the working page",
        "Page 1 is copied over page 0 in all memory areas. All changes since the ECU started are lost.", "Copy",
        xcp => { for (var segment = 0; segment < xcp.ReadSegmentCount(); segment++) xcp.CopyPage((byte)segment, 1, 0); }, "Page 0 holds the values of page 1 again.");

    [RelayCommand]
    public Task StoreCalibrationAsync() => ChangeMemoryAsync("Store in the ECU",
        "The ECU keeps the current parameters after a restart. Do not switch it off while it stores them.", "Store",
        xcp => xcp.StoreCalibration(), "The ECU stored the parameters.");

    private async Task ChangeMemoryAsync(string title, string consequence, string action, Action<XcpMaster> change, string done)
    {
        if (_xcp is not { } xcp || IsEcuBusy) return;
        if (!IsWritingAllowed)
        {
            ShowInfo("Writing is locked. Allow it first.");
            return;
        }
        if (await _dialogs.AskAsync(title, consequence, action, "Cancel") != 0 || xcp != _xcp) return;
        var succeeded = await RunEcuAsync(() => { change(xcp); return true; });
        var problem = Message;
        if (xcp != _xcp) return;
        if (HasEcuPages) await ShowPageAsync(xcp);
        // The values shown may belong to the other page.
        foreach (var c in Characteristics) c.Forget();
        CalibrationChanged?.Invoke();
        await ReadSelectedAsync();
        if (succeeded) ShowInfo(done);
        else ShowError(problem);
    }

    // Data sets

    [RelayCommand]
    public async Task SaveCalibrationAsync()
    {
        if (_access is not { } access || Ecu == null) return;
        if (await _dialogs.SaveFileAsync("Save data set", Ecu.Module + CalibrationSet.Extension, FileKind.CalibrationSet) is not { } path) return;
        var objects = Characteristics.Where(c => c.Definition.Conversion.IsSupported).ToList();
        var saved = await RunEcuAsync(() =>
        {
            var set = new CalibrationSet { Module = Ecu.Module, SavedAt = DateTime.Now };
            foreach (var c in objects) set.Values[c.Name] = access.Read(c.Definition).Values;
            set.Save(path);
            return set;
        });
        if (saved != null) ShowInfo($"Saved {saved.Values.Count} parameters to {Path.GetFileName(path)}.");
    }

    [RelayCommand]
    public async Task LoadCalibrationAsync()
    {
        if (_access is not { } access || Ecu == null) return;
        var files = await _dialogs.OpenFilesAsync("Load data set", false, FileKind.CalibrationSet);
        if (files.Count == 0) return;
        CalibrationSet set;
        try { set = CalibrationSet.Load(files[0]); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError($"The data set could not be read: {e.Message}");
            return;
        }
        var objects = Characteristics.Where(c => c.Definition.CanWrite && set.Values.TryGetValue(c.Name, out var v) && v.Length == c.Definition.Count).ToList();
        var different = await RunEcuAsync(() => objects.Where(c =>
            access.Read(c.Definition).Values.Zip(set.Values[c.Name]).Any(p => Math.Abs(p.First - p.Second) > 1e-9 * Math.Max(1, Math.Abs(p.First)))).ToList());
        if (different == null || access != _access) return;
        if (different.Count == 0)
        {
            ShowInfo("The ECU already holds the values of this data set.");
            return;
        }
        var names = string.Join(", ", different.Take(8).Select(c => c.Name)) + (different.Count > 8 ? ", ..." : "");
        if (!IsWritingAllowed)
        {
            ShowInfo($"{different.Count} parameters differ: {names}. Allow writing to load them.");
            return;
        }
        if (await _dialogs.AskAsync("Load data set", $"{different.Count} parameters will be written to the ECU: {names}", "Write", "Cancel") != 0) return;
        var written = await RunEcuAsync(() =>
        {
            foreach (var c in different) access.Write(c.Definition, set.Values[c.Name]);
            return true;
        });
        if (written) ShowInfo($"Wrote {different.Count} parameters.");
        await ReadSelectedAsync();
    }

    // Measurement

    [RelayCommand]
    public async Task ToggleEcuMeasurementAsync()
    {
        if (_xcp is not { } xcp || _measurement is not { } measurement) return;
        if (IsEcuMeasuring)
        {
            await RunEcuAsync(() => { xcp.StopPolling(); xcp.StopDaq(); return true; });
            IsEcuMeasuring = false;
            return;
        }
        var chosen = EcuMeasurements.Where(m => m.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            ShowInfo("Choose at least one measurement.");
            return;
        }
        var entries = chosen.Select(m =>
        {
            var series = new SignalSeries();
            m.Series = series;
            return new XcpDaqEntry(m.Definition.Address, m.Definition.Extension, m.Definition.Type.Size(), (time, bytes) => series.Add(time, m.Definition.Decode(bytes.Span)));
        }).ToList();
        EcuPlot.Reset();
        var hasLists = xcp.Slave is { HasDaq: true };
        var channel = SelectedEcuEvent?.Channel ?? 0;
        if (await RunEcuAsync(() =>
            {
                if (hasLists) xcp.StartDaq(entries, channel);
                else xcp.StartPolling(entries, TimeSpan.FromMilliseconds(50), e => Post(() => { if (xcp == _xcp) { IsEcuMeasuring = false; ShowError($"Measuring stopped: {e.Message}"); } }));
                return true;
            }) && xcp == _xcp)
        {
            IsEcuMeasuring = true;
            EcuPlot.Follow();
            if (!hasLists) ShowInfo("Measuring by asking for each value, because the ECU has no measurement lists. This is slower and the values are not from the same moment.");
            else
            ShowInfo(xcp.HasEcuTimestamps ? "Measuring. Times come from the ECU." : "Measuring. The ECU sends no times, so arrival times are used.");
        }
    }

    private void RefreshCalibration()
    {
        if (_xcp == null) return;
        foreach (var m in EcuMeasurements) m.Refresh();
        if (IsEcuMeasuring && _measurement != null) EcuPlot.Advance(_measurement.ElapsedNs);
    }

    private async Task<T?> RunEcuAsync<T>(Func<T> work)
    {
        if (IsEcuBusy) return default;
        IsEcuBusy = true;
        try { return await Task.Run(work); }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or ObjectDisposedException or UnauthorizedAccessException)
        {
            ShowError($"ECU: {e.Message}");
            return default;
        }
        finally { IsEcuBusy = false; }
    }
}
