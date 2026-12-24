using System.Diagnostics;
using System.Runtime.InteropServices;
using CanAcq.Core.Device;

namespace CanAcq.Core.Transmit;

/// <summary>One entry of the transmit list.</summary>
public sealed class TransmitItem
{
    private readonly object _gate = new();
    private CanFrame _frame;
    private long _sent;

    /// <summary>May be changed while the scheduler is running.</summary>
    public required CanFrame Frame
    {
        get { lock (_gate) return _frame; }
        set { lock (_gate) _frame = value; }
    }

    /// <summary>Zero for messages that are only sent by hand.</summary>
    public double PeriodMs { get; set; }

    public bool Active { get; set; }
    public string Name { get; set; } = "";
    public long Sent => Interlocked.Read(ref _sent);

    /// <summary>Supplies changing content for each transmission. Null sends <see cref="Frame"/> as is.</summary>
    public Func<TransmitItem, CanFrame>? Content { get; set; }

    internal long NextTicks;
    internal void CountSent() => Interlocked.Increment(ref _sent);
}

/// <summary>
/// Sends periodic and manual frames from one thread. Frames are spaced evenly because the adapter
/// silently drops frames that arrive in groups; see docs/device/protocol.md.
/// </summary>
public sealed partial class TransmitScheduler : IDisposable
{
    public static readonly TimeSpan MinimumGap = TimeSpan.FromMicroseconds(600);

    private readonly Measurement _measurement;
    private readonly Thread _thread;
    private readonly object _gate = new();
    private readonly List<TransmitItem> _items = [];
    private readonly Queue<(TransmitItem? Item, CanFrame Frame)> _manual = new();
    private volatile bool _stopping;
    private long _missed;

    public TransmitScheduler(Measurement measurement)
    {
        _measurement = measurement;
        _thread = new Thread(Run) { IsBackground = true, Name = "CAN transmit", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Periodic transmissions skipped because the list asks for more than the adapter can take.</summary>
    public long Missed => Interlocked.Read(ref _missed);

    public Exception? Failure { get; private set; }

    public void Start() => _thread.Start();

    public void SetItems(IEnumerable<TransmitItem> items)
    {
        lock (_gate)
        {
            _items.Clear();
            _items.AddRange(items);
        }
    }

    public void SendOnce(TransmitItem item)
    {
        lock (_gate) _manual.Enqueue((item, item.Content?.Invoke(item) ?? item.Frame));
    }

    public void SendOnce(CanFrame frame)
    {
        lock (_gate) _manual.Enqueue((null, frame));
    }

    public void Dispose()
    {
        _stopping = true;
        if (_thread.IsAlive) _thread.Join();
    }

    private void Run()
    {
        var gap = (long)(MinimumGap.TotalSeconds * Stopwatch.Frequency);
        using var resolution = new TimerResolution();
        var earliest = 0L;
        while (!_stopping)
        {
            if (!_measurement.TransmitEnabled)
            {
                lock (_gate)
                {
                    _manual.Clear();
                    foreach (var item in _items) item.NextTicks = 0;
                }
                Thread.Sleep(5);
                continue;
            }

            var (next, frame, due) = TakeNext(Stopwatch.GetTimestamp());
            if (frame is null)
            {
                WaitUntil(Math.Min(due, Stopwatch.GetTimestamp() + Stopwatch.Frequency / 200));
                continue;
            }
            WaitUntil(earliest);
            try
            {
                _measurement.Send(frame.Value);
                next?.CountSent();
            }
            catch (InvalidOperationException) { /* Transmitting was switched off in between. */ }
            catch (Exception e)
            {
                Failure = e;
                _measurement.TransmitEnabled = false;
            }
            earliest = Stopwatch.GetTimestamp() + gap;
        }
    }

    /// <summary>Returns a frame to send now, or the time the next one is due.</summary>
    private (TransmitItem? Item, CanFrame? Frame, long Due) TakeNext(long now)
    {
        lock (_gate)
        {
            if (_manual.TryDequeue(out var manual)) return (manual.Item, manual.Frame, now);
            TransmitItem? next = null;
            foreach (var item in _items)
            {
                if (!item.Active || item.PeriodMs <= 0)
                {
                    item.NextTicks = 0;
                    continue;
                }
                if (item.NextTicks == 0) item.NextTicks = now;
                if (next == null || item.NextTicks < next.NextTicks) next = item;
            }
            if (next == null) return (null, null, long.MaxValue);
            if (next.NextTicks > now) return (null, null, next.NextTicks);
            var period = Math.Max(1, (long)(next.PeriodMs / 1000 * Stopwatch.Frequency));
            next.NextTicks += period;
            if (next.NextTicks < now)
            {
                var late = (now - next.NextTicks) / period + 1;
                Interlocked.Add(ref _missed, late);
                next.NextTicks += late * period;
            }
            return (next, next.Content?.Invoke(next) ?? next.Frame, now);
        }
    }

    private static void WaitUntil(long ticks)
    {
        while (true)
        {
            var remainingMs = (ticks - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
            if (remainingMs <= 0) return;
            if (remainingMs > 2.5) Thread.Sleep((int)(remainingMs - 2));
            else Thread.SpinWait(50);
        }
    }

    /// <summary>Windows sleeps in steps of about 15 ms unless a finer resolution is requested.</summary>
    private sealed partial class TimerResolution : IDisposable
    {
        public TimerResolution()
        {
            if (OperatingSystem.IsWindows()) _ = TimeBeginPeriod(1);
        }

        public void Dispose()
        {
            if (OperatingSystem.IsWindows()) _ = TimeEndPeriod(1);
        }

        [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static partial uint TimeBeginPeriod(uint milliseconds);

        [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static partial uint TimeEndPeriod(uint milliseconds);
    }
}
