using System.Globalization;

namespace CanAcq.App.Controls;

/// <summary>Chooses round values for axis labels.</summary>
public static class AxisTicks
{
    public static double Step(double range, int wanted)
    {
        if (!(range > 0) || double.IsInfinity(range)) return 1;
        var rough = range / Math.Max(1, wanted);
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var fraction = rough / power;
        return power * (fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10);
    }

    public static string Format(double value, double step)
    {
        var decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(step) - 1e-9), 0, 9);
        var text = value.ToString("F" + decimals, CultureInfo.InvariantCulture);
        return text.Trim('-', '0', '.').Length == 0 ? text.TrimStart('-') : text;
    }
}
