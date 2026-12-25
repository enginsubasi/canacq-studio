using System.Diagnostics;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;
using Xunit.Abstractions;

namespace CanAcq.Core.Tests;

/// <summary>Feeds as many frames as one hour of a full 500 kbit/s bus, as fast as possible.</summary>
[Collection(TimingCollection.Name), Trait("Category", "Timing")]
public sealed class LongRunTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void An_hour_of_full_load_needs_little_memory()
    {
#if DEBUG
        const int total = 3_000_000; // Unoptimized code would take a minute for the full hour.
#else
        const int total = 15_500_000;
#endif
        const double rate = 4300;
        using var data = Dataset.Create(_temp.File("sessions"), "Long run", 500_000, null);
        var speed = new SignalDefinition { Name = "Speed", StartBit = 32, Length = 16, Kind = SignalKind.Signed, Factor = 0.01 };
        var message = new MessageDefinition { Id = 0x110, Name = "Motor", Length = 8, Signals = [speed] };
        var sampler = data.Watch(message, speed);
        FrameFilter.TryParse("110", DatabaseSet.Empty, out var filter, out _);
        data.SetFilter(filter);

        var template = Enumerable.Range(0, 27_000).Select(i => DemoTraffic.Generate(i, i / rate)).ToArray();
        var batch = new CanFrame[1000];
        var clock = Stopwatch.StartNew();
        long before = 0, peak = 0;
        for (var i = 0; i < total;)
        {
            for (var k = 0; k < batch.Length; k++, i++)
                batch[k] = template[i % template.Length] with { TimeNs = (long)(i / rate * 1e9) };
            data.Frames.Append(batch);
            if (i % 500_000 != 0) continue;
            Assert.True(data.Statistics.WaitUntilCaughtUp(TimeSpan.FromSeconds(30)));
            Assert.True(sampler.WaitUntilCaughtUp(TimeSpan.FromSeconds(30)));
            var memory = GC.GetTotalMemory(forceFullCollection: true);
            if (before == 0) before = memory;
            peak = Math.Max(peak, memory);
        }
        Assert.True(data.FilterIndex!.WaitUntilCaughtUp(TimeSpan.FromSeconds(30)));
        output.WriteLine($"{total / clock.Elapsed.TotalSeconds:N0} frames/s, growth {(peak - before) / 1e6:F1} MB, file {new FileInfo(data.Frames.Path).Length / 1e6:F0} MB");
        Assert.Equal(total, data.Statistics.Snapshot(0).Total);
        Assert.InRange(data.FilterIndex.Positions.Count, total / 27 - 1, total / 27 + 1);
        Assert.True(peak - before < 40_000_000, $"Memory grew by {(peak - before) / 1e6:F0} MB.");
        Assert.True(total / clock.Elapsed.TotalSeconds > 100_000, "Processing must be far faster than any bus.");
    }
}
