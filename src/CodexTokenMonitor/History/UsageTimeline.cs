using System.Globalization;

namespace CodexTokenMonitor.History;

public sealed record UsageBucket(DateTimeOffset Start, DateTimeOffset End, UsageTotals Totals)
{
    public static readonly IReadOnlyDictionary<string, UsageTotals> NoModels = new System.Collections.ObjectModel.ReadOnlyDictionary<string, UsageTotals>(new Dictionary<string, UsageTotals>());
    public IReadOnlyDictionary<string, UsageTotals> Models { get; init; } = NoModels;
    public CostSummary Cost { get; init; } = CostSummary.Empty;
    public int FoldedDays { get; init; }
    public string GapKey => Start.ToString("yyyy-MM-dd") + "/" + End.AddDays(-1).ToString("yyyy-MM-dd");
}

public static class UsageTimeline
{
    // -1 = automatic; 0 = daily; positive values are Beijing-time hour widths.
    public static int ResolveHours(int days, int requested) => requested < 0 ? days == 1 ? 1 : days <= 7 ? 3 : 0 : requested;

    private sealed class BucketAccumulator
    {
        public TotalsAccumulator Totals;
        public ApiPricing.CostAccumulator Cost;
        public Dictionary<string, TotalsAccumulator>? Models;

        public void Add(UsageEntry entry, ApiPricing.PriceLookup prices, bool byModel, bool splitByEffort, Func<UsageEntry, string>? seriesKeySelector = null)
        {
            Totals.Add(entry);
            Cost.Add(entry, prices);
            if (byModel) AddModel(entry, splitByEffort, seriesKeySelector);
        }

        public void AddModel(UsageEntry entry, bool splitByEffort, Func<UsageEntry, string>? seriesKeySelector = null)
        {
            Models ??= new Dictionary<string, TotalsAccumulator>(StringComparer.Ordinal);
            string key = seriesKeySelector is not null ? seriesKeySelector(entry) : splitByEffort ? entry.ModelWithEffort : entry.Model;
            ref var acc = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(Models, key, out _);
            acc.Add(entry);
        }

        public IReadOnlyDictionary<string, UsageTotals> BuildModels()
        {
            if (Models is null || Models.Count == 0) return UsageBucket.NoModels;
            var dict = new Dictionary<string, UsageTotals>(Models.Count, StringComparer.Ordinal);
            foreach (var kv in Models) dict.Add(kv.Key, kv.Value.Build());
            return dict;
        }
    }

    public static UsageBucket[] Build(DailyUsage[] days, UsageEntry[] entries, int requested = -1, HistorySettings? settings = null, bool byModel = false, Func<UsageEntry, string>? seriesKeySelector = null)
    {
        if (days.Length == 0) return [];
        settings ??= new();
        bool merge = settings.UseHistoricalDateMerge;
        bool splitByEffort = settings.SplitModelByEffort;
        int hours = ResolveHours(days.Length, requested);
        if (hours is not (0 or 1 or 3 or 6 or 12)) throw new ArgumentOutOfRangeException(nameof(requested));
        static DateTimeOffset StartOf(string day) => new(DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeSpan.FromHours(8));

        if (hours == 0)
        {
            Dictionary<int, Dictionary<string, TotalsAccumulator>>? dayModels = null;
            if (byModel)
            {
                dayModels = new Dictionary<int, Dictionary<string, TotalsAccumulator>>(days.Length);
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    if (e.At is not long rawAt) continue;
                    int dayNum = UsageCalendar.StatisticsDayNumber(rawAt, merge);
                    if (!dayModels.TryGetValue(dayNum, out var perModel))
                        dayModels[dayNum] = perModel = new Dictionary<string, TotalsAccumulator>(StringComparer.Ordinal);
                    string key = seriesKeySelector is not null ? seriesKeySelector(e) : splitByEffort ? e.ModelWithEffort : e.Model;
                    ref var acc = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(perModel, key, out _);
                    acc.Add(e);
                }
            }

            var result = new UsageBucket[days.Length];
            for (int i = 0; i < days.Length; i++)
            {
                var d = days[i];
                var dayStart = StartOf(d.Day);
                IReadOnlyDictionary<string, UsageTotals> models = UsageBucket.NoModels;
                if (dayModels is not null)
                {
                    int dayNum = DateOnly.FromDateTime(dayStart.DateTime).DayNumber;
                    if (dayModels.TryGetValue(dayNum, out var perModel))
                    {
                        var built = new Dictionary<string, UsageTotals>(perModel.Count, StringComparer.Ordinal);
                        foreach (var kv in perModel) built.Add(kv.Key, kv.Value.Build());
                        models = built;
                    }
                }
                result[i] = new UsageBucket(dayStart, dayStart.AddDays(1), d.Totals) { Cost = d.Cost, Models = models };
            }
            return result;
        }

        var start = StartOf(days[0].Day);
        var end = StartOf(days[^1].Day).AddDays(1);
        long first = start.ToUnixTimeMilliseconds(), last = end.ToUnixTimeMilliseconds(), step = hours * 3_600_000L;
        int totalSlots = checked((int)((last - first) / step));
        var slots = new BucketAccumulator?[totalSlots];
        var prices = new ApiPricing.PriceLookup(settings);

        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.At is not long rawAt) continue;
            long statAt = UsageCalendar.StatisticsAt(rawAt, merge);
            if (statAt < first || statAt >= last) continue;
            int key = (int)((statAt - first) / step);
            var acc = slots[key] ??= new BucketAccumulator();
            acc.Add(e, prices, byModel, splitByEffort, seriesKeySelector);
        }

        // Materialize every selected date, including dates with no local observations.
        int perDay = 24 / hours;
        var output = new UsageBucket[days.Length * perDay];
        int writeIndex = 0;
        for (int d = 0; d < days.Length; d++)
        {
            var midnight = StartOf(days[d].Day);
            long midnightMs = midnight.ToUnixTimeMilliseconds();
            for (int slot = 0; slot < perDay; slot++)
            {
                var at = midnight.AddHours(slot * hours);
                int key = checked((int)((midnightMs + slot * step - first) / step));
                var found = (uint)key < (uint)totalSlots ? slots[key] : null;
                output[writeIndex++] = found is null
                    ? new UsageBucket(at, at.AddHours(hours), UsageTotals.Empty)
                    : new UsageBucket(at, at.AddHours(hours), found.Totals.Build())
                    {
                        Cost = found.Cost.Build(),
                        Models = byModel ? found.BuildModels() : UsageBucket.NoModels
                    };
            }
        }
        return output;
    }

    // Enrich an already-priced timeline when model analysis is first opened.
    // Existing totals, prices and bucket boundaries are reused, not recalculated.
    public static UsageBucket[] AddModels(UsageBucket[] source, UsageEntry[] entries, int hours, HistorySettings? settings = null)
    {
        if (source.Length == 0) return source;
        settings ??= new();
        bool merge = settings.UseHistoricalDateMerge;
        bool splitByEffort = settings.SplitModelByEffort;
        long first = source[0].Start.ToUnixTimeMilliseconds(), last = source[^1].End.ToUnixTimeMilliseconds();
        long step = (hours == 0 ? 24 : hours) * 3_600_000L;
        var models = new Dictionary<long, Dictionary<string, TotalsAccumulator>>();

        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.At is not long rawAt) continue;
            long statAt = UsageCalendar.StatisticsAt(rawAt, merge);
            if (statAt < first || statAt >= last) continue;
            long key = (statAt - first) / step;
            if (!models.TryGetValue(key, out var perModel))
                models[key] = perModel = new Dictionary<string, TotalsAccumulator>(StringComparer.Ordinal);
            string modelKey = splitByEffort ? e.ModelWithEffort : e.Model;
            ref var acc = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(perModel, modelKey, out _);
            acc.Add(e);
        }

        var result = new UsageBucket[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            var b = source[i];
            long key = (b.Start.ToUnixTimeMilliseconds() - first) / step;
            if (models.TryGetValue(key, out var perModel))
            {
                var built = new Dictionary<string, UsageTotals>(perModel.Count, StringComparer.Ordinal);
                foreach (var kv in perModel) built.Add(kv.Key, kv.Value.Build());
                result[i] = b with { Models = built };
            }
            else result[i] = b with { Models = UsageBucket.NoModels };
        }
        return result;
    }

    // Fold whole no-request dates only, never quiet hours within an active date.
    // The original buckets, dates, request totals and exported rows remain untouched.
    public static UsageBucket[] Fold(UsageBucket[] source, bool enabled, IReadOnlySet<string> expanded)
    {
        if (!enabled || source.Length == 0) return source;
        var result = new List<UsageBucket>(source.Length);
        int i = 0;
        while (i < source.Length)
        {
            var day = source[i].Start.Date;
            int dayStart = i;
            long dayRequests = 0;
            while (i < source.Length && source[i].Start.Date == day)
            {
                dayRequests += source[i].Totals.Requests;
                i++;
            }
            if (dayRequests > 0)
            {
                for (int k = dayStart; k < i; k++) result.Add(source[k]);
                continue;
            }
            int runStart = dayStart, emptyDays = 1;
            while (i < source.Length)
            {
                var nextDay = source[i].Start.Date;
                int nextStart = i;
                long nextRequests = 0;
                while (i < source.Length && source[i].Start.Date == nextDay)
                {
                    nextRequests += source[i].Totals.Requests;
                    i++;
                }
                if (nextRequests > 0) { i = nextStart; break; }
                emptyDays++;
            }
            if (emptyDays >= 3)
            {
                var gap = new UsageBucket(source[runStart].Start, source[i - 1].End, UsageTotals.Empty) { FoldedDays = emptyDays };
                if (!expanded.Contains(gap.GapKey)) { result.Add(gap); continue; }
            }
            for (int k = runStart; k < i; k++) result.Add(source[k]);
        }
        return result.ToArray();
    }
}
