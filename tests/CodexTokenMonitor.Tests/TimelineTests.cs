using CodexTokenMonitor.History;

internal static class TimelineTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Timeline: " + why); }
        UsageEntry Entry(string at, long input) => new(UsageEntry.Hash(at), "thread", null, "主会话",
            DateTimeOffset.Parse(at).ToUnixTimeMilliseconds(), "model", @"D:\demo", input, input / 2, 10, 2, "逐请求记录");
        var entries = new[] {
            Entry("2026-10-17T00:00:00+08:00", 100), Entry("2026-10-17T02:59:59.999+08:00", 200),
            Entry("2026-10-17T03:00:00+08:00", 300), Entry("2026-10-18T00:00:00+08:00", 400),
            Entry("2026-10-23T23:59:59.999+08:00", 500), Entry("2026-10-24T00:00:00+08:00", 9999),
            Entry("2026-10-16T23:59:59.999+08:00", 9999) };
        var days = HistoryQuery.Daily(entries, "2026-10-17", "2026-10-23");
        var bins = UsageTimeline.Build(days, entries);
        Check(bins.Length == 56, "Automatic seven-day view has 56 three-hour bins");
        Check(bins[0].Totals.Total == 320 && bins[1].Totals.Total == 310, "Three-hour edge includes start and excludes end");
        Check(bins[8].Totals.Total == 410, "The next date's midnight does not merge with the previous midnight");
        Check(bins[^1].Totals.Total == 510 && bins.Sum(b => b.Totals.Total) == 1550, "Final midnight is exclusive and out-of-range events are excluded");
        Check(bins[2].Totals.Requests == 0, "Empty hours retain a bin without inventing request data");
        Check(bins[0].Totals.Cached == 150 && bins[0].Totals.Reasoning == 4, "Cache and reasoning remain subsets");
        Check(bins[0].Start.Offset == TimeSpan.FromHours(8) && bins[0].Start.Hour == 0, "Bins align to Beijing midnight");
        foreach (int hours in new[] { 1, 3, 6, 12 })
        {
            var explicitBins = UsageTimeline.Build(days, entries, hours);
            Check(explicitBins.Length == 7 * 24 / hours && explicitBins.Sum(b => b.Totals.Total) == 1550,
                "Explicit " + hours + " hour width preserves exact totals");
        }
        var daily = UsageTimeline.Build(days, entries, 0);
        Check(daily.Length == 7 && daily.Sum(b => b.Totals.Total) == 1550, "Daily and hourly totals match");
        Check(UsageTimeline.Build(days[..1], entries).Length == 24, "Single-day automatic view retains 24 hours");
        Check(UsageTimeline.Build([], entries).Length == 0, "Empty scope has no bins");
        var monthEntries = new[] { Entry("2026-10-31T23:59:59+08:00", 100), Entry("2026-11-01T00:00:00+08:00", 200) };
        var monthBins = UsageTimeline.Build(HistoryQuery.Daily(monthEntries, "2026-10-31", "2026-11-01"), monthEntries, 3);
        Check(monthBins[7].Totals.Total == 110 && monthBins[8].Totals.Total == 210, "Month boundary keeps consecutive bins distinct");
        Check(UsageTimeline.ResolveHours(30, -1) == 0, "Longer automatic scopes stay daily");
        using var trend = new CodexTokenMonitor.UsageTrend { Cumulative = true, BucketHours = 3 };
        trend.SetDays(days, entries);
        Check(trend.CumulativeTotals()[^1] == 1550 && trend.CumulativeTotals()[2] == 630, "Cumulative hourly series remains flat through empty bins");
        Check(trend.HoverText(8).Contains("2026-10-18 00:00") && trend.HoverText(8).Contains("03:00"), "Hover identifies actual date and complete time span");
        Console.WriteLine($"PASS: {checks} timeline assertions (Beijing boundaries, hourly widths, exact totals and cumulative series).");
    }
}
