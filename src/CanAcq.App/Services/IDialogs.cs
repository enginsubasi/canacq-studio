using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CanAcq.Core.Recording;

namespace CanAcq.App.Services;

public sealed record FileKind(string Name, params string[] Patterns)
{
    public static readonly FileKind Dbc = new("CAN database", "*.dbc");

    /// <summary>One entry per recording format, for choosing where to save.</summary>
    public static readonly FileKind[] Recordings = [.. RecordingFormat.All.Select(f => new FileKind(f.Name, "*" + f.Extension))];

    /// <summary>All recording formats at once, for opening.</summary>
    public static readonly FileKind AnyRecording = new("CAN recordings", [.. RecordingFormat.All.Select(f => "*" + f.Extension)]);
    public static readonly FileKind Csv = new("Comma-separated values", "*.csv");
    public static readonly FileKind Report = new("Web page", "*.html");
    public static readonly FileKind Text = new("Text file", "*.txt");
    public static readonly FileKind A2l = new("ASAP2 description", "*.a2l");
    public static readonly FileKind CalibrationSet = new("Calibration data set", "*.cancal");
    public static readonly FileKind KeyLibrary = new("Key library", "*.dll", "*.so");
    public static readonly FileKind Script = new("C# script", "*.cs");
    public static readonly FileKind Project = new("CANAcq Studio project", "*.canacq");
}

/// <summary>Everything a view model may ask the user. Tests replace it.</summary>
public interface IDialogs
{
    Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool many, params FileKind[] kinds);
    Task<string?> SaveFileAsync(string title, string suggestedName, params FileKind[] kinds);

    /// <summary>Returns the index of the chosen button, or -1 if the dialog was closed.</summary>
    Task<int> AskAsync(string title, string message, params string[] buttons);

    Task<IReadOnlyList<(MessageDefinition Message, SignalDefinition Signal)>> PickSignalsAsync(DatabaseSet databases);
    Task<IReadOnlyList<MessageDefinition>> PickMessagesAsync(DatabaseSet databases);

    /// <summary>Asks for a new panel element. Returns null if cancelled.</summary>
    Task<PanelElement?> EditPanelElementAsync(DatabaseSet databases);

    /// <summary>Asks for a formula. Returns null if cancelled.</summary>
    Task<WatchedSignal?> EditFormulaAsync(DatabaseSet databases);

    /// <summary>Lets the user choose counter and checksum signals. Returns null if cancelled.</summary>
    Task<IntegritySettings?> EditIntegrityAsync(IntegritySettings settings, DatabaseSet databases);

    /// <summary>Lets the user edit the triggers. Returns null if cancelled.</summary>
    Task<IReadOnlyList<TriggerDefinition>?> EditTriggersAsync(IReadOnlyList<TriggerDefinition> triggers, DatabaseSet databases);
}
