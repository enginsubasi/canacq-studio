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

    [ObservableProperty] private A2lFile? _ecu;
    [ObservableProperty] private string _ecuInformation = "Open the A2L description of your ECU.";
    [ObservableProperty] private bool _isEcuConnected;
    [ObservableProperty] private bool _isEcuBusy;
    [ObservableProperty] private bool _isEcuMeasuring;
    [ObservableProperty] private bool _isWritingAllowed;
    [ObservableProperty] private string _objectFilter = "";
    [ObservableProperty] private CharacteristicViewModel? _selectedCharacteristic;
    [ObservableProperty] private string _cellText = "";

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
        var slave = await RunEcuAsync(xcp.Connect);
        if (xcp != _xcp) return;
        if (slave == null)
        {
            DropEcu();
            return;
        }
        _access = new CharacteristicAccess(xcp);
        IsEcuConnected = true;
        if (slave.BigEndian != Ecu.BigEndian)
            ShowError("The ECU reports another byte order than the A2L file. Values may be wrong, so writing stays locked.");
        else if (slave.IsCalibrationLocked) ShowInfo("Connected. The ECU requires seed and key for calibration, which is not supported.");
        else ShowInfo("Connected. Writing is locked until you allow it.");
        if (SelectedCharacteristic != null) await ReadSelectedAsync();
    }

    private void DropEcu()
    {
        IsWritingAllowed = false;
        IsEcuMeasuring = false;
        IsEcuConnected = false;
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
            await RunEcuAsync(() => { xcp.StopDaq(); return true; });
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
        if (await RunEcuAsync(() => { xcp.StartDaq(entries, 0); return true; }) && xcp == _xcp)
        {
            IsEcuMeasuring = true;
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
