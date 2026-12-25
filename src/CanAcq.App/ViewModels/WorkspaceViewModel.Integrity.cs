using System.Globalization;
using CanAcq.App.Services;
using CanAcq.Core.Analysis;
using CanAcq.Core.Device;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CanAcq.App.ViewModels;

/// <summary>Counter and checksum checks, and the report.</summary>
public sealed partial class WorkspaceViewModel
{
    private const string NotChecked = "not checked";

    private IntegritySettings? _integrity;
    private LinkHealth? _lastHealth;
    private IReadOnlyList<LinkProblem> _lastLinkProblems = [];

    [ObservableProperty] private string _missingText = NotChecked;
    [ObservableProperty] private string _checksumText = NotChecked;
    [ObservableProperty] private bool _hasMissing;
    [ObservableProperty] private bool _hasChecksumErrors;

    /// <summary>The settings in use. Without a choice by the user, only a counter found by its name is checked.</summary>
    public IntegritySettings Integrity => _integrity ?? new IntegritySettings { Counter = IntegritySettings.FindCounter(Databases) };

    [RelayCommand]
    public async Task EditIntegrityAsync()
    {
        if (RequireDatabase() && await _dialogs.EditIntegrityAsync(Integrity, Databases) is { } edited) SetIntegrity(edited);
    }

    public void SetIntegrity(IntegritySettings? settings)
    {
        _integrity = settings;
        UpdateIntegrity();
        Tick(force: true);
    }

    private void UpdateIntegrity() => Data?.CheckIntegrity(Databases, Integrity);

    private void RefreshIntegrity()
    {
        var result = Data?.Integrity?.Snapshot();
        MissingText = result is { HasCounters: true } ? result.Missing.ToString("N0", CultureInfo.InvariantCulture) : NotChecked;
        ChecksumText = result is { HasChecksums: true } ? result.ChecksumErrors.ToString("N0", CultureInfo.InvariantCulture) : NotChecked;
        HasMissing = result?.Missing > 0;
        HasChecksumErrors = result?.ChecksumErrors > 0;
    }

    [RelayCommand]
    public async Task SaveReportAsync()
    {
        if (Data is not { Frames.Count: > 0 } data)
        {
            ShowInfo("There is nothing to report yet.");
            return;
        }
        if (await _dialogs.SaveFileAsync("Save report", SuggestName("-report.html"), FileKind.Report) is not { } path) return;
        var (databases, settings, health) = (Databases, Integrity, _measurement?.Health ?? _lastHealth);
        var linkProblems = _measurement?.LinkProblems ?? _lastLinkProblems;
        await RunBusyAsync("Writing the report", async _ =>
        {
            await Task.Run(() =>
            {
                data.Statistics.WaitUntilCaughtUp(TimeSpan.FromMinutes(1));
                data.Integrity?.WaitUntilCaughtUp(TimeSpan.FromMinutes(1));
                var end = data.Frames[data.Frames.Count - 1].TimeNs;
                File.WriteAllText(path, new MeasurementReport
                {
                    Name = data.Name, StartedAt = data.StartedAt, DurationNs = end, BitsPerSecond = data.BitsPerSecond,
                    Statistics = data.Statistics.Snapshot(end), LoadHistory = data.Statistics.LoadHistory,
                    Databases = databases, Integrity = data.Integrity?.Snapshot(), Settings = settings, Health = health, LinkProblems = linkProblems,
                }.ToHtml());
            });
            ShowInfo($"Saved {Path.GetFileName(path)}. It opens in any browser.");
        });
    }
}
