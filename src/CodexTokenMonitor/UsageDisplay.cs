using System.Globalization;

namespace CodexTokenMonitor;

internal static class UsageDisplay
{
    public static string Number(decimal value, bool compact = true, bool groupUnits = false)
    {
        if (!compact) return value.ToString("N0", CultureInfo.InvariantCulture);
        decimal absolute = Math.Abs(value);
        string format = groupUnits ? "#,0.##" : "0.##";
        if (absolute >= 99_999_950m) return (value / 100_000_000m).ToString(format, CultureInfo.InvariantCulture) + " 亿";
        if (absolute >= 9_999.5m) return (value / 10_000m).ToString(format, CultureInfo.InvariantCulture) + " 万";
        return value.ToString("N0", CultureInfo.InvariantCulture);
    }
    public static string Tokens(decimal value, bool compact = true) => Number(value, compact);
    public static string TokenTooltip(decimal value, bool compact = true) => compact
        ? Tokens(value) + " Token\n精确：" + Number(value, false) : Number(value, false) + " Token";
    private static decimal AxisUnit(decimal maximum) => maximum >= 100_000_000m ? 100_000_000m : maximum >= 10_000m ? 10_000m : 1m;
    public static string Axis(decimal value, decimal maximum)
    {
        if (value == 0) return "0";
        decimal unit = AxisUnit(maximum);
        return (value / unit).ToString(unit == 1 ? "N0" : "0", CultureInfo.InvariantCulture)
            + (unit == 100_000_000m ? "亿" : unit == 10_000m ? "万" : "");
    }

    public static (decimal Step, int Intervals) AxisScale(decimal maximum)
    {
        decimal unit = AxisUnit(maximum), target = Math.Max(unit, maximum / 5m), power = 1;
        while (power * 10 <= target) power *= 10;
        decimal step = new[] { 1m, 2m, 5m, 10m }.Select(n => n * power).First(n => n >= target);
        step = Math.Ceiling(step / unit) * unit;
        return (step, Math.Max(1, (int)Math.Ceiling(maximum / step)));
    }
}
