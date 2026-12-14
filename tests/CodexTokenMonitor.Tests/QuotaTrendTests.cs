using CodexTokenMonitor.History;
using CodexTokenMonitor;

internal static class QuotaTrendTests
{
    internal static void Run(string root)
    {
        string area = Path.Combine(root, "artifacts", "tests", "quota-trend-" + Guid.NewGuid().ToString("N"));
        string directory = Path.Combine(area, "data");
        DateTimeOffset start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var observations = new List<QuotaObservation>();
        var baseEntry = new QuotaObservation("Codex", "A", "codex", 10080, 80, start, start.AddHours(3));
        void Add(int minute, double percent, int resetHour = 3) => observations.Add(baseEntry with
            { RemainingPercent = percent, ObservedAt = start.AddMinutes(minute), ResetsAt = start.AddHours(resetHour) });
        static void Check(bool pass, string reason)
        {
            if (!pass) throw new InvalidOperationException("Quota trend: " + reason);
        }
        try
        {
            var empty = QuotaTrendData.Read(directory, start);
            Check(empty.Pools.Count == 1 && empty.Pools[0].Tool == "Codex" && empty.Pools[0].Weekly.Latest is null && !Directory.Exists(directory), "missing store");
            var observed = new QuotaTrendPoint(start, 40.97, start.AddMinutes(10), null, true);
            var resetTime = start.AddMinutes(10);
            Check(QuotaTrendView.SummaryPercent(observed, false, resetTime.AddTicks(-1), 300) == "40.97%"
                && QuotaTrendView.SummaryPercent(observed, false, resetTime, 300) == "待刷新"
                && QuotaTrendView.SummaryPercent(null, false, resetTime, 300) == "—",
                "an expired five-hour observation differs from both a current value and a missing window");
            string details = QuotaTrendView.SampleDetails(observed, false, resetTime, 300);
            Check(details.Contains("40.97%") && details.Contains(QuotaTrendView.FullTime(start))
                && details.Contains(QuotaTrendView.ShortTime(resetTime)) && details.Contains("待刷新"),
                "expired observation details retain the measured percentage, observation time and reported reset");
            var fullWithoutReset = observed with { Percent = 100, ResetsAt = null };
            Check(!fullWithoutReset.IsExpired(start.AddMinutes(299), 300) && fullWithoutReset.IsExpired(start.AddHours(5), 300)
                && !fullWithoutReset.IsExpired(start.AddHours(5), 10080),
                "a missing reset cannot keep a full five-hour window current indefinitely or expire the weekly window");
            var countdown = fullWithoutReset with { ResetHint = "1h 2m" };
            Check(!countdown.IsExpired(start.AddMinutes(62), 300) && countdown.IsExpired(start.AddMinutes(63), 300)
                && (countdown with { ResetHint = "1小时2分钟" }).IsExpired(start.AddMinutes(63), 300)
                && (countdown with { ResetHint = "<1m" }).IsExpired(start.AddMinutes(1), 300),
                "rounded panel countdowns expire conservatively without inventing an exact reset timestamp");
            var emptyFull = QuotaTrendData.Read(directory, start, fullHistory: true);
            Check(emptyFull.IncludesFullHistory && emptyFull.RangeStart(emptyFull.Pools[0], true) == UsageCalendar.HistoricalTargetStart,
                "an empty Codex full-history range starts at the Shanghai historical target date");
            Add(0, 80); Add(1, 78);
            observations[^1] = observations[^1] with { ResetsAt = start.AddHours(3).AddSeconds(1) };
            Add(2, 79); Add(3, 78); Add(4, 70); Add(4, 68); Add(5, 60);
            Add(180, 96, 200); Add(181, 91, 200); Add(1100, 75, 200);
            observations.Add(baseEntry with { ObservedAt = start.AddDays(-1), RemainingPercent = 99, AccountKey = "B" });
            observations.Add(baseEntry with { ObservedAt = start.AddDays(-1), RemainingPercent = 43, AccountKey = "" });
            observations.Add(baseEntry with { ObservedAt = start.AddDays(-45), WindowMinutes = 300 });
            observations.Add(baseEntry with { Pool = "model_pool", RemainingPercent = 0 });
            observations.Add(baseEntry with { Tool = "Antigravity", AccountKey = "", Pool = "Gemini", ResetsAt = null,
                ResetHint = "4d 1h", RemainingPercent = 62 });
            observations.Add(observations[^1] with { WindowMinutes = 300, RemainingPercent = 100 });
            observations.Add(observations[^2] with { ObservedAt = start.AddHours(1), RemainingPercent = 58 });
            using var store = new UsageStore(directory);
            store.AppendQuotaObservations(observations);
            var snapshot = QuotaTrendData.Read(directory, start.AddDays(1));
            var codex = snapshot.Pools[0];
            Check(codex.Weekly.Latest?.Percent == 75 && codex.FiveHour.Latest?.At == start.AddDays(-45) &&
                codex.FiveHour.GetPoints(start.AddDays(-30), snapshot.AsOf, 100).Length == 0, "latest outside chart domain");
            Check(snapshot.Pools.Count == 2 && snapshot.Pools.All(p => p.Tool == "Codex") && snapshot.Pools[1].Weekly.Latest?.Percent == 0,
                "Antigravity pools are excluded while additional Codex model pools are retained");
            var points = codex.Weekly.GetPoints(start.AddDays(-2), snapshot.AsOf, 800);
            Check(points.Length == 10 && points[0] is { Anonymous: true, Percent: 43, ConnectPrevious: false } &&
                points.All(p => p.Percent != 99), "unknown readings are isolated and other named accounts are excluded");
            Check(points[2] is { Percent: 78, Delta: -2, ConnectPrevious: true } &&
                points[3] is { Percent: 79, Delta: null, ConnectPrevious: false, ResetBoundary: false }, "drop vs unevidenced replenishment");
            Check(points[5].Percent is null && points[6].Delta is null, "colliding observations break the path");
            Check(points[7] is { Percent: 96, ResetBoundary: true, Delta: null } &&
                points[8].ConnectPrevious && !points[9].ConnectPrevious, "verified reset, next cycle and long gap");
            var clipped = codex.Weekly.GetPoints(start.AddMinutes(181), snapshot.AsOf, 100);
            Check(clipped.Length == 2 && !clipped[0].ConnectPrevious, "viewport starts at an observed point");

            var many = Enumerable.Range(0, 1000).Select(i => new QuotaTrendPoint(start.AddSeconds(i), i == 419 ? 5 : 70,
                start.AddDays(2), null, false, ConnectPrevious: i > 0 && i != 601, Delta: i is 0 or 601 ? null : 0,
                ResetBoundary: i == 601)).ToArray();
            var sampled = new QuotaWindowTrend(many[^1], many).GetPoints(start, start.AddSeconds(1000), 5);
            Check(sampled.Length <= 30 && sampled[0].At == many[0].At && sampled[^1].At == many[^1].At &&
                sampled.Any(p => p.Percent == 5) && sampled.Any(p => p is { ResetBoundary: true, ConnectPrevious: false }),
                "pixel decimation preserves endpoints, extrema and discontinuity");
            store.AppendQuotaObservations([baseEntry with { AccountKey = "B", ObservedAt = start.AddMinutes(1100) }]);
            var tied = QuotaTrendData.Read(directory, snapshot.AsOf);
            Check(tied.Pools[0].AmbiguousAccount && tied.Pools[0].Weekly.Latest is null,
                "concurrent newest accounts mark Codex as ambiguous");

            string boundaryDirectory = Path.Combine(area, "calendar-boundary");
            using var boundaryStore = new UsageStore(boundaryDirectory);
            DateTimeOffset april19 = new(2026, 4, 19, 0, 0, 0, TimeSpan.FromHours(8));
            var prior = baseEntry with { ObservedAt = april19.AddMilliseconds(-1), WindowMinutes = 300 };
            boundaryStore.AppendQuotaObservations([prior, prior with { AccountKey = "B" }]);
            var before = QuotaTrendData.Read(boundaryDirectory, april19, fullHistory: true).Pools[0];
            Check(!before.AmbiguousAccount && before.FiveHour.Latest is null,
                "pre-boundary accounts cannot supply a last reading or mark the current account ambiguous");
            var aprilEntry = baseEntry with { ObservedAt = april19, ResetsAt = april19.AddDays(7) };
            var agEntry = prior with { Tool = "Antigravity", Pool = "Gemini", AccountKey = "", WindowMinutes = 10080 };
            boundaryStore.AppendQuotaObservations([aprilEntry, agEntry, agEntry with { WindowMinutes = 300, ObservedAt = start }]);
            var recent = QuotaTrendData.Read(boundaryDirectory, start);
            var full = QuotaTrendData.Read(boundaryDirectory, start, fullHistory: true);
            var codexFull = full.Pools[0];
            Check(full.Pools.Count == 1 && !recent.IncludesFullHistory && recent.Pools[0].Weekly.GetPoints(prior.ObservedAt, start, 50).Length == 0 &&
                recent.Pools[0].Weekly.Latest?.At == april19, "short ranges do not load the full series and omit Antigravity");
            var allWeekly = codexFull.Weekly.GetPoints(prior.ObservedAt, start, 50);
            Check(full.IncludesFullHistory && full.RangeStart(codexFull, true) == april19 && full.RangeStart(codexFull, false) == april19 &&
                allWeekly is [{ At: var at, ResetsAt: var reset }] && at == april19 && reset == aprilEntry.ResetsAt &&
                codexFull.FiveHour.Latest is null && codexFull.FiveHour.GetPoints(prior.ObservedAt, start, 50).Length == 0,
                "both Codex windows start at Shanghai midnight inclusive, preserving real observation and reset timestamps");
        }
        finally { if (Directory.Exists(area)) Directory.Delete(area, recursive: true); }
        Console.WriteLine("PASS: quota trend windows, independent samples, reset boundaries, history gaps and pixel extrema");
    }
}
