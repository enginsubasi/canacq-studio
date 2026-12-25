using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CanAcq.App.Services;
using CanAcq.Core.Analysis;
using CanAcq.Core.Device;
using CanAcq.Core.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CanAcq.App.ViewModels;

/// <summary>A live value the vehicle offers.</summary>
public sealed partial class PidViewModel(ObdPid pid, uint ecu = 0, int colorIndex = 0) : ObservableObject, IPlotLane
{
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private double _value = pid.Low;

    public ObdPid Pid { get; } = pid;

    /// <summary>The ECU that offers the value, by the identifier it answers with.</summary>
    public uint Ecu { get; } = ecu;

    public string Name => Pid.Name;
    public string SignalName => Name;
    public int ColorIndex { get; } = colorIndex;
    SignalSeries? IPlotLane.Series => Series;
    public bool IsStepped => Pid.Names != null;
    public bool IsAvailable => true;
    public string Problem => "";
    public string Format(double physical) => Pid.Format(physical);
    public string FormatNumber(double value) => value.ToString("F" + Pid.Decimals, CultureInfo.InvariantCulture);
    public string Unit => Pid.Unit;
    public double Low => Pid.Low;
    public double High => Pid.High;
    public SignalSeries Series { get; } = new();

    public void Refresh()
    {
        if (Series.Last is not { } last) return;
        Value = last.Value;
        ValueText = Pid.Format(last.Value);
    }
}

/// <summary>OBD-2.</summary>
public sealed partial class WorkspaceViewModel
{
    private const int MaximumTransfers = 200;
    private readonly ConcurrentQueue<string[]> _newTransfers = new();
    private readonly List<(string[] Cells, bool Marked)> _transfers = [];
    private DiagnosticClient? _client;
    private ObdVehicle? _vehicle;
    private CancellationTokenSource? _polling;

    [ObservableProperty] private bool _isDiagnosticBusy;
    [ObservableProperty] private bool _isVehicleConnected;
    [ObservableProperty] private bool _isPolling;
    [ObservableProperty] private string _vehicleText = "";
    [ObservableProperty] private string _requestText = "";
    [ObservableProperty] private bool _areCodesRead;
    [ObservableProperty] private string _identifierText = "F190";
    [ObservableProperty] private string _identifierResult = "";
    [ObservableProperty] private string _ecuText = "7E0";

    public ObservableCollection<PidViewModel> Pids { get; } = [];
    public IReadOnlyList<TroubleCode> TroubleCodes { get; private set; } = [];
    public ReadinessStatus? Readiness { get; private set; }
    public IReadOnlyList<FreezeFrame> FreezeFrames { get; private set; } = [];
    public IReadOnlyList<MonitorTest> MonitorTests { get; private set; } = [];
    public PlotModel LivePlot { get; } = new();
    public IReadOnlyList<(string[] Cells, bool Marked)> Transfers => _transfers;

    /// <summary>Raised when trouble codes, monitors, or transfers changed.</summary>
    public event Action? DiagnosticsChanged;

    [RelayCommand]
    public async Task ConnectVehicleAsync()
    {
        if (!IsRunning || !TransmitEnabled || _measurement is not { } measurement)
        {
            ShowInfo("Diagnostics sends requests to the vehicle. " + (!CanTransmit ? TransmitHint : "Turn on Transmit first."));
            return;
        }
        DisconnectVehicle();
        var client = _client = new DiagnosticClient(measurement);
        client.Transferred += (sent, id, data) => _newTransfers.Enqueue(
            [(measurement.ElapsedNs / 1e9).ToString("F3", CultureInfo.InvariantCulture), sent ? "Request" : "Answer", id.ToString("X", CultureInfo.InvariantCulture), BitConverter.ToString(data).Replace('-', ' ')]);
        client.Start();
        var vehicle = _vehicle = new ObdVehicle(client);
        var (information, calibrations) = await RunDiagnosticAsync(() => (vehicle.Connect(), vehicle.Information == null ? [] : vehicle.ReadCalibrations()));
        if (vehicle != _vehicle) return;
        if (information == null)
        {
            if (!MessageIsError) ShowError("No ECU answered. Check the bit rate (usually 500 or 250 kbit/s), the ignition, and the adapter's termination switch.");
            DisconnectVehicle();
            return;
        }
        IsVehicleConnected = true;
        Readiness = information.Readiness;
        VehicleText = string.Join("\n", (string[])
        [
            "VIN: " + (information.Vin.Length > 0 ? information.Vin : "not reported"),
            "Addressing: " + (information.Address.Extended ? "29-bit" : "11-bit"),
            "ECUs: " + string.Join(", ", information.Ecus.Select(e => e.ToString("X", CultureInfo.InvariantCulture))),
            .. calibrations!.Select(c => $"Software {c.Source:X}: {string.Join(", ", c.Identifications)}{(c.VerificationNumbers.Count > 0 ? $" (checksum {string.Join(", ", c.VerificationNumbers)})" : "")}"),
            $"Live values: {information.SupportedPids.Count(p => ObdPids.Find(p) != null)} known of {information.SupportedPids.Count(p => p % 0x20 != 0)} supported",
        ]);
        EcuText = DiagnosticAddress.FromResponse(information.Ecus[0], information.Address.Extended).Request.ToString("X", CultureInfo.InvariantCulture);
        foreach (var pid in ObdPids.All.Where(p => information.SupportedPids.Contains(p.Id)))
            Pids.Add(new PidViewModel(pid, information.PidsByEcu.Where(e => e.Value.Contains(pid.Id)).Min(e => e.Key), Pids.Count) { IsSelected = pid.Id is 0x04 or 0x05 or 0x0C or 0x0D or 0x0F or 0x11 });
        ClearMessage();
        DiagnosticsChanged?.Invoke();
    }

    private void DisconnectVehicle()
    {
        StopPolling();
        _client?.Dispose();
        (_client, _vehicle) = (null, null);
        IsVehicleConnected = false;
        AreCodesRead = false;
        Pids.Clear();
        ForgetUnits();
        (FreezeFrames, MonitorTests) = ([], []);
        (TroubleCodes, Readiness, VehicleText, RequestText, IdentifierResult) = ([], null, "", "", "");
        DiagnosticsChanged?.Invoke();
    }

    [RelayCommand]
    public void TogglePolling()
    {
        if (IsPolling)
        {
            StopPolling();
            return;
        }
        if (_vehicle is not { } vehicle || _measurement is not { } measurement) return;
        var cancel = _polling = new CancellationTokenSource();
        var all = Pids.ToArray();
        LivePlot.Follow();
        IsPolling = true;
        _ = Task.Run(() =>
        {
            // Several values per request, until the ECU turns out not to support that.
            var (size, failures) = (ObdVehicle.MaximumPidsPerRequest, 0);
            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    var selected = all.Where(p => p.IsSelected).ToList();
                    foreach (var group in selected.GroupBy(p => p.Ecu).SelectMany(e => e.Chunk(size)))
                    {
                        var read = vehicle.ReadPids(group[0].Ecu, [.. group.Select(p => p.Pid.Id)], cancel.Token);
                        foreach (var pid in group)
                            if (read.TryGetValue(pid.Pid.Id, out var data)) pid.Series.Add(measurement.ElapsedNs, pid.Pid.Convert(data));
                        failures = group.Length > 1 && read.Count < group.Length ? failures + 1 : 0;
                        if (failures >= 2) size = 1;
                        // Fifty requests per second are plenty for a display and leave the ECU time for its work.
                        cancel.Token.WaitHandle.WaitOne(20);
                        cancel.Token.ThrowIfCancellationRequested();
                    }
                    if (selected.Count == 0) cancel.Token.WaitHandle.WaitOne(100);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is InvalidOperationException or IOException) { Post(() => { if (_polling == cancel) { StopPolling(); ShowInfo($"Reading live values stopped: {e.Message}"); } }); }
        });
    }

    private void StopPolling()
    {
        _polling?.Cancel();
        _polling = null;
        IsPolling = false;
    }

    [RelayCommand]
    public async Task ReadCodesAsync()
    {
        if (_vehicle is not { } vehicle) return;
        var (reading, readiness, frames) = await RunDiagnosticAsync(() => (vehicle.ReadTroubleCodes(), vehicle.RefreshReadiness(), vehicle.ReadFreezeFrames()));
        if (vehicle != _vehicle || reading == null) return;
        (TroubleCodes, Readiness, FreezeFrames) = (reading.Codes, readiness, frames!);
        AreCodesRead = reading.Unanswered.Count == 0;
        if (reading.Unanswered.Count > 0)
            ShowError($"The list is incomplete: {string.Join(", ", reading.Unanswered.Select(e => e.ToString("X", CultureInfo.InvariantCulture)))} did not answer. Read the codes again.");
        else ShowInfo(TroubleCodes.Count == 0 ? "No trouble codes." : $"{TroubleCodes.Count} trouble codes.");
        DiagnosticsChanged?.Invoke();
    }

    [RelayCommand]
    public async Task ReadMonitorTestsAsync()
    {
        if (_vehicle is not { } vehicle) return;
        var tests = await RunDiagnosticAsync(() => vehicle.ReadMonitorTests());
        if (vehicle != _vehicle || tests == null) return;
        MonitorTests = tests;
        ShowInfo(tests.Count == 0 ? "The vehicle reports no test results." : $"{tests.Count} test results, {tests.Count(t => !t.Passed)} outside their limits.");
        DiagnosticsChanged?.Invoke();
    }

    [RelayCommand]
    public async Task ClearCodesAsync()
    {
        if (_vehicle is not { } vehicle || !AreCodesRead) return;
        if (await CheckStandstillAsync() is not { } warning) return;
        var answer = await _dialogs.AskAsync("Clear trouble codes",
            "This erases stored codes, freeze frames, and readiness results in all emission-related ECUs. It cannot be undone, and an inspection may fail until the monitors have run again.\n\n" + warning + "The codes read now are saved to a report first.",
            "Save report and clear", "Cancel");
        if (answer != 0 || !await SaveDiagnosticReportAsync()) return;
        var confirmed = await RunDiagnosticAsync(() => vehicle.ClearTroubleCodes());
        if (confirmed == null || vehicle != _vehicle) return;
        await ReadCodesAsync();
        if (vehicle != _vehicle || !AreCodesRead) return;
        if (confirmed.Count == 0) ShowError("No ECU confirmed clearing. Many vehicles require ignition on and engine off.");
        else ShowInfo($"{confirmed.Count} ECUs confirmed. {TroubleCodes.Count} codes remain.");
    }

    public string DiagnosticReport()
    {
        var text = new StringBuilder();
        text.AppendLine("CANAcq Studio diagnostic report").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).AppendLine().AppendLine(VehicleText).AppendLine();
        text.AppendLine($"Malfunction lamp: {(Readiness?.LampOn == true ? "on" : "off")}").AppendLine().AppendLine("Trouble codes:");
        foreach (var code in TroubleCodes) text.AppendLine($"  {code.Code}  {code.State,-9}  {code.Source:X}  {code.Description}");
        if (TroubleCodes.Count == 0) text.AppendLine("  none");
        text.AppendLine().AppendLine("Monitors:");
        foreach (var monitor in Readiness?.Monitors ?? []) text.AppendLine($"  {monitor.Name}: {(monitor.Complete ? "complete" : "not complete")}");
        foreach (var frame in FreezeFrames)
        {
            text.AppendLine().AppendLine($"Freeze frame of {frame.Code}, {frame.Source:X}:");
            foreach (var (pid, value) in frame.Values) text.AppendLine($"  {pid.Name}: {pid.Format(value)} {pid.Unit}");
        }
        if (MonitorTests.Count > 0) text.AppendLine().AppendLine("Test results:");
        foreach (var test in MonitorTests)
            text.AppendLine($"  {test.MonitorName}, {test.TestName}: {test.Format(test.Value)} (limits {test.Format(test.Low)} to {test.Format(test.High)}) {(test.Passed ? "passed" : "failed")}");
        ReportUnits(text);
        return text.ToString();
    }

    [RelayCommand]
    public async Task ReadIdentifierAsync()
    {
        if (_vehicle is not { } vehicle) return;
        if (!ushort.TryParse(IdentifierText.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var identifier)
            || !uint.TryParse(EcuText.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var ecu) || ecu > Core.CanFrame.MaxExtendedId)
        {
            IdentifierResult = "Enter hexadecimal numbers.";
            return;
        }
        var answer = await RunDiagnosticAsync(() => vehicle.ReadIdentifier(DiagnosticAddress.FromRequest(ecu), identifier));
        IdentifierResult = answer == null ? "No answer."
            : answer.IsNegative ? ObdVehicle.DescribeError(answer.ErrorCode)
            : BitConverter.ToString(answer.Data[3..]).Replace('-', ' ')
                + (answer.Data[3..].All(b => b is >= 0x20 and < 0x7F) ? $"   \"{Encoding.ASCII.GetString(answer.Data[3..])}\"" : "");
    }

    /// <summary>Runs a blocking request in the background and reports failures. Returns the default value then.</summary>
    private async Task<T?> RunDiagnosticAsync<T>(Func<T> request)
    {
        if (IsDiagnosticBusy) return default;
        IsDiagnosticBusy = true;
        MessageIsError = false;
        try { return await Task.Run(request); }
        catch (OperationCanceledException) { return default; }
        catch (Exception e) when (e is InvalidOperationException or IOException or ObjectDisposedException)
        {
            ShowError($"The request failed: {e.Message}");
            return default;
        }
        finally { IsDiagnosticBusy = false; }
    }

    private void RefreshDiagnostics()
    {
        if (_client is not { } client) return;
        foreach (var pid in Pids) pid.Refresh();
        if (_measurement is { } measurement && IsPolling) LivePlot.Advance(measurement.ElapsedNs);
        RequestText = string.Create(CultureInfo.InvariantCulture, $"{client.Requests:N0} requests, {client.Repeats:N0} repeated, {client.Timeouts:N0} without answer, last answer after {client.LastResponseMs:F0} ms");
        var changed = false;
        while (_newTransfers.TryDequeue(out var transfer))
        {
            _transfers.Insert(0, (transfer, transfer[1] == "Request"));
            changed = true;
        }
        if (_transfers.Count > MaximumTransfers) _transfers.RemoveRange(MaximumTransfers, _transfers.Count - MaximumTransfers);
        if (changed) DiagnosticsChanged?.Invoke();
    }
}
