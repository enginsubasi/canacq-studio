using Avalonia;
using CanAcq.App.Controls;

namespace CanAcq.App.Tests;

public sealed class PlotLineTests
{
    private static List<Point> Build(bool stepped, params (double X, double Y)[] samples)
    {
        var corners = new List<Point>();
        PlotLine.Build(samples.Select(s => new Point(s.X, s.Y)), stepped, corners);
        return corners;
    }

    [Fact]
    public void Constant_signal_needs_two_points() =>
        Assert.Equal([new(0, 5), new(999, 5)], Build(false, [.. Enumerable.Range(0, 1000).Select(i => ((double)i, 5.0))]));

    [Fact]
    public void Direct_line_keeps_the_end_of_a_horizontal_part() =>
        Assert.Equal([new(0, 5), new(3, 5), new(4, 9), new(6, 9)], Build(false, (0, 5), (1, 5), (2, 5), (3, 5), (4, 9), (5, 9), (6, 9)));

    [Fact]
    public void Stepped_line_holds_the_value_until_the_next_sample() =>
        Assert.Equal([new(0, 5), new(3, 5), new(3, 9), new(4, 9), new(4, 2)], Build(true, (0, 5), (1, 5), (3, 9), (4, 2)));

    [Fact]
    public void Single_and_missing_samples_are_accepted()
    {
        Assert.Equal([new(1, 2)], Build(true, (1, 2)));
        Assert.Empty(Build(false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shortened_line_passes_through_every_sample(bool stepped)
    {
        var random = new Random(7);
        var samples = Enumerable.Range(0, 2000).Select(i => ((double)i, (double)random.Next(3))).ToArray();
        var corners = Build(stepped, samples);
        Assert.True(corners.Count < samples.Length * 2 - 1);
        var at = 0;
        foreach (var (x, y) in samples)
        {
            while (at + 1 < corners.Count && corners[at + 1].X <= x) at++;
            Assert.Equal(y, corners[at].Y);
        }
    }
}
