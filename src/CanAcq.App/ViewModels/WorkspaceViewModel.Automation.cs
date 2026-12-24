using System.Collections.ObjectModel;
using CanAcq.App.Services;
using CanAcq.Core.Automation;
using CanAcq.Core.Projects;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CanAcq.App.ViewModels;

/// <summary>Signal-level transmission, auto reply, panel, and script.</summary>
public sealed partial class WorkspaceViewModel
{
    private const int MaximumOutputLines = 500;
    private readonly Queue<string> _pendingOutput = new();
    private AutoReply? _autoReply;
    private ScriptRunner? _script;

    [ObservableProperty] private TransmitRowViewModel? _selectedTransmitRow;
    public ObservableCollection<ReplyRowViewModel> ReplyRows { get; } = [];
    public ObservableCollection<PanelElementViewModel> PanelElements { get; } = [];

    [ObservableProperty] private bool _isEditingPanel;
    [ObservableProperty] private string _scriptSource = ScriptCompiler.Template;
    [ObservableProperty] private string? _scriptPath;
    [ObservableProperty] private bool _isScriptRunning;
    [ObservableProperty] private bool _isScriptCompiling;
    public ObservableCollection<string> ScriptOutput { get; } = [];
    public string ScriptName => ScriptPath == null ? "Unsaved script" : Path.GetFileName(ScriptPath);

    partial void OnScriptPathChanged(string? value) => OnPropertyChanged(nameof(ScriptName));

    // Auto reply

    [RelayCommand]
    public void AddReply() => AddReplyRow(new ReplyEntry { When = "7A0", Id = "7A8", Data = "00", Active = false });

    [RelayCommand]
    public void RemoveReply(ReplyRowViewModel row)
    {
        ReplyRows.Remove(row);
        RestartReplies();
    }

    private void AddReplyRow(ReplyEntry entry)
    {
        var row = new ReplyRowViewModel(entry);
        row.Changed += RestartReplies;
        ReplyRows.Add(row);
        RestartReplies();
    }

    private void RestartReplies()
    {
        StopReplies();
        foreach (var row in ReplyRows) row.Build(Databases);
        if (_measurement is not { IsRunning: true } measurement) return;
        var rules = ReplyRows.Where(r => r is { Active: true, Rule: not null }).Select(r => r.Rule!).ToList();
        if (rules.Count == 0) return;
        _autoReply = new AutoReply(measurement, rules);
        _autoReply.Start();
    }

    private void StopReplies()
    {
        _autoReply?.Dispose();
        _autoReply = null;
    }

    // Panel

    [RelayCommand]
    public async Task AddPanelElementAsync()
    {
        if (RequireDatabase() && await _dialogs.EditPanelElementAsync(Databases) is { } element) AddPanelElement(element);
    }

    public void AddPanelElement(PanelElement definition)
    {
        var element = new PanelElementViewModel(definition, SendFromPanel);
        element.Bind(Databases);
        PanelElements.Add(element);
    }

    [RelayCommand]
    public void RemovePanelElement(PanelElementViewModel element) => PanelElements.Remove(element);

    /// <summary>Changes a signal in the transmit list. Messages that are not sent periodically are sent at once.</summary>
    private void SendFromPanel(PanelElementViewModel element, double value)
    {
        if (Databases.FindSignal(element.Definition.Message, element.Definition.Signal) is not var (message, signal)) return;
        var row = TransmitRows.FirstOrDefault(r => r.Content?.Message.Key == message.Key);
        if (row == null)
        {
            row = TransmitRowViewModel.FromMessage(message);
            AddRow(row);
        }
        row.Signals.FirstOrDefault(s => s.Signal.Name == signal.Name)?.Set(value);
        if (!row.Active && TransmitEnabled) _scheduler?.SendOnce(row.Item);
    }

    // Script

    [RelayCommand]
    public async Task NewScriptAsync()
    {
        if (!await ConfirmReplaceScriptAsync()) return;
        (ScriptSource, ScriptPath) = (ScriptCompiler.Template, null);
    }

    [RelayCommand]
    public async Task OpenScriptAsync()
    {
        if (!await ConfirmReplaceScriptAsync()) return;
        var files = await _dialogs.OpenFilesAsync("Open script", false, FileKind.Script);
        if (files.Count > 0) LoadScript(files[0]);
    }

    private async Task<bool> ConfirmReplaceScriptAsync()
    {
        string saved;
        try { saved = ScriptPath == null ? ScriptCompiler.Template : await File.ReadAllTextAsync(ScriptPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { saved = ""; }
        return ScriptSource == saved || await _dialogs.AskAsync("Unsaved script", "The changes to the script will be lost.", "Discard", "Cancel") == 0;
    }

    private void LoadScript(string path)
    {
        try { (ScriptSource, ScriptPath) = (File.ReadAllText(path), path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError($"The script could not be opened: {e.Message}"); }
    }

    [RelayCommand]
    public async Task SaveScriptAsync()
    {
        var path = ScriptPath ?? await _dialogs.SaveFileAsync("Save script", "script.cs", FileKind.Script);
        if (path == null) return;
        try
        {
            await File.WriteAllTextAsync(path, ScriptSource);
            ScriptPath = path;
            ShowInfo($"Saved {Path.GetFileName(path)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError($"The script could not be saved: {e.Message}"); }
    }

    [RelayCommand]
    public async Task ToggleScriptAsync()
    {
        if (IsScriptRunning)
        {
            StopScript();
            return;
        }
        if (IsScriptCompiling) return;
        if (!IsRunning)
        {
            ShowInfo("Start a measurement first.");
            return;
        }
        ScriptOutput.Clear();
        IsScriptCompiling = true;
        var source = ScriptSource;
        var (create, problems) = await Task.Run(() => ScriptCompiler.Compile(source));
        IsScriptCompiling = false;
        foreach (var problem in problems) WriteOutput((problem.IsError ? "Error: " : "Warning: ") + problem);
        if (create == null || _measurement is not { IsRunning: true } measurement) return;
        _script = new ScriptRunner(measurement, Databases, create, QueueOutput);
        _script.Start();
        IsScriptRunning = true;
        WriteOutput("Script started.");
    }

    private void StopScript()
    {
        if (_script is not { } script) return;
        _script = null;
        IsScriptRunning = false;
        // A script stuck in its own code must not freeze the window.
        var stop = Task.Run(script.Dispose);
        if (!stop.Wait(2000)) ShowError("The script does not respond. It ends when the application closes.");
        FlushOutput();
        WriteOutput(script.Failure is { } failure ? $"Script failed: {failure.Message}" : $"Script stopped after sending {script.Sent:N0} frames.");
    }

    private void QueueOutput(string text)
    {
        lock (_pendingOutput)
            if (_pendingOutput.Count < MaximumOutputLines) _pendingOutput.Enqueue(text);
    }

    private void FlushOutput()
    {
        while (true)
        {
            string text;
            lock (_pendingOutput)
                if (!_pendingOutput.TryDequeue(out text!)) return;
            WriteOutput(text);
        }
    }

    private void WriteOutput(string text)
    {
        ScriptOutput.Add(text);
        if (ScriptOutput.Count > MaximumOutputLines) ScriptOutput.RemoveAt(0);
    }

    // Shared

    private void RefreshAutomation()
    {
        if (_script?.Failure != null) StopScript();
        FlushOutput();
        foreach (var row in ReplyRows) row.Refresh();
        if (PanelElements.Count == 0 || Statistics == null) return;
        var received = new Dictionary<uint, Core.Analysis.MessageStatistics>();
        foreach (var message in Statistics.Messages.Where(m => !m.Last.IsTransmitted)) received[message.Key] = message;
        foreach (var element in PanelElements) element.Refresh(received);
    }

    private void ApplyAutomation(ProjectFile project)
    {
        SelectedTransmitRow = TransmitRows.FirstOrDefault();
        ReplyRows.Clear();
        foreach (var entry in project.Replies) AddReplyRow(entry);
        PanelElements.Clear();
        foreach (var element in project.Panel) AddPanelElement(element);
        if (project.Script.Length > 0) LoadScript(project.Script);
        else (ScriptSource, ScriptPath) = (ScriptCompiler.Template, null);
    }
}
