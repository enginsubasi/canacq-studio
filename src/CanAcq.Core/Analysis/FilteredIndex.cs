using CanAcq.Core.Storage;

namespace CanAcq.Core.Analysis;

/// <summary>Collects the positions of matching frames, on disk like the frames themselves.</summary>
public sealed class FilteredIndex : FrameFollower
{
    private readonly FrameFilter _filter;
    private readonly PagedStore<long> _positions;
    private readonly List<long> _matches = [];

    public FilteredIndex(PagedStore<CanFrame> frames, FrameFilter filter, string path) : base(frames)
    {
        _filter = filter;
        _positions = PagedStore<long>.Create(path);
    }

    public PagedStore<long> Positions => _positions;

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        _matches.Clear();
        for (var i = 0; i < frames.Length; i++)
            if (_filter.Matches(frames[i])) _matches.Add(Position + i);
        _positions.Append(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_matches));
    }

    protected override void OnStopped() => _positions.Dispose();
}
