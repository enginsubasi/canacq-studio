using CanAcq.Core.Device;
using CanAcq.Core.Protocol;
using CanAcq.Core.Transmit;
using Xunit.Abstractions;

namespace CanAcq.Core.Tests;

/// <summary>
/// Runs only when CANACQ_HARDWARE_PORT names a port with an adapter. Uses only mode 0x03,
/// loopback and silent, so nothing reaches a connected bus.
/// </summary>
[Collection(TimingCollection.Name), Trait("Category", "Timing")]
public sealed class HardwareTests(ITestOutputHelper output) : IDisposable
{
    private static readonly string? Port = Environment.GetEnvironmentVariable("CANACQ_HARDWARE_PORT");
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Adapter_returns_every_evenly_spaced_frame()
    {
        if (string.IsNullOrEmpty(Port)) return;
        var store = _temp.Store();
        using var measurement = new Measurement(
            new SerialLink(Port), new AdapterConfig { Mode = CanMode.LoopbackSilent, AutoRetransmit = false }, store);
        using var scheduler = new TransmitScheduler(measurement);
        measurement.Start();
        long number = 0;
        var items = new[] { 1.0, 2.0, 5.0, 10.0 }.Select((period, i) => new TransmitItem
        {
            Frame = CanFrame.Create((uint)(0x100 + i), []), PeriodMs = period, Active = true,
            Content = item => CanFrame.Create(item.Frame.Id, BitConverter.GetBytes(number++), i == 2 ? FrameFlags.Extended : FrameFlags.None),
        }).ToArray();
        scheduler.SetItems(items);
        scheduler.Start();
        measurement.TransmitEnabled = true;
        Thread.Sleep(3000);
        measurement.TransmitEnabled = false;
        Thread.Sleep(300);
        measurement.Stop();

        var frames = new CanFrame[store.Count];
        for (long at = 0; at < frames.Length;) at += store.Read(at, frames.AsSpan((int)at));
        var sent = frames.Where(f => f.IsTransmitted).ToArray();
        var received = frames.Where(f => !f.IsTransmitted).ToArray();
        output.WriteLine($"sent {sent.Length}, received {received.Length}, missed {scheduler.Missed}, {measurement.Health}");
        Assert.True(sent.Length > 4000, $"Only {sent.Length} frames were sent.");
        Assert.Equal(sent.Select(f => (f.Key, f.Data)), received.Select(f => (f.Key, f.Data)));
        Assert.Equal(0, measurement.Health.DamagedPackets);
        var delays = sent.Zip(received, (s, r) => (r.TimeNs - s.TimeNs) / 1e6).Order().ToArray();
        output.WriteLine($"round trip ms: median {delays[delays.Length / 2]:F2}, 99% {delays[delays.Length * 99 / 100]:F2}, max {delays[^1]:F2}");
    }
}
