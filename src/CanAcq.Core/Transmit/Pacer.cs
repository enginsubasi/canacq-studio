using System.Diagnostics;
using System.Runtime.InteropServices;
using CanAcq.Core.Device;

namespace CanAcq.Core.Transmit;

/// <summary>Waits precisely and keeps the minimum gap between frames that the adapter needs.</summary>
internal sealed partial class Pacer : IDisposable
{
    private static readonly long Gap = ToTicks(Measurement.MinimumSendGap.TotalSeconds);
    private long _earliest;

    public Pacer()
    {
        // Windows sleeps in steps of about 15 ms unless a finer resolution is requested.
        if (OperatingSystem.IsWindows()) _ = TimeBeginPeriod(1);
        StartTicks = Stopwatch.GetTimestamp();
    }

    public long StartTicks { get; }

    public static long ToTicks(double seconds) => (long)(seconds * Stopwatch.Frequency);

    /// <summary>Waits until a time, and for the gap after the previous slot. Returns how late the slot is, in seconds.</summary>
    public double WaitForSlot(long dueTicks, CancellationToken cancel = default)
    {
        WaitUntil(Math.Max(dueTicks, _earliest), cancel);
        var now = Stopwatch.GetTimestamp();
        _earliest = now + Gap;
        return Math.Max(0, (now - dueTicks) / (double)Stopwatch.Frequency);
    }

    public static void WaitUntil(long ticks, CancellationToken cancel = default)
    {
        while (!cancel.IsCancellationRequested)
        {
            var remainingMs = (ticks - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
            if (remainingMs <= 0) return;
            if (remainingMs > 2.5) Thread.Sleep((int)Math.Min(100, remainingMs - 2));
            else Thread.SpinWait(50);
        }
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
