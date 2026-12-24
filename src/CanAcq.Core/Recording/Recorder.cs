using CanAcq.Core.Storage;

namespace CanAcq.Core.Recording;

/// <summary>Writes frames in one file format. Used by one thread at a time.</summary>
public interface IRecordingWriter : IDisposable
{
    void Write(ReadOnlySpan<CanFrame> frames);
    void Flush();
}

/// <param name="StartedAt">When the recording was made, if the file says so.</param>
/// <param name="SkippedEntries">Entries that are not classic CAN frames or could not be read.</param>
public sealed record RecordingInfo(DateTime? StartedAt, long Frames, long SkippedEntries);

/// <summary>Writes a running measurement to a file without delaying it.</summary>
public sealed class Recorder(PagedStore<CanFrame> frames, IRecordingWriter writer, long start = 0) : FrameFollower(frames, start)
{
    private DateTime _nextFlush;

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        writer.Write(frames);
        FlushIfDue();
    }

    protected override void OnIdle() => FlushIfDue();

    protected override void OnStopped() => writer.Dispose();

    private void FlushIfDue()
    {
        if (DateTime.UtcNow < _nextFlush) return;
        writer.Flush();
        _nextFlush = DateTime.UtcNow.AddSeconds(1);
    }
}
