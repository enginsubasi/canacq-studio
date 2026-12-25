using System.Text.Json;
using CanAcq.Core.Databases;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Analysis;

/// <summary>
/// The frames of one live measurement or one opened recording, with everything computed from them.
/// Its files are deleted when it is disposed; files left by a crash can be recovered.
/// </summary>
public sealed class Dataset : IDisposable
{
    private sealed record Metadata(string Name, DateTime? StartedAt, int BitsPerSecond);

    private const string FrameExtension = ".frames";
    private readonly string _folder;
    private readonly string _baseName;
    private readonly Dictionary<(uint Key, string Signal), SignalSampler> _samplers = [];
    private readonly Dictionary<string, ExpressionSampler> _expressions = [];
    private int _indexNumber;

    private Dataset(string folder, string baseName, PagedStore<CanFrame> frames, Metadata metadata, bool sentFramesUseBus)
    {
        _folder = folder;
        _baseName = baseName;
        Frames = frames;
        Name = metadata.Name;
        StartedAt = metadata.StartedAt;
        BitsPerSecond = metadata.BitsPerSecond;
        Statistics = new BusStatistics(frames, metadata.BitsPerSecond, sentFramesUseBus);
        Statistics.Start();
    }

    public string Name { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public int BitsPerSecond { get; }
    public PagedStore<CanFrame> Frames { get; }
    public BusStatistics Statistics { get; }

    /// <summary>Positions of the frames matching the current filter, or null if all frames match.</summary>
    public FilteredIndex? FilterIndex { get; private set; }

    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CANAcqStudio", "sessions");

    public static Dataset Create(string folder, string name, int bitsPerSecond, DateTime? startedAt, bool sentFramesUseBus = true)
    {
        Directory.CreateDirectory(folder);
        var baseName = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        var frames = PagedStore<CanFrame>.Create(Path.Combine(folder, baseName + FrameExtension));
        var dataset = new Dataset(folder, baseName, frames, new Metadata(name, startedAt, bitsPerSecond), sentFramesUseBus);
        dataset.SaveMetadata();
        return dataset;
    }

    /// <summary>Lists files left by a session that did not end normally, newest first. Files in use are not listed.</summary>
    public static IReadOnlyList<string> FindInterrupted(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return [.. Directory.GetFiles(folder, "*" + FrameExtension).Where(IsUnused).OrderDescending()];

        static bool IsUnused(string path)
        {
            try
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public static Dataset Recover(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var baseName = Path.GetFileNameWithoutExtension(path);
        Metadata? metadata = null;
        try { metadata = JsonSerializer.Deserialize<Metadata>(File.ReadAllText(Path.Combine(folder, baseName + ".json"))); }
        catch (Exception e) when (e is IOException or JsonException) { /* The frames are still usable without it. */ }
        return new Dataset(folder, baseName, PagedStore<CanFrame>.Open(path, deleteOnDispose: true),
            metadata ?? new Metadata("Recovered measurement", null, 500_000), true);
    }

    public static void Discard(string path)
    {
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*"))
            File.Delete(file);
    }

    public void Describe(string name, DateTime? startedAt)
    {
        Name = name;
        StartedAt = startedAt;
        SaveMetadata();
    }

    public void SetFilter(FrameFilter filter)
    {
        FilterIndex?.Dispose();
        FilterIndex = null;
        if (filter.IsEmpty) return;
        FilterIndex = new FilteredIndex(Frames, filter, Path.Combine(_folder, $"{_baseName}.index{_indexNumber++}"));
        FilterIndex.Start();
    }

    /// <summary>Checks of counters and checksums, or null if no message has such signals.</summary>
    public IntegrityMonitor? Integrity { get; private set; }

    /// <summary>Checks all frames from the first one on with these settings.</summary>
    public void CheckIntegrity(DatabaseSet databases, IntegritySettings settings)
    {
        Integrity?.Dispose();
        var monitor = new IntegrityMonitor(Frames, databases, settings);
        Integrity = monitor.IsUseful ? monitor : null;
        Integrity?.Start();
    }

    /// <summary>Returns the samples of a signal, starting to collect them from the first frame if needed.</summary>
    public SignalSampler Watch(MessageDefinition message, SignalDefinition signal)
    {
        var key = (message.Key, signal.Name);
        if (_samplers.TryGetValue(key, out var existing))
        {
            if (ReferenceEquals(existing.Signal, signal)) return existing;
            existing.Dispose();
        }
        var sampler = new SignalSampler(Frames, message, signal);
        sampler.Start();
        return _samplers[key] = sampler;
    }

    public void Unwatch(MessageDefinition message, SignalDefinition signal)
    {
        if (_samplers.Remove((message.Key, signal.Name), out var sampler)) sampler.Dispose();
    }

    /// <summary>Returns the values of a formula, computed from the first frame on.</summary>
    public ExpressionSampler Watch(Expression expression)
    {
        if (_expressions.TryGetValue(expression.Text, out var existing))
        {
            if (existing.Expression.Inputs.SequenceEqual(expression.Inputs)) return existing;
            existing.Dispose();
        }
        var sampler = new ExpressionSampler(Frames, expression);
        sampler.Start();
        return _expressions[expression.Text] = sampler;
    }

    public void Unwatch(Expression expression)
    {
        if (_expressions.Remove(expression.Text, out var sampler)) sampler.Dispose();
    }

    public void Dispose()
    {
        foreach (var sampler in _samplers.Values) sampler.Dispose();
        _samplers.Clear();
        foreach (var sampler in _expressions.Values) sampler.Dispose();
        _expressions.Clear();
        FilterIndex?.Dispose();
        Integrity?.Dispose();
        Statistics.Dispose();
        Frames.Dispose();
        File.Delete(Path.Combine(_folder, _baseName + ".json"));
    }

    private void SaveMetadata() => File.WriteAllText(
        Path.Combine(_folder, _baseName + ".json"),
        JsonSerializer.Serialize(new Metadata(Name, StartedAt, BitsPerSecond)));
}
