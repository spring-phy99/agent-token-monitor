using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal enum ModelChartStyle { Single, Stacked, Lines }
internal sealed record ModelChartSeries(string Name, Color Color, UsageTotals[] Buckets)
{
    public static decimal Value(UsageTotals totals, UsageSeries series) => series switch
    { UsageSeries.Input => totals.Input, UsageSeries.Output => totals.Output, _ => totals.Total };
    public static string Label(string model) => model.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase) ? model[4..].Replace('-', ' ') : model;
}
