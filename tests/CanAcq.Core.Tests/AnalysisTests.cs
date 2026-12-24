using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;

namespace CanAcq.Core.Tests;

public class FilterTests
{
    private static readonly DatabaseSet Databases = new([CanDatabase.Parse(DatabaseTests.Sample)]);

    private static bool Matches(string text, uint id, FrameFlags flags = FrameFlags.None)
    {
        Assert.True(FrameFilter.TryParse(text, Databases, out var filter, out var error), error);
        return filter.Matches(CanFrame.Create(id, [], flags));
    }

    [Theory]
    [InlineData("", 0x123, true)]
    [InlineData("123", 0x123, true)]
    [InlineData("0x123", 0x124, false)]
    [InlineData("100-2FF, 7A0", 0x200, true)]
    [InlineData("100-2FF, 7A0", 0x300, false)]
    [InlineData("!123", 0x123, false)]
    [InlineData("!123", 0x124, true)]
    [InlineData("100-1FF !123", 0x123, false)]
    [InlineData("Motor*", 0x100, true)]
    [InlineData("motor_status", 0x101, false)]
    [InlineData("!Motor*", 0x101, true)]
    public void Selects_by_id_range_and_name(string text, uint id, bool expected) =>
        Assert.Equal(expected, Matches(text, id));

    [Fact]
    public void Separates_direction_and_format()
    {
        Assert.True(Matches("tx", 1, FrameFlags.Transmitted));
        Assert.False(Matches("rx", 1, FrameFlags.Transmitted));
        Assert.False(Matches("123x", 0x123));
        Assert.True(Matches("123x", 0x123, FrameFlags.Extended));
        Assert.False(Matches("100", 0x100, FrameFlags.Extended) && !Matches("100", 0x100));
    }

    [Theory]
    [InlineData("Nothing")]
    [InlineData("1-2-3")]
    [InlineData("FFFFFFFF")]
    public void Reports_unknown_terms(string text)
    {
        Assert.False(FrameFilter.TryParse(text, Databases, out _, out var error));
        Assert.Contains(text, error);
    }

    [Fact]
    public void Index_lists_matching_positions()
    {
        using var temp = new TempFolder();
        var store = temp.Store([.. Enumerable.Range(0, 20_000).Select(i => CanFrame.Create((uint)(i % 4), []))]);
        FrameFilter.TryParse("3", Databases, out var filter, out _);
        using var index = new FilteredIndex(store, filter, temp.File("index"));
        index.Start();
        Assert.True(index.WaitUntilCaughtUp(TimeSpan.FromSeconds(5)));
        Assert.Equal(5_000, index.Positions.Count);
        Assert.Equal(19_999, index.Positions[4_999]);
    }
}

public class SignalSeriesTests
{
    [Fact]
    public void Stays_bounded_and_keeps_peaks()
    {
        var series = new SignalSeries(1024);
        for (var i = 0; i < 100_000; i++) series.Add(i, i == 5_000 ? 99 : i == 70_000 ? -99 : Math.Sin(i * .01));
        Assert.True(series.Count <= 1024);
        Assert.True(series.IsReduced);
        Assert.Equal(100_000, series.Total);
        var samples = new List<Sample>();
        series.CopyRange(0, 100_000, 200, samples);
        Assert.Contains(samples, s => s.Value == 99);
        Assert.Contains(samples, s => s.Value == -99);
        Assert.Equal(samples.OrderBy(s => s.TimeNs).Select(s => s.TimeNs), samples.Select(s => s.TimeNs));
    }

    [Fact]
    public void Range_is_reduced_per_column_and_includes_neighbors()
    {
        var series = new SignalSeries();
        for (var i = 0; i < 100_000; i++) series.Add(i * 10, i % 1000);
        var samples = new List<Sample>();
        series.CopyRange(200_005, 800_005, 100, samples);
        Assert.InRange(samples.Count, 100, 410);
        Assert.Equal(200_000, samples[0].TimeNs);
        Assert.True(samples[^1].TimeNs >= 800_005);
        series.CopyRange(105, 135, 100, samples);
        Assert.Equal([100, 110, 120, 130, 140], samples.Select(s => s.TimeNs));
    }

    [Fact]
    public void Finds_the_value_at_a_time()
    {
        var series = new SignalSeries();
        series.Add(10, 1);
        series.Add(20, 2);
        Assert.Null(series.At(5));
        Assert.Equal(1, series.At(19)!.Value.Value);
        Assert.Equal(2, series.At(500)!.Value.Value);
    }

    [Fact]
    public void Sampler_decodes_its_signal()
    {
        using var temp = new TempFolder();
        var message = new DatabaseSet([CanDatabase.Parse(DatabaseTests.Sample)]).Find(256u)!;
        var store = temp.Store(
            CanFrame.Create(0x100, [10, 0], timeNs: 1), CanFrame.Create(0x101, [99, 0], timeNs: 2), CanFrame.Create(0x100, [20, 0], timeNs: 3));
        using var sampler = new SignalSampler(store, message, message.Signals[0]);
        sampler.Start();
        Assert.True(sampler.WaitUntilCaughtUp(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, sampler.Series.Total);
        Assert.Equal(new Sample(3, 2.0), sampler.Series.Last);
    }
}
