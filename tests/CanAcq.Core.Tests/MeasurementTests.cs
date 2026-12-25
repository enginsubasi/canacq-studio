using CanAcq.Core.Analysis;
using CanAcq.Core.Device;
using CanAcq.Core.Protocol;
using CanAcq.Core.Storage;
using CanAcq.Core.Transmit;

namespace CanAcq.Core.Tests;

[Collection(TimingCollection.Name), Trait("Category", "Timing")]
public sealed class MeasurementTests : IDisposable
{
    private readonly PagedStore<CanFrame> _store =
        PagedStore<CanFrame>.Create(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

    public void Dispose() => _store.Dispose();

    private static CanFrame Numbered(long n) => CanFrame.Create((uint)(0x100 + n % 50), BitConverter.GetBytes(n));

    private static void WaitFor(Func<bool> condition, int seconds = 10) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(seconds)), "Timed out.");

    [Theory]
    [InlineData(4_300)]
    [InlineData(21_000)]
    public void Stores_every_frame_in_order_at_full_load(int rate)
    {
        var total = rate * 3L / 2;
        using var measurement = new Measurement(new SimulatedLink(Numbered, rate, total), new AdapterConfig(), _store);
        using var statistics = new BusStatistics(_store, 500_000);
        measurement.Start();
        statistics.Start();
        WaitFor(() => _store.Count >= total);
        measurement.Stop();
        Assert.Equal(total, _store.Count);
        var buffer = new CanFrame[1000];
        long last = 0;
        for (long i = 0; i < total;)
        {
            var count = _store.Read(i, buffer);
            for (var k = 0; k < count; k++, i++)
            {
                Assert.Equal((ulong)i, buffer[k].Data);
                Assert.True(buffer[k].TimeNs >= last);
                last = buffer[k].TimeNs;
            }
        }
        Assert.True(statistics.WaitUntilCaughtUp(TimeSpan.FromSeconds(5)));
        Assert.Equal(total, statistics.Snapshot(last).Total);
    }

    [Fact]
    public void Precise_timing_is_available_on_windows() => Assert.Equal(OperatingSystem.IsWindows(), ProcessTiming.KeepPrecise());

    [Fact]
    public void Sends_the_configuration_first_and_starts_without_transmit()
    {
        var link = new SimulatedLink(Numbered, 0);
        var config = new AdapterConfig();
        using var measurement = new Measurement(link, config, _store);
        measurement.Start();
        Assert.Equal(config.ToBytes(), Assert.Single(link.Writes));
        Assert.False(measurement.TransmitEnabled);
        Assert.Throws<InvalidOperationException>(() => measurement.TransmitEnabled = true);
        Assert.Throws<InvalidOperationException>(() => measurement.Send(Numbered(1)));
    }

    [Fact]
    public void Unplugging_ends_the_measurement_and_keeps_the_data()
    {
        var link = new SimulatedLink(Numbered, 1000);
        using var measurement = new Measurement(link, new AdapterConfig { Mode = CanMode.LoopbackSilent }, _store);
        Exception? reason = null;
        var stops = 0;
        measurement.Stopped += e => { reason = e; Interlocked.Increment(ref stops); };
        measurement.Start();
        measurement.TransmitEnabled = true;
        WaitFor(() => _store.Count > 50);
        link.Unplug();
        WaitFor(() => stops > 0);
        measurement.Stop();
        Assert.IsType<IOException>(reason);
        Assert.Equal(1, stops);
        Assert.False(measurement.IsRunning);
        Assert.False(measurement.TransmitEnabled);
        Assert.True(_store.Count > 50);
    }

    [Fact]
    public void Periodic_and_manual_frames_are_sent_and_recorded()
    {
        var link = new SimulatedLink(Numbered, 0);
        using var measurement = new Measurement(link, new AdapterConfig { Mode = CanMode.LoopbackSilent }, _store);
        using var scheduler = new TransmitScheduler(measurement);
        var periodic = new TransmitItem { Frame = CanFrame.Create(0x10, [1]), PeriodMs = 10, Active = true };
        var inactive = new TransmitItem { Frame = CanFrame.Create(0x11, [2]), PeriodMs = 10 };
        measurement.Start();
        scheduler.SetItems([periodic, inactive]);
        scheduler.Start();
        Thread.Sleep(50);
        Assert.Equal(0, periodic.Sent);
        measurement.TransmitEnabled = true;
        Thread.Sleep(500);
        scheduler.SendOnce(inactive);
        WaitFor(() => inactive.Sent == 1);
        measurement.TransmitEnabled = false;
        Assert.InRange(periodic.Sent, 40, 60);
        WaitFor(() => _store.Count >= 2 * (periodic.Sent + 1));
        var frames = new CanFrame[1000];
        var count = _store.Read(0, frames);
        Assert.Equal(count / 2, frames.Take(count).Count(f => f.IsTransmitted));
    }

    [Fact]
    public void Nothing_is_sent_while_the_device_settles()
    {
        using var measurement = new Measurement(
            new SimulatedLink(Numbered, 0) { SettleTime = TimeSpan.FromMilliseconds(120) }, new AdapterConfig { Mode = CanMode.LoopbackSilent }, _store);
        measurement.Start();
        measurement.TransmitEnabled = true;
        measurement.Send(Numbered(1));
        measurement.Stop();
        Assert.InRange(_store[0].TimeNs / 1e6, 120, 200);
    }

    [Fact]
    public void Frames_received_before_the_device_settled_are_ignored()
    {
        using var measurement = new Measurement(
            new SimulatedLink(Numbered, 1000) { SettleTime = TimeSpan.FromMilliseconds(120) }, new AdapterConfig(), _store);
        measurement.Start();
        WaitFor(() => _store.Count > 50);
        measurement.Stop();
        // The simulation produces one numbered frame per millisecond from the start.
        Assert.True(_store[0].Data > 50, $"The first stored frame is number {_store[0].Data}.");
        Assert.True(_store[0].TimeNs >= 110_000_000);
        Assert.Empty(measurement.LinkProblems);
    }

    [Fact]
    public void Remembers_when_the_serial_connection_lost_data()
    {
        var link = new LossyLink();
        using var measurement = new Measurement(link, new AdapterConfig(), _store);
        measurement.Start();
        Thread.Sleep(100);
        link.Overruns = 2;
        WaitFor(() => measurement.LinkProblems.Count == 1);
        link.Damage();
        WaitFor(() => measurement.LinkProblems.Count == 2);
        measurement.Stop();
        var problems = measurement.LinkProblems;
        Assert.Equal((LinkProblemKind.Overrun, 2L), (problems[0].Kind, problems[0].Amount));
        Assert.True(problems[0].TimeNs >= 90_000_000);
        Assert.Equal((LinkProblemKind.DamagedPacket, 1L), (problems[1].Kind, problems[1].Amount));
    }

    private sealed class LossyLink : IByteLink
    {
        private volatile bool _damage;
        private long _overruns;

        public string Name => "Lossy";
        public double NsPerByte => 5000;
        public long Overruns { get => Interlocked.Read(ref _overruns); set => Interlocked.Exchange(ref _overruns, value); }
        public double BufferLevel => 0;
        public TimeSpan SettleTime => TimeSpan.Zero;

        public void Damage() => _damage = true;
        public void Open() { }
        public void Write(ReadOnlySpan<byte> bytes) { }
        public void Dispose() { }

        public int Read(byte[] buffer)
        {
            Thread.Sleep(1);
            if (!_damage) return 0;
            _damage = false;
            // A standard frame with one data byte whose end byte is wrong.
            byte[] packet = [0xAA, 0xC1, 0x23, 0x01, 0x11, 0x00];
            packet.CopyTo(buffer, 0);
            return packet.Length;
        }
    }

    [Fact]
    public void Independent_senders_share_the_minimum_gap()
    {
        using var measurement = new Measurement(
            new SimulatedLink(Numbered, 0), new AdapterConfig { Mode = CanMode.LoopbackSilent }, _store);
        measurement.Start();
        measurement.TransmitEnabled = true;
        Parallel.For(0, 4, _ => { for (var i = 0; i < 50; i++) measurement.Send(Numbered(i)); });
        measurement.Stop();
        var frames = new CanFrame[_store.Count];
        _store.Read(0, frames);
        var sent = frames.Where(f => f.IsTransmitted).ToArray();
        Assert.Equal(200, sent.Length);
        Assert.All(sent.Zip(sent.Skip(1)), p => Assert.True(p.Second.TimeNs - p.First.TimeNs >= Measurement.MinimumPause.TotalNanoseconds - 1000));
    }

    [Fact]
    public void An_overloaded_list_keeps_the_gap_and_reports_missed_cycles()
    {
        using var measurement = new Measurement(
            new SimulatedLink(Numbered, 0), new AdapterConfig { Mode = CanMode.LoopbackSilent }, _store);
        using var scheduler = new TransmitScheduler(measurement);
        measurement.Start();
        scheduler.SetItems(Enumerable.Range(0, 10).Select(i =>
            new TransmitItem { Frame = CanFrame.Create((uint)i, []), PeriodMs = 1, Active = true }));
        scheduler.Start();
        measurement.TransmitEnabled = true;
        Thread.Sleep(300);
        measurement.TransmitEnabled = false;
        measurement.Stop();
        var frames = new CanFrame[5000];
        var count = _store.Read(0, frames);
        var sent = frames.Take(count).Where(f => f.IsTransmitted).ToArray();
        Assert.True(scheduler.Missed > 0);
        Assert.All(sent.Zip(sent.Skip(1)), p => Assert.True(p.Second.TimeNs - p.First.TimeNs >= Measurement.MinimumPause.TotalNanoseconds - 1000));
        Assert.True(sent.Select(f => f.Id).Distinct().Count() == 10, "Every message gets its turn.");
    }
}

public class FrameBitsTests
{
    [Fact]
    public void Matches_the_frame_length_without_stuffing_plus_stuff_bits()
    {
        // 0x555 with an alternating payload hardly needs stuffing; all zeros needs a lot.
        var alternating = FrameBits.Count(CanFrame.Create(0x555, [0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55]));
        var zeros = FrameBits.Count(CanFrame.Create(0, new byte[8]));
        Assert.InRange(alternating, 111, 114);
        Assert.InRange(zeros, 125, 135);
        Assert.InRange(FrameBits.Count(CanFrame.Create(0x1ABCDEF, new byte[] { 1 }, FrameFlags.Extended)), 75, 93);
    }

    [Fact]
    public void Remote_frames_count_no_data() =>
        Assert.InRange(FrameBits.Count(CanFrame.CreateRemote(0x555, 8)), 47, 56);
}

public sealed class StatisticsTests : IDisposable
{
    private readonly PagedStore<CanFrame> _store =
        PagedStore<CanFrame>.Create(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

    public void Dispose() => _store.Dispose();

    [Fact]
    public void Computes_rate_cycle_and_load()
    {
        const long ms = 1_000_000;
        for (var i = 0; i < 300; i++)
            _store.Append([CanFrame.Create(0x100, new byte[8], timeNs: i * 10 * ms + (i == 150 ? 3 * ms : 0))]);
        using var statistics = new BusStatistics(_store, 500_000);
        statistics.Start();
        Assert.True(statistics.WaitUntilCaughtUp(TimeSpan.FromSeconds(5)));
        var snapshot = statistics.Snapshot(3_000 * ms);
        var message = Assert.Single(snapshot.Messages);
        Assert.Equal(300, message.Count);
        Assert.Equal(100, message.Rate);
        Assert.Equal(7, message.MinCycleMs, 6);
        Assert.Equal(13, message.MaxCycleMs, 6);
        Assert.Equal(10, message.AverageCycleMs, 6);
        Assert.Equal(100.0 * FrameBits.Count(message.Last) / 500_000, snapshot.BusLoad, 6);
        Assert.Equal(0, statistics.Snapshot(9_000 * ms).FramesPerSecond);
    }

    [Fact]
    public void Keeps_directions_and_id_formats_apart()
    {
        _store.Append([
            CanFrame.Create(0x10, []), CanFrame.Create(0x10, [], FrameFlags.Extended),
            CanFrame.Create(0x10, [], FrameFlags.Transmitted)]);
        using var statistics = new BusStatistics(_store, 500_000);
        statistics.Start();
        Assert.True(statistics.WaitUntilCaughtUp(TimeSpan.FromSeconds(5)));
        Assert.Equal(3, statistics.Snapshot(0).Messages.Count);
    }
}
