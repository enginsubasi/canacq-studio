using System.Text.Json;
using System.Text.Json.Serialization;
using CanAcq.Core.Analysis;
using CanAcq.Core.Protocol;
using CanAcq.Core.Recording;
using CanAcq.Core.Transmit;

namespace CanAcq.Core.Projects;

public sealed record ConnectionSettings
{
    public string Port { get; init; } = "";
    public int BaudRate { get; init; } = 2_000_000;
    public CanBitRate BitRate { get; init; } = CanBitRate.Kbps500;
    public CanMode Mode { get; init; } = CanMode.Silent;
    public bool ExtendedOnly { get; init; }
    public string FilterId { get; init; } = "0";
    public string FilterMask { get; init; } = "0";
    public bool AutoRetransmit { get; init; } = true;
}

public sealed record TransmitEntry
{
    public string Name { get; init; } = "";
    public string Id { get; init; } = "0";
    public bool Extended { get; init; }
    public bool Remote { get; init; }
    public string Data { get; init; } = "";
    public double PeriodMs { get; init; }
    public bool Active { get; init; }

    /// <summary>Changing signal values, by signal name.</summary>
    public IReadOnlyDictionary<string, Waveform> Waveforms { get; init; } = new Dictionary<string, Waveform>();
}

public sealed record ReplyEntry
{
    public bool Active { get; init; }

    /// <summary>Which received frame to answer, in the syntax of the trace filter.</summary>
    public string When { get; init; } = "";

    public string Id { get; init; } = "0";
    public bool Extended { get; init; }
    public string Data { get; init; } = "";
    public double DelayMs { get; init; }
}

public enum PanelElementKind
{
    Value,
    Gauge,
    Lamp,
    Slider,
    Switch,
    Button,
}

/// <summary>One element of a panel. Sliders, switches, and buttons change the signal in the transmit list.</summary>
public sealed record PanelElement
{
    public PanelElementKind Kind { get; init; }
    public string Label { get; init; } = "";
    public string Message { get; init; } = "";
    public string Signal { get; init; } = "";
    public double Low { get; init; }
    public double High { get; init; } = 100;
}

/// <summary>A signal of a message, or a formula when <see cref="Formula"/> is set.</summary>
public sealed record WatchedSignal
{
    public string Formula { get; init; } = "";
    public string Unit { get; init; } = "";
    public string Message { get; init; } = "";
    public string Signal { get; init; } = "";
    public bool Plotted { get; init; } = true;
}

/// <summary>Everything needed to restore a workspace. The transmit switch is deliberately not part of it.</summary>
public sealed record ProjectFile
{
    public const int CurrentVersion = 1;
    public const string Extension = ".canacq";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public int Version { get; init; } = CurrentVersion;
    public ConnectionSettings Connection { get; init; } = new();

    /// <summary>Database files, relative to the project file where possible.</summary>
    public IReadOnlyList<string> Databases { get; init; } = [];

    public IReadOnlyList<TransmitEntry> Transmit { get; init; } = [];
    public IReadOnlyList<WatchedSignal> Signals { get; init; } = [];
    public string TraceFilter { get; init; } = "";

    /// <summary>Counter and checksum signals, or null to look for a counter by its name.</summary>
    public IntegritySettings? Integrity { get; init; }

    public IReadOnlyList<TriggerDefinition> Triggers { get; init; } = [];
    public IReadOnlyList<ReplyEntry> Replies { get; init; } = [];
    public IReadOnlyList<PanelElement> Panel { get; init; } = [];

    /// <summary>A2L description of the ECU to calibrate.</summary>
    public string EcuDescription { get; init; } = "";

    /// <summary>Script file. It is loaded with the project but never started automatically.</summary>
    public string Script { get; init; } = "";

    public void Save(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var stored = this with
        {
            Databases = [.. Databases.Select(d => ToRelative(folder, d))],
            Script = Script.Length > 0 ? ToRelative(folder, Script) : "",
            EcuDescription = EcuDescription.Length > 0 ? ToRelative(folder, EcuDescription) : "",
        };
        // Write beside the target first, so a failure cannot destroy the existing file.
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(stored, Options) + "\n");
        File.Move(temporary, path, overwrite: true);
    }

    public static ProjectFile Load(string path)
    {
        ProjectFile project;
        try
        {
            project = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException("The project file is empty.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"The project file is damaged: {e.Message}", e);
        }
        if (project.Version > CurrentVersion)
            throw new InvalidDataException($"The project was saved by a newer version of CANAcq Studio (format {project.Version}).");
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return project with
        {
            Databases = [.. project.Databases.Select(d => Path.GetFullPath(d, folder))],
            Script = project.Script.Length > 0 ? Path.GetFullPath(project.Script, folder) : "",
            EcuDescription = project.EcuDescription.Length > 0 ? Path.GetFullPath(project.EcuDescription, folder) : "",
        };
    }

    private static string ToRelative(string folder, string path) =>
        Path.GetRelativePath(folder, Path.GetFullPath(path, folder)).Replace('\\', '/');
}
