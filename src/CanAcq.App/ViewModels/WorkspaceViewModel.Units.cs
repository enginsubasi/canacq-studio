using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CanAcq.App.Services;
using CanAcq.Core.Analysis;
using CanAcq.Core.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CanAcq.App.ViewModels;

/// <summary>A control unit found in the vehicle.</summary>
public sealed partial class UnitViewModel(DiagnosticUnit unit) : ObservableObject
{
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private bool _hasCodes;

    public DiagnosticUnit Unit { get; } = unit;
    public UnitIdentity Identity { get; set; } = UnitIdentity.Empty;

    /// <summary>Null until the codes were read successfully.</summary>
    public IReadOnlyList<UnitTroubleCode>? Codes { get; private set; }

    /// <summary>Raw data the unit stored with its codes, for the report.</summary>
    public IReadOnlyDictionary<uint, (byte[] Snapshot, byte[] Extended)> Environment { get; set; } = new Dictionary<uint, (byte[], byte[])>();

    public string Name => Unit.ToString();
    public string Details => string.Join("   ", new[] { Identity.PartNumber, Identity.Software, Identity.SystemName }.Where(s => s.Length > 0));

    public void Show(IReadOnlyList<UnitTroubleCode>? codes, string error = "")
    {
        Codes = codes;
        HasCodes = codes is { Count: > 0 };
        State = codes == null ? error : codes.Count switch { 0 => "no codes", 1 => "1 code", _ => $"{codes.Count} codes" };
    }
}

/// <summary>All control units of the vehicle, read over UDS.</summary>
public sealed partial class WorkspaceViewModel
{
    private CancellationTokenSource? _unitWork;

    [ObservableProperty] private UnitViewModel? _selectedUnit;
    [ObservableProperty] private bool _isSearchingUnits;
    [ObservableProperty] private string _unitText = "";

    public ObservableCollection<UnitViewModel> Units { get; } = [];

    partial void OnSelectedUnitChanged(UnitViewModel? value) => DiagnosticsChanged?.Invoke();

    /// <summary>Looks for control units, then reads their identification and codes. A second call stops it.</summary>
    [RelayCommand]
    public async Task FindUnitsAsync()
    {
        if (IsSearchingUnits)
        {
            _unitWork?.Cancel();
            return;
        }
        if (_client is not { } client || !IsVehicleConnected || IsDiagnosticBusy) return;
        StopPolling();
        Units.Clear();
        SelectedUnit = null;
        var work = _unitWork = new CancellationTokenSource();
        IsSearchingUnits = true;
        UnitText = "Searching...";
        try
        {
            var found = await RunDiagnosticAsync(() => UdsUnit.Search(client, DiagnosticUnits.Candidates,
                share => Post(() => { if (client == _client && !work.IsCancellationRequested) UnitText = string.Create(CultureInfo.InvariantCulture, $"Searching, {share:P0}"); }), work.Token));
            if (client != _client || found == null) return;
            var index = 0;
            foreach (var unit in found.OrderBy(u => u.Number.Length == 0).ThenBy(u => u.Number, StringComparer.Ordinal).ThenBy(u => u.Address.Request))
            {
                UnitText = $"Reading {++index} of {found.Count}: {unit}";
                var view = new UnitViewModel(unit);
                await ReadUnitAsync(client, view, withIdentity: true, work.Token);
                if (client != _client || work.IsCancellationRequested) return;
                Units.Add(view);
                SelectedUnit ??= view;
            }
            var unread = Units.Count(u => u.Codes == null);
            UnitText = $"{Units.Count} units, {Units.Sum(u => u.Codes?.Count ?? 0)} codes" + (unread > 0 ? $", {unread} units did not tell their codes" : "");
        }
        finally
        {
            IsSearchingUnits = false;
            if (work.IsCancellationRequested) UnitText = $"Stopped after {Units.Count} units. The list is incomplete.";
            else if (client != _client) UnitText = "";
            DiagnosticsChanged?.Invoke();
        }
    }

    private async Task ReadUnitAsync(DiagnosticClient client, UnitViewModel view, bool withIdentity, CancellationToken cancel = default)
    {
        var access = new UdsUnit(client, view.Unit);
        var (identity, codes, environment, error) = await RunDiagnosticAsync(() =>
        {
            var identity = withIdentity ? access.ReadIdentity(cancel) : view.Identity;
            try
            {
                var codes = access.ReadTroubleCodes(cancel);
                return (identity, (IReadOnlyList<UnitTroubleCode>?)codes, codes.DistinctBy(c => c.Raw).ToDictionary(c => c.Raw, c => access.ReadDetails(c, cancel)), "");
            }
            // One unit that does not offer its codes must not end the whole search.
            catch (IOException e) { return (identity, (IReadOnlyList<UnitTroubleCode>?)null, [], e.Message); }
        });
        view.Identity = identity ?? view.Identity;
        view.Environment = environment ?? [];
        view.Show(codes, error ?? "not read");
    }

    [RelayCommand]
    public async Task ReadUnitCodesAsync()
    {
        if (_client is not { } client || SelectedUnit is not { } unit || IsDiagnosticBusy) return;
        await ReadUnitAsync(client, unit, withIdentity: false);
        DiagnosticsChanged?.Invoke();
    }

    [RelayCommand]
    public async Task ClearUnitCodesAsync()
    {
        if (_client is not { } client || SelectedUnit is not { Codes.Count: > 0 } unit || IsDiagnosticBusy) return;
        if (await CheckStandstillAsync() is not { } warning) return;
        var answer = await _dialogs.AskAsync($"Clear codes of {unit.Name}",
            $"This erases {unit.State} in this unit. It cannot be undone. Codes of faults that still exist come back.\n\n{warning}The codes read now are saved to a report first.",
            "Save report and clear", "Cancel");
        if (answer != 0 || !await SaveDiagnosticReportAsync() || client != _client) return;
        var cleared = await RunDiagnosticAsync(() => { new UdsUnit(client, unit.Unit).Clear(); return true; });
        if (client != _client) return;
        var problem = Message;
        await ReadUnitAsync(client, unit, withIdentity: false);
        if (!cleared) ShowError(problem);
        else if (unit.Codes == null) ShowError($"{unit.Name} confirmed clearing, but its codes could not be read again.");
        else ShowInfo(unit.Codes.Count == 0 ? $"{unit.Name}: all codes cleared." : $"{unit.Name}: {unit.State} came back at once, so the faults still exist.");
        DiagnosticsChanged?.Invoke();
    }

    /// <summary>
    /// Makes sure that the vehicle stands still with the engine off before codes are cleared. Returns null if
    /// not, otherwise a text for the question, which is empty if everything could be checked.
    /// </summary>
    private async Task<string?> CheckStandstillAsync()
    {
        if (_vehicle is not { } vehicle) return null;
        var motion = await RunDiagnosticAsync(() => ((double?, double?)?)vehicle.ReadMotion());
        if (motion is not var (engine, speed)) return null;
        if (engine > 0 || speed > 0)
        {
            ShowError("Nothing was cleared: the engine is running or the vehicle is moving. Stop, switch the engine off, and switch the ignition on.");
            return null;
        }
        return engine == null || speed == null ? "Engine speed and vehicle speed could not be checked. Continue only with the vehicle parked and the engine off.\n\n" : "";
    }

    private async Task<bool> SaveDiagnosticReportAsync()
    {
        if (await _dialogs.SaveFileAsync("Save diagnostic report", SuggestName("-diagnostics.txt"), FileKind.Text) is not { } path) return false;
        try
        {
            await File.WriteAllTextAsync(path, DiagnosticReport());
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError($"The report could not be saved, so nothing else was done: {e.Message}");
            return false;
        }
    }

    [RelayCommand]
    public async Task SaveReportOfVehicleAsync()
    {
        if (IsVehicleConnected && await SaveDiagnosticReportAsync()) ShowInfo("Report saved. It contains the vehicle identification number.");
    }

    [RelayCommand]
    public Task SaveLiveValuesAsync() => SaveSeriesAsync("Save live values", "-live-values.csv", Pids.Select(p => (p.Name, p.Unit, (SignalSeries?)p.Series)));

    [RelayCommand]
    public Task SaveEcuMeasurementAsync() => SaveSeriesAsync("Save measured values", "-ecu.csv", EcuMeasurements.Select(m => (m.SignalName, m.Unit, m.Series)));

    /// <summary>Writes one line per sample, because the values are not read at common times.</summary>
    private async Task SaveSeriesAsync(string title, string ending, IEnumerable<(string Name, string Unit, SignalSeries? Series)> values)
    {
        var used = values.Where(v => v.Series is { Count: > 0 }).ToList();
        if (used.Count == 0)
        {
            ShowInfo("There are no values to save yet.");
            return;
        }
        if (await _dialogs.SaveFileAsync(title, SuggestName(ending), FileKind.Csv) is not { } path) return;
        try
        {
            var lines = await Task.Run(() =>
            {
                var rows = new List<(long Time, string Text)>();
                var samples = new List<Sample>();
                foreach (var (name, unit, series) in used)
                {
                    series!.CopyRange(long.MinValue / 4, long.MaxValue / 4, int.MaxValue / 8, samples);
                    rows.AddRange(samples.Select(s => (s.TimeNs, string.Create(CultureInfo.InvariantCulture, $"{s.TimeNs / 1e9:F6},{Quote(name)},{s.Value:R},{Quote(unit)}"))));
                }
                File.WriteAllLines(path, rows.OrderBy(r => r.Time).Select(r => r.Text).Prepend("time_s,name,value,unit"), new UTF8Encoding(true));
                return rows.Count;
            });
            ShowInfo($"Saved {lines.ToString("N0", CultureInfo.InvariantCulture)} values to {Path.GetFileName(path)}."
                + (used.Any(v => v.Series!.IsReduced) ? " Long series were thinned out." : ""));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError($"The values could not be saved: {e.Message}"); }

        static string Quote(string text) => text.AsSpan().ContainsAny(',', '"') ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    private void ForgetUnits()
    {
        _unitWork?.Cancel();
        Units.Clear();
        SelectedUnit = null;
        UnitText = "";
    }

    private void ReportUnits(StringBuilder text)
    {
        if (Units.Count == 0) return;
        text.AppendLine().AppendLine("Control units:");
        foreach (var unit in Units)
        {
            text.AppendLine($"  {unit.Name}  {unit.Details}  {unit.State}");
            foreach (var code in unit.Codes ?? [])
            {
                text.AppendLine($"    {code.Code}  ({code.Hex}, status {code.Status:X2})  {code.State}  {code.Description}");
                if (!unit.Environment.TryGetValue(code.Raw, out var data)) continue;
                if (data.Snapshot.Length > 0) text.AppendLine($"      snapshot {Convert.ToHexString(data.Snapshot)}");
                if (data.Extended.Length > 0) text.AppendLine($"      extended data {Convert.ToHexString(data.Extended)}");
            }
        }
    }
}
