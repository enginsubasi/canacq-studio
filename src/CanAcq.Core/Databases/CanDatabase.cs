using System.Text;
using DbcParserLib;
using DbcParserLib.Model;
using DbcParserLib.Observers;

namespace CanAcq.Core.Databases;

/// <summary>Messages from one database file.</summary>
public sealed class CanDatabase
{
    // The parser library reports problems through a static observer.
    private static readonly object ParserGate = new();

    private CanDatabase(string path, IReadOnlyList<MessageDefinition> messages, IReadOnlyList<string> warnings)
    {
        Path = path;
        Messages = messages;
        Warnings = warnings;
    }

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public IReadOnlyList<MessageDefinition> Messages { get; }
    public IReadOnlyList<string> Warnings { get; }

    public static CanDatabase Load(string path) => Parse(ReadText(path), path);

    public static CanDatabase Parse(string text, string path = "")
    {
        Dbc dbc;
        List<string> warnings;
        lock (ParserGate)
        {
            var observer = new SimpleFailureObserver();
            Parser.SetParsingFailuresObserver(observer);
            dbc = Parser.Parse(text);
            warnings = [.. observer.GetErrorList()];
        }

        var messages = new List<MessageDefinition>();
        foreach (var message in dbc.Messages)
        {
            // Vector tools store signals without a message under this reserved name.
            if (message.Name == "VECTOR__INDEPENDENT_SIG_MSG") continue;
            var converted = Convert(message);
            foreach (var signal in converted.Signals.Where(s => !s.IsValid))
                warnings.Add($"{message.Name}.{signal.Name} does not fit a classic CAN frame and is not decoded.");
            messages.Add(converted);
        }
        if (messages.Count == 0) throw new InvalidDataException("The file contains no CAN messages.");
        return new CanDatabase(path, messages, warnings);
    }

    /// <summary>DBC files carry no encoding mark. Most are UTF-8 or a Western Windows code page.</summary>
    private static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    private static MessageDefinition Convert(Message message) => new()
    {
        Id = message.ID & CanFrame.MaxExtendedId,
        IsExtended = message.IsExtID,
        Name = message.Name,
        Length = message.DLC,
        Transmitter = message.Transmitter ?? "",
        Comment = message.Comment ?? "",
        CycleMs = message.CycleTime(out var cycle) ? Math.Max(0, cycle) : 0,
        Signals = [.. message.Signals.Select(Convert)],
    };

    private static SignalDefinition Convert(Signal signal)
    {
        var multiplexing = signal.MultiplexingInfo();
        return new SignalDefinition
        {
            Name = signal.Name,
            StartBit = signal.StartBit,
            Length = signal.Length,
            Motorola = signal.ByteOrder == 0,
            Kind = signal.ValueType switch
            {
                DbcValueType.Signed => SignalKind.Signed,
                DbcValueType.IEEEFloat => SignalKind.Float,
                DbcValueType.IEEEDouble => SignalKind.Double,
                _ => SignalKind.Unsigned,
            },
            Factor = signal.Factor,
            Offset = signal.Offset,
            Minimum = signal.Minimum,
            Maximum = signal.Maximum,
            Unit = signal.Unit ?? "",
            Comment = signal.Comment ?? "",
            ValueNames = signal.ValueTableMap?.ToDictionary(p => (long)p.Key, p => p.Value) ?? [],
            IsMultiplexor = multiplexing.Role == MultiplexingRole.Multiplexor,
            MultiplexValue = multiplexing.Role == MultiplexingRole.Multiplexed ? multiplexing.Group : null,
        };
    }
}

/// <summary>Combines databases. When two define the same message, the one added first is used.</summary>
public sealed class DatabaseSet
{
    private readonly Dictionary<uint, MessageDefinition> _messages = [];

    public static DatabaseSet Empty { get; } = new([]);

    public DatabaseSet(IEnumerable<CanDatabase> databases)
    {
        Databases = [.. databases];
        var conflicts = new List<string>();
        foreach (var database in Databases)
            foreach (var message in database.Messages)
                if (!_messages.TryAdd(message.Key, message))
                    conflicts.Add($"{message.Name} in {database.Name} is hidden by {_messages[message.Key].Name}.");
        Conflicts = conflicts;
    }

    public IReadOnlyList<CanDatabase> Databases { get; }
    public IReadOnlyList<string> Conflicts { get; }
    public IReadOnlyCollection<MessageDefinition> Messages => _messages.Values;

    public MessageDefinition? Find(uint key) => _messages.GetValueOrDefault(key);

    public MessageDefinition? Find(in CanFrame frame) => frame.IsError ? null : Find(frame.Key);

    public (MessageDefinition Message, SignalDefinition Signal)? FindSignal(string message, string signal)
    {
        foreach (var definition in _messages.Values)
            if (definition.Name == message && definition.Signals.FirstOrDefault(s => s.Name == signal) is { } found)
                return (definition, found);
        return null;
    }
}
