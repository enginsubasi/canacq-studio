using System.Diagnostics;
using CanAcq.Core.Analysis;
using CanAcq.Core.Device;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Transmit;

/// <summary>
/// Sends the frames of a recording with their original spacing. Frames closer together than the adapter
/// accepts are spread out, so dense recordings fall behind; <see cref="DelayMs"/> tells how much.
/// </summary>
public sealed class FrameReplayer(Measurement measurement, PagedStore<CanFrame> frames, FrameFilter filter, double speed = 1, bool repeat = false) : IDisposable
{
    private readonly CancellationTokenSource _cancel = new();
    private Thread? _thread;
    private long _sent;
    private double _delayMs;

    public long Sent => Interlocked.Read(ref _sent);
    public double DelayMs => Volatile.Read(ref _delayMs);

    /// <summary>Progress through the recording from 0 to 1.</summary>
    public double Progress { get; private set; }

    public bool IsFinished { get; private set; }
    public Exception? Failure { get; private set; }

    public void Start()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(speed);
        _thread = new Thread(Run) { IsBackground = true, Name = "CAN replay", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _thread?.Join();
    }

    private void Run()
    {
        try
        {
            do SendAll(); while (repeat && Sent > 0 && !_cancel.IsCancellationRequested && measurement.TransmitEnabled);
        }
        catch (Exception e) { Failure = e; }
        IsFinished = true;
    }

    private void SendAll()
    {
        using var pacer = new Pacer();
        var buffer = new CanFrame[1024];
        long position = 0, firstNs = -1, startTicks = pacer.StartTicks;
        while (frames.Read(position, buffer) is var count and > 0)
        {
            foreach (var frame in buffer.AsSpan(0, count).ToArray())
            {
                position++;
                if (frame.IsError || !filter.Matches(frame)) continue;
                var isFirst = firstNs < 0;
                if (isFirst) firstNs = frame.TimeNs;
                var due = startTicks + Pacer.ToTicks((frame.TimeNs - firstNs) / 1e9 / speed);
                Volatile.Write(ref _delayMs, pacer.WaitForSlot(due, _cancel.Token) * 1000);
                if (_cancel.IsCancellationRequested || !measurement.TransmitEnabled) return;
                measurement.Send(frame with { Flags = frame.Flags & (FrameFlags.Extended | FrameFlags.Remote), Channel = 0 });
                // The first send can take several milliseconds. Later frames keep their distance to it instead of catching up.
                if (isFirst) startTicks = Stopwatch.GetTimestamp();
                Interlocked.Increment(ref _sent);
                Progress = (double)position / frames.Count;
            }
        }
        Progress = 1;
    }
}
