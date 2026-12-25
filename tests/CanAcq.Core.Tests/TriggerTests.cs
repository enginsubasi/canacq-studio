using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;
using CanAcq.Core.Protocol;
using CanAcq.Core.Recording;
using CanAcq.Core.Storage;
using CanAcq.Core.Transmit;

namespace CanAcq.Core.Tests;

[Collection(TimingCollection.Name), Trait("Category", "Timing")]
public sealed class TriggerTests : IDisposable
{
    private const long Ms = 1_000_000;
    private static readonly DatabaseSet Databases = new([CanDatabase.Parse(DatabaseTests.Sample)]);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private sealed class ListWriter : IRecordingWriter
    {
        public List<CanFrame> Frames { get; } = [];
        public void Write(ReadOnlySpan<CanFrame> frames) => Frames.AddRange(frames);
        public void Flush() { }
        public void Dispose() { }
    }

    private (List<CanFrame> Written, IReadOnlyList<TriggerEvent> Events) Record(PagedStore<CanFrame> store, params TriggerDefinition[] triggers)
    {
        var writer = new ListWriter();
        using var recorder = new TriggeredRecorder(store, writer, triggers.Select(t => new TriggerEvaluator(t, Databases)));
        recorder.Start();
        recorder.Complete();
        Assert.Null(recorder.Failure);
        return (writer.Frames, recorder.Events);
    }

    /// <summary>One frame per millisecond; torque rises above 50 at the given times for 5 ms.</summary>
    private PagedStore<CanFrame> Traffic(int count, params int[] peaks) => _temp.Store([.. Enumerable.Range(0, count).Select(i =>
        CanFrame.Create(0x100, BitConverter.GetBytes((short)(peaks.Any(p => i >= p && i < p + 5) ? 1000 : i % 100)), timeNs: i * Ms))]);

    [Fact]
    public void Records_the_time_around_a_condition()
    {
        var (written, events) = Record(Traffic(20_000, 9_000), new TriggerDefinition { Text = "Torque > 50", BeforeMs = 100, AfterMs = 50 });
        Assert.Equal(9_000 * Ms, Assert.Single(events).TimeNs);
        Assert.Equal(Enumerable.Range(8_900, 151).Select(i => i * Ms), written.Select(f => f.TimeNs));
    }

    [Fact]
    public void Joins_overlapping_sections_without_duplicates()
    {
        var (written, events) = Record(Traffic(20_000, 5_000, 5_120, 15_000), new TriggerDefinition { Text = "Torque > 50", BeforeMs = 100, AfterMs = 100 });
        Assert.Equal(3, events.Count);
        var times = written.Select(f => (int)(f.TimeNs / Ms)).ToArray();
        Assert.Equal(Enumerable.Range(4_900, 321).Concat(Enumerable.Range(14_900, 201)), times);
    }

    [Fact]
    public void Starts_at_the_first_frame_if_there_is_not_enough_before()
    {
        var (written, _) = Record(Traffic(100, 10), new TriggerDefinition { Text = "Torque > 50", BeforeMs = 5000, AfterMs = 0 });
        Assert.Equal(11, written.Count);
    }

    [Fact]
    public void Frame_and_missing_message_triggers_fire()
    {
        var frames = Enumerable.Range(0, 100).Where(i => i is < 40 or > 80).Select(i => CanFrame.Create(0x100, [], timeNs: i * Ms))
            .Concat(Enumerable.Range(0, 100).Select(i => CanFrame.Create(0x200, [], timeNs: i * Ms + 1)))
            .Append(CanFrame.Create(0x7A0, [], timeNs: 90 * Ms + 5)).OrderBy(f => f.TimeNs).ToArray();
        var (_, events) = Record(_temp.Store(frames),
            new TriggerDefinition { Kind = TriggerKind.Frame, Text = "7A0" },
            new TriggerDefinition { Kind = TriggerKind.MissingMessage, Text = "100", LimitMs = 10 });
        Assert.Equal(["100 missing for 10 ms", "Frame 7A0"], events.Select(e => e.Name));
        Assert.InRange(events[0].TimeNs, 49 * Ms, 50 * Ms);
        Assert.Equal(90 * Ms + 5, events[1].TimeNs);
    }

    [Theory]
    [InlineData(TriggerKind.Condition, "Torque >")]
    [InlineData(TriggerKind.Condition, "1 > 0")]
    [InlineData(TriggerKind.Frame, "")]
    [InlineData(TriggerKind.Frame, "Nothing")]
    public void Mistakes_are_explained(TriggerKind kind, string text) =>
        Assert.Throws<ExpressionException>(() => new TriggerEvaluator(new TriggerDefinition { Kind = kind, Text = text }, Databases));

    [Fact]
    public void Replay_keeps_order_spacing_and_the_transmit_switch()
    {
        var recording = _temp.Store([.. Enumerable.Range(0, 200).Select(i => CanFrame.Create((uint)(i % 2 + 1), [(byte)i], FrameFlags.Transmitted, 5_000 * Ms + i * 2 * Ms))]);
        var store = _temp.Store();
        using var measurement = new Measurement(new SimulatedLink(_ => default, 0), new AdapterConfig { Mode = CanMode.LoopbackSilent }, store);
        measurement.Start();
        measurement.TransmitEnabled = true;
        FrameFilter.TryParse("1", Databases, out var filter, out _);
        using (var replayer = new FrameReplayer(measurement, recording, filter, speed: 2))
        {
            replayer.Start();
            Assert.True(SpinWait.SpinUntil(() => replayer.IsFinished, 5000));
            Assert.Null(replayer.Failure);
            Assert.Equal(100, replayer.Sent);
        }
        measurement.Stop();
        var frames = new CanFrame[store.Count];
        store.Read(0, frames);
        var sent = frames.Where(f => f.IsTransmitted).ToArray();
        Assert.Equal(Enumerable.Range(0, 100).Select(i => (ulong)(byte)(2 * i)), sent.Select(f => f.Data));
        Assert.InRange((sent[^1].TimeNs - sent[0].TimeNs) / (double)Ms, 190, 230);

        using var blocked = new FrameReplayer(measurement, recording, FrameFilter.All);
        blocked.Start();
        Assert.True(SpinWait.SpinUntil(() => blocked.IsFinished, 5000));
        Assert.Equal(0, blocked.Sent);
    }
}
