using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;

namespace CanAcq.Core.Tests;

public class ExpressionTests
{
    private static readonly DatabaseSet Databases = new([CanDatabase.Parse(DatabaseTests.Sample)]);

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("-2 ^ 2", -4)]
    [InlineData("2 ^ 3 ^ 2", 512)]
    [InlineData("2 ^ -1", 0.5)]
    [InlineData("10 / 4 - 1", 1.5)]
    [InlineData("7 % 4", 3)]
    [InlineData("1.5e3 + 0x10", 1516)]
    [InlineData("max(1, min(5, 3)) + abs(-2)", 5)]
    [InlineData("if(2 > 1, 10, 20)", 10)]
    [InlineData("1 < 2 && 3 >= 3 || 0", 1)]
    [InlineData("!(1 == 1)", 0)]
    [InlineData("0.1 + 0.2 == 0.3", 1)]
    [InlineData("1 != 2", 1)]
    [InlineData("3 - -2", 5)]
    public void Evaluates_constants(string text, double expected) =>
        Assert.Equal(expected, Expression.Parse(text, Databases).Evaluate([]), 9);

    [Theory]
    [InlineData("")]
    [InlineData("1 +")]
    [InlineData("(1")]
    [InlineData("1 2")]
    [InlineData("foo(1)")]
    [InlineData("min(1)")]
    [InlineData("Nothing")]
    [InlineData("1..2")]
    [InlineData("Motor_Status.Nothing")]
    [InlineData("@")]
    public void Explains_mistakes(string text) =>
        Assert.NotEqual("", Assert.Throws<ExpressionException>(() => Expression.Parse(text, Databases)).Message);

    [Fact]
    public void Deep_nesting_is_an_error_and_not_a_crash()
    {
        Assert.Throws<ExpressionException>(() => Expression.Parse(new string('(', 100_000) + "1", Databases));
        Assert.Throws<ExpressionException>(() => Expression.Parse(new string('-', 100_000) + "1", Databases));
        Assert.Throws<ExpressionException>(() => Expression.Parse(string.Concat(Enumerable.Repeat("2^-", 50_000)) + "1", Databases));
    }

    [Fact]
    public void Uses_signals_with_and_without_message_name()
    {
        var expression = Expression.Parse("Motor_Status.Torque * Speed + Torque", Databases);
        Assert.Equal(["Torque", "Speed"], expression.Inputs.Select(i => i.Signal.Name));
        Assert.Equal(2 * 3 + 2, expression.Evaluate([2, 3]));
    }

    [Fact]
    public void Ambiguous_names_need_the_message()
    {
        var both = new DatabaseSet([CanDatabase.Parse(DatabaseTests.Sample.Replace("SG_ ValueA m0", "SG_ Torque m0"))]);
        Assert.Contains("Message.Torque", Assert.Throws<ExpressionException>(() => Expression.Parse("Torque", both)).Message);
    }

    [Fact]
    public void Sampler_waits_for_all_inputs()
    {
        using var temp = new TempFolder();
        var databases = new DatabaseSet([CanDatabase.Parse(DatabaseTests.Sample)]);
        var store = temp.Store(
            CanFrame.Create(0x100, [10, 0], timeNs: 1), // Torque only: Speed is outside the data.
            CanFrame.Create(0x100, [20, 0, 0, 5], timeNs: 2),
            CanFrame.Create(0x101, [0, 7, 0], timeNs: 3));
        using var sampler = new ExpressionSampler(store, Expression.Parse("Torque + Speed", databases));
        sampler.Start();
        Assert.True(sampler.WaitUntilCaughtUp(TimeSpan.FromSeconds(5)));
        Assert.Equal(new Sample(2, 7), Assert.Single(new[] { sampler.Series.Last!.Value }));
        Assert.Equal(1, sampler.Series.Total);
    }
}

public sealed class HistogramTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Counts_every_value_and_computes_statistics()
    {
        var values = Enumerable.Range(0, 1001).Select(i => i / 10.0).ToArray();
        var histogram = Histogram.Create(() => values, 10);
        Assert.Equal(1001, histogram.Total);
        Assert.Equal(1001, histogram.Counts.Sum());
        Assert.Equal((0, 100, 50), (histogram.Minimum, histogram.Maximum, Math.Round(histogram.Mean, 9)));
        Assert.Equal(28.896, histogram.Deviation, 3);
    }

    [Fact]
    public void Handles_no_values_and_equal_values()
    {
        Assert.Same(Histogram.Empty, Histogram.Create(() => []));
        var single = Histogram.Create(() => [5.0, 5.0]);
        Assert.Equal([2L], single.Counts);
        Assert.Equal(5, single.Low + single.Width / 2);
    }

    [Fact]
    public void Measures_cycle_times_of_received_frames()
    {
        var store = _temp.Store([.. Enumerable.Range(0, 100).SelectMany(i => new[]
        {
            CanFrame.Create(1, [], timeNs: i * 10_000_000L),
            CanFrame.Create(1, [], FrameFlags.Transmitted, i * 10_000_000L + 1),
            CanFrame.Create(2, [], timeNs: i * 10_000_000L + 2),
        })]);
        var histogram = Histogram.OfCycleTimes(store, 1);
        Assert.Equal(99, histogram.Total);
        Assert.Equal(10, histogram.Mean, 6);
    }

    [Fact]
    public void Scatter_pairs_use_the_latest_x()
    {
        var (x, y) = (new SignalSeries(), new SignalSeries());
        x.Add(10, 1);
        x.Add(30, 2);
        foreach (var t in new[] { 5, 20, 40 }) y.Add(t, t);
        Assert.Equal([(1.0, 20.0), (2.0, 40.0)], ScatterPairs.Create(x, y, 0, 100));
    }
}
