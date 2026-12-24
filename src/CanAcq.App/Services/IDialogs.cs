using CanAcq.Core.Databases;

namespace CanAcq.App.Services;

public sealed record FileKind(string Name, params string[] Patterns)
{
    public static readonly FileKind Dbc = new("CAN database", "*.dbc");
    public static readonly FileKind Asc = new("Vector ASCII log", "*.asc");
    public static readonly FileKind Csv = new("Comma-separated values", "*.csv");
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
}
