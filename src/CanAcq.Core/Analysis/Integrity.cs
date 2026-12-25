using System.Text.RegularExpressions;
using CanAcq.Core.Databases;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Analysis;

public enum ChecksumMethod
{
    None,
    Xor,
    Sum,
    Crc8J1850,
    Crc8Autosar,
    Crc8Ccitt,
}

/// <summary>Which signals protect the messages of a network. The same names are used in every message that has them.</summary>
public sealed record IntegritySettings
{
    /// <summary>Signal that counts up by one with every frame. Empty to find it in the databases.</summary>
    public string Counter { get; init; } = "";

    public string Checksum { get; init; } = "";
    public ChecksumMethod Method { get; init; }

    /// <summary>Start value of the calculation.</summary>
    public byte Start { get; init; }

    /// <summary>Finds a signal that looks like an alive counter and occurs in several messages.</summary>
    public static string FindCounter(DatabaseSet databases) => databases.Messages
        .SelectMany(m => m.Signals.Where(s => s.IsValid && s.Length is >= 2 and <= 8 && LooksLikeCounter(s.Name)))
        .GroupBy(s => s.Name).Where(g => g.Count() > 1).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "";

    private static bool LooksLikeCounter(string name) => Regex.IsMatch(name,
        "alive|rolling|(^|_)(msg|message|frame|sequence|seq)?_?(counter|cnt|ctr)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

public static class Checksums
{
    /// <summary>
    /// Calculates a checksum over the data bytes without the checksum itself. A checksum that fills one whole byte
    /// is left out; the bits of a smaller one count as zero. The result is cut to the length of the signal.
    /// </summary>
    public static ulong Calculate(in CanFrame frame, SignalDefinition checksum, ChecksumMethod method, byte start)
    {
        var data = checksum.InsertRaw(frame.Data, 0);
        var skipped = checksum.Length == 8 && (checksum.Motorola ? checksum.StartBit % 8 == 7 : checksum.StartBit % 8 == 0) ? checksum.StartBit / 8 : -1;
        var value = start;
        for (var i = 0; i < frame.Length; i++)
        {
            if (i == skipped) continue;
            var next = (byte)(data >> (8 * i));
            value = method switch
            {
                ChecksumMethod.Sum => (byte)(value + next),
                ChecksumMethod.Crc8J1850 => Crc(value, next, 0x1D),
                ChecksumMethod.Crc8Autosar => Crc(value, next, 0x2F),
                ChecksumMethod.Crc8Ccitt => Crc(value, next, 0x07),
                _ => (byte)(value ^ next),
            };
        }
        if (method is ChecksumMethod.Crc8J1850 or ChecksumMethod.Crc8Autosar) value ^= 0xFF;
        return checksum.Length >= 8 ? value : value & ((1UL << checksum.Length) - 1);
    }

    private static byte Crc(byte value, byte next, byte polynomial)
    {
        value ^= next;
        for (var bit = 0; bit < 8; bit++) value = (byte)((value & 0x80) != 0 ? value << 1 ^ polynomial : value << 1);
        return value;
    }
}

public enum IntegrityProblem
{
    /// <summary>The counter skipped values: frames were sent but did not arrive here.</summary>
    Missing,

    /// <summary>The counter did not change.</summary>
    Repeated,

    /// <summary>The checksum does not match the data.</summary>
    Checksum,

    /// <summary>The message stayed away much longer than usual, so the number of missing frames is unknown.</summary>
    Interrupted,
}

/// <param name="Amount">Missing frames, or milliseconds for an interruption.</param>
public readonly record struct IntegrityEvent(long TimeNs, uint Key, IntegrityProblem Problem, long Amount);

public sealed record MessageIntegrity(uint Key, long Checked, bool HasCounter, bool HasChecksum, long Missing, long Repeated, long ChecksumErrors, long Interruptions);

public sealed record IntegritySnapshot(IReadOnlyList<MessageIntegrity> Messages, IReadOnlyList<IntegrityEvent> Events, long EventCount)
{
    public long Checked => Messages.Sum(m => m.Checked);
    public long Missing => Messages.Sum(m => m.Missing);
    public long Repeated => Messages.Sum(m => m.Repeated);
    public long ChecksumErrors => Messages.Sum(m => m.ChecksumErrors);
    public long Interruptions => Messages.Sum(m => m.Interruptions);
    public bool HasCounters => Messages.Any(m => m.HasCounter);
    public bool HasChecksums => Messages.Any(m => m.HasChecksum);
}

/// <summary>
/// Checks the counters and checksums of received frames. This is the only way to notice frames that the adapter
/// dropped, because it does not report them. A counter alone cannot tell where a frame was lost.
/// </summary>
public sealed class IntegrityMonitor : FrameFollower
{
    /// <summary>Only the first events are kept. The counts are always complete.</summary>
    public const int MaxEvents = 5_000;

    private const int LearningFrames = 8;
    private const double InterruptionCycles = 10;
    private const long ShortestInterruptionNs = 500_000_000;

    private sealed class Entry(MessageDefinition message, SignalDefinition? counter, SignalDefinition? checksum)
    {
        public readonly uint Key = message.Key;
        public readonly SignalDefinition? Counter = counter;
        public readonly SignalDefinition? Checksum = checksum;
        public readonly int Values = counter == null ? 0 : CountValues(counter);
        public long Checked, Missing, Repeated, ChecksumErrors, Interruptions;
        public int Last = -1;
        public long LastNs;

        /// <summary>Frames with a wrong checksum since the last good one. They arrived, so they are not missing.</summary>
        public long Bad;

        public double CycleNs;
        public int Learned;

        /// <summary>Some networks leave out the highest value. The database then states a lower maximum.</summary>
        private static int CountValues(SignalDefinition signal)
        {
            var all = 1 << signal.Length;
            var stated = signal.Maximum > 0 && signal.Minimum == 0 ? (int)signal.ToRaw(signal.Maximum) + 1 : all;
            return stated is >= 3 && stated < all ? stated : all;
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<uint, Entry> _entries = [];
    private readonly List<IntegrityEvent> _events = [];
    private readonly IntegritySettings _settings;
    private long _eventCount;

    public IntegrityMonitor(PagedStore<CanFrame> frames, DatabaseSet databases, IntegritySettings settings) : base(frames)
    {
        _settings = settings;
        foreach (var message in databases.Messages)
        {
            var counter = message.Signals.FirstOrDefault(s => s.Name == settings.Counter && s.IsValid && s.Length is >= 2 and <= 16);
            var checksum = settings.Method == ChecksumMethod.None ? null
                : message.Signals.FirstOrDefault(s => s.Name == settings.Checksum && s.IsValid && s.Length <= 8);
            if (counter != null || checksum != null) _entries[message.Key] = new Entry(message, counter, checksum);
        }
    }

    /// <summary>False if no message has one of the signals, so there is nothing to check.</summary>
    public bool IsUseful => _entries.Count > 0;

    public IntegritySnapshot Snapshot()
    {
        lock (_gate)
        {
            return new IntegritySnapshot(
                [.. _entries.Values.Where(e => e.Checked > 0).OrderBy(e => e.Key).Select(e => new MessageIntegrity(
                    e.Key, e.Checked, e.Counter != null, e.Checksum != null, e.Missing, e.Repeated, e.ChecksumErrors, e.Interruptions))],
                [.. _events], _eventCount);
        }
    }

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        lock (_gate)
        {
            foreach (ref readonly var frame in frames)
                if (!frame.IsTransmitted && !frame.IsError && !frame.IsRemote && _entries.TryGetValue(frame.Key, out var entry))
                    Check(entry, frame);
        }
    }

    private void Check(Entry entry, in CanFrame frame)
    {
        entry.Checked++;
        if (entry.Checksum is { } checksum && checksum.RequiredBytes <= frame.Length
            && checksum.ExtractRaw(frame.Data) != Checksums.Calculate(frame, checksum, _settings.Method, _settings.Start))
        {
            entry.ChecksumErrors++;
            entry.Bad++;
            Report(entry, frame, IntegrityProblem.Checksum, 1);
            return;
        }
        if (entry.Counter is not { } counter || counter.RequiredBytes > frame.Length) return;

        var value = (int)counter.ExtractRaw(frame.Data);
        var (last, elapsed, bad) = (entry.Last, frame.TimeNs - entry.LastNs, entry.Bad);
        (entry.Last, entry.LastNs, entry.Bad) = (value, frame.TimeNs, 0);
        if (last < 0) return;

        var known = entry.Learned >= LearningFrames;
        if (known && elapsed > Math.Max(InterruptionCycles * entry.CycleNs, ShortestInterruptionNs))
        {
            entry.Interruptions++;
            entry.Learned = 0;
            Report(entry, frame, IntegrityProblem.Interrupted, elapsed / 1_000_000);
            return;
        }

        var step = ((value - last) % entry.Values + entry.Values) % entry.Values;
        var cycles = known && entry.CycleNs > 0 ? elapsed / entry.CycleNs : 0;
        if (step == 0 && cycles < entry.Values / 2.0)
        {
            entry.Repeated++;
            Report(entry, frame, IntegrityProblem.Repeated, 1);
            return;
        }
        if (step == 1)
        {
            entry.CycleNs = entry.Learned == 0 ? elapsed : entry.CycleNs + (elapsed - entry.CycleNs) / 16;
            entry.Learned = Math.Min(entry.Learned + 1, LearningFrames);
        }

        // The counter wraps around, so a longer gap may hide whole rounds. The usual cycle time tells how many.
        long missing = step == 0 ? entry.Values - 1 : step - 1;
        missing += entry.Values * Math.Max(0, (long)Math.Round((cycles - 1 - missing) / entry.Values));
        missing = Math.Max(0, missing - bad);
        if (missing == 0) return;
        entry.Missing += missing;
        Report(entry, frame, IntegrityProblem.Missing, missing);
    }

    private void Report(Entry entry, in CanFrame frame, IntegrityProblem problem, long amount)
    {
        _eventCount++;
        if (_events.Count < MaxEvents) _events.Add(new IntegrityEvent(frame.TimeNs, entry.Key, problem, amount));
    }
}
