using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal readonly record struct ChartSpan(int First, int Last, int Peak);

// Display-only resolution. Logical bins, prices, cumulative sums and exports stay intact.
internal static class ChartSampling
{
    internal static ChartSpan[] Bars(UsageBucket[] buckets, float pixels, UsageSeries series)
    {
        int step = buckets.Length <= pixels ? 1 : Math.Max(1, (int)Math.Ceiling(buckets.Length * 2.5 / Math.Max(1, pixels)));
        var result = new List<ChartSpan>();
        for (int first = 0; first < buckets.Length;)
        {
            int last = first, peak = first;
            if (buckets[first].FoldedDays == 0)
                while (last + 1 < buckets.Length && last - first + 1 < step && buckets[last + 1].FoldedDays == 0)
                {
                    last++;
                    if (ModelChartSeries.Value(buckets[last].Totals, series) > ModelChartSeries.Value(buckets[peak].Totals, series)) peak = last;
                }
            result.Add(new(first, last, peak)); first = last + 1;
        }
        return result.ToArray();
    }
    internal static IEnumerable<int> Curve(decimal[] values, ChartSpan[] spans)
    {
        var candidates = new int[4]; int previous = -1;
        foreach (var span in spans)
        {
            int min = span.First, max = span.First;
            for (int i = span.First + 1; i <= span.Last; i++)
            { if (values[i] < values[min]) min = i; if (values[i] > values[max]) max = i; }
            candidates[0] = span.First; candidates[1] = min; candidates[2] = max; candidates[3] = span.Last;
            Array.Sort(candidates);
            foreach (int i in candidates) if (i != previous) { yield return i; previous = i; }
        }
    }
}

internal sealed partial class UsageTrend
{
    private ChartSpan[] renderSpans = [];
    private int[] sampleForBucket = [];
    internal ChartSpan[] RenderedSpans => renderSpans;
    private ChartSpan SpanAt(int index) => index < sampleForBucket.Length ? renderSpans[sampleForBucket[index]] : new(index, index, index);
}
