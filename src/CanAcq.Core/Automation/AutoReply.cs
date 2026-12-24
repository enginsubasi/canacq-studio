using System.Diagnostics;
using CanAcq.Core.Analysis;
using CanAcq.Core.Device;
using CanAcq.Core.Storage;
using CanAcq.Core.Transmit;

namespace CanAcq.Core.Automation;

/// <summary>Sends a frame after a matching frame was received.</summary>
public sealed class ReplyRule
{
    private long _sent;

    public ReplyRule(FrameFilter filter, CanFrame reply, double delayMs)
    {
        if (filter.IsEmpty) throw new ArgumentException("Enter which frame to answer.");
        // Otherwise an echo of the reply would trigger the next reply without end.
        if (filter.Matches(reply)) throw new ArgumentException("The reply must not match the frame it answers.");
        (Filter, Reply, DelayMs) = (filter, reply, delayMs);
    }

    public FrameFilter Filter { get; }
    public CanFrame Reply { get; }
    public double DelayMs { get; }
    public long Sent => Interlocked.Read(ref _sent);
    internal void CountSent() => Interlocked.Increment(ref _sent);
}

/// <summary>Watches received frames and answers them. Works only while transmitting is on.</summary>
public sealed class AutoReply(Measurement measurement, IEnumerable<ReplyRule> rules) : FrameFollower(measurement.Frames, measurement.Frames.Count)
{
    private readonly ReplyRule[] _rules = [.. rules];
    private readonly PriorityQueue<ReplyRule, long> _pending = new();
    private readonly Pacer _pacer = new();

    protected override bool ReactsImmediately => true;

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        if (measurement.TransmitEnabled)
        {
            var now = Stopwatch.GetTimestamp();
            foreach (ref readonly var frame in frames)
            {
                if (frame.IsTransmitted) continue;
                foreach (var rule in _rules)
                    if (rule.Filter.Matches(frame) && _pending.Count < 1000) _pending.Enqueue(rule, now + Pacer.ToTicks(rule.DelayMs / 1000));
            }
        }
        SendDue();
    }

    protected override void OnIdle() => SendDue();

    protected override void OnStopped() => _pacer.Dispose();

    private void SendDue()
    {
        // Replies due soon are waited for here, which is more precise than the next wake-up.
        while (_pending.TryPeek(out var rule, out var due) && due - Stopwatch.GetTimestamp() < Pacer.ToTicks(0.005))
        {
            _pending.Dequeue();
            if (!measurement.TransmitEnabled) continue;
            _pacer.WaitForSlot(due);
            try
            {
                measurement.Send(rule.Reply);
                rule.CountSent();
            }
            catch (InvalidOperationException) { /* Transmitting was switched off in between. */ }
        }
    }
}
