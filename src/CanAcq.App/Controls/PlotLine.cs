using Avalonia;

namespace CanAcq.App.Controls;

/// <summary>Turns sample positions into the corners of a line. Drawing cost depends on their number.</summary>
public static class PlotLine
{
    /// <summary>Leaves out points inside horizontal parts, which most signals have. The line looks exactly the same.</summary>
    /// <param name="stepped">Hold each value until the next sample instead of connecting the samples directly.</param>
    public static void Build(IEnumerable<Point> samples, bool stepped, List<Point> corners)
    {
        corners.Clear();
        Point? skipped = null;
        foreach (var point in samples)
        {
            if (corners.Count == 0)
            {
                corners.Add(point);
                continue;
            }
            var level = corners[^1].Y;
            if (point.Y == level)
            {
                skipped = point;
                continue;
            }
            if (stepped) corners.Add(new Point(point.X, level));
            else if (skipped is { } end) corners.Add(end);
            corners.Add(point);
            skipped = null;
        }
        if (skipped is { } last) corners.Add(last);
    }
}
