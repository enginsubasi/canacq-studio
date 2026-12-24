using CanAcq.Core.Recording.Mdf;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Recording;

/// <summary>A file format for recordings, chosen by file extension.</summary>
public sealed record RecordingFormat(
    string Name, string Extension,
    Func<string, DateTime, IRecordingWriter> CreateWriter,
    Func<string, PagedStore<CanFrame>, IProgress<double>?, CancellationToken, RecordingInfo> Read)
{
    /// <summary>All formats, the default first.</summary>
    public static IReadOnlyList<RecordingFormat> All { get; } =
    [
        new("ASAM MDF 4", ".mf4", (path, start) => new MdfWriter(path, start), MdfReader.Read),
        new("Vector ASCII log", ".asc", (path, start) => new AscWriter(path, start), AscReader.Read),
        new("Vector binary log", ".blf", (path, start) => new BlfWriter(path, start), BlfReader.Read),
    ];

    public static RecordingFormat ForFile(string path) =>
        All.FirstOrDefault(f => path.EndsWith(f.Extension, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException($"'{Path.GetExtension(path)}' is not a supported recording format. Use {string.Join(", ", All.Select(f => f.Extension))}.");
}
