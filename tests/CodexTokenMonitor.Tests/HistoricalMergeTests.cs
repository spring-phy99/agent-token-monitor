using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class HistoricalMergeTests
{
    private static long At(string text) => DateTimeOffset.Parse(text).ToUnixTimeMilliseconds();
    private static UsageEntry Entry(string id, string text, long input, long output) => new(id, "merge-session", null, "主会话",
        At(text), "merge-priced", @"D:\demo", input, input / 2, output, 20, "逐请求记录");
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Date view: " + why); }
        Check(new HistorySettings().UseHistoricalDateMerge && JsonSerializer.Deserialize<HistorySettings>("{\"CompactNumbers\":true}")!.UseHistoricalDateMerge,
            "New and legacy settings retain the user's default historical merge preference");
        var settings = new HistorySettings { UseHistoricalDateMerge = false }; settings.Prices.Add(new("merge-priced", 2, .5m, 4));
        var old = Entry("old", "2025-11-03T01:30:00+08:00", 1_000_000, 100);
        var current = Entry("new", "2026-04-19T12:30:00+08:00", 2_000_000, 200);
        var unknown = Entry("unknown", "2026-04-19T23:59:59.999+08:00", 50, 10) with { Model = "unknown" };
        UsageEntry[] entries = [old, current, unknown];
        var rawTimes = entries.Select(e => e.At).ToArray();
        Check(old.StatisticsAt == old.At && old.StatisticsDay == "2025-11-03", "Default is occurrence time, never an implicit historical shift");
        Check(HistoryQuery.Apply(entries, new("2025-11-03", "2025-11-03"), settings).Single().Id == "old", "Raw source date remains selectable");
        var december = HistoryQuery.Daily(entries, "2025-12-01", "2025-12-31", settings);
        Check(december.Length == 31 && december.All(d => d.Totals.Requests == 0), "Explicit empty month contains every date, not zero rows");
        Check(UsageTimeline.Build(december, [], 1, settings).Length == 31 * 24, "Hourly view preserves entire empty range");
        settings.UseHistoricalDateMerge = true;
        var days = HistoryQuery.Daily(entries, settings: settings);
        Check(days.Length == 1 && days[0].Day == "2026-04-19", "Enabled consolidation produces one statistical day");
        Check(days[0].Totals.Total == 3_000_360 && days[0].Cost.Usd == 3.7512m && days[0].Cost.Unpriced == 1, "Independent sum and decimal price are conserved");
        Check(days[0].MergedRequests == 1 && days[0].MergedFromDays.SequenceEqual(["2025-11-03"]), "Source-day explanation stays visible");
        Check(entries.Select(e => e.At).SequenceEqual(rawTimes) && old.Day == "2025-11-03", "No view writes raw timestamps");
        Check(HistoryQuery.Apply(entries, new("2026-04-19", "2026-04-19"), settings).Length == 3, "Filter honors explicit view rule");
        Check(HistoryQuery.Daily(entries, "2025-12-01", "2025-12-31", settings).Length == 0, "Enabled merge omits the specified historical empty span even in an explicit range");
        var fullRange = HistoryQuery.Daily(entries, "2025-11-03", "2026-04-19", settings);
        Check(fullRange.Length == 1 && fullRange[0].Day == "2026-04-19", "Explicit old-to-new range cannot recreate the 166-day gap");
        foreach (bool fold in new[] { false, true })
        {
            var expanded = new HashSet<string> { "2025-11-04/2026-04-18" };
            Check(DailyRows.Build(fullRange, fold, expanded) is [{ Gap: false, First: "2026-04-19" }], "Table omits the fixed gap regardless of folding or stale expanded state");
            var bins = UsageTimeline.Fold(UsageTimeline.Build(fullRange, entries, 1, settings), fold, expanded);
            Check(bins.Length == 24 && bins.All(b => b.Start.ToString("yyyy-MM-dd") == "2026-04-19") && bins.Sum(b => b.Totals.Total) == 3_000_360,
                "Hourly chart contains the merged day only, regardless of folding");
        }
        var interior = Entry("interior", "2026-01-15T12:00:00+08:00", 300, 10);
        var activeInterior = HistoryQuery.Daily([.. entries, interior], "2025-11-03", "2026-04-19", settings);
        Check(activeInterior.Select(d => d.Day).SequenceEqual(["2026-01-15", "2026-04-19"]) && activeInterior.Sum(d => d.Totals.Total) == 3_000_670,
            "Genuine activity inside the omitted span is preserved");
        var outside = HistoryQuery.Daily([], "2026-04-20", "2026-04-23", settings);
        Check(outside.Length == 4, "The preference does not omit empty dates outside its specified historical span");
        var projection = DashboardQuery.Build(entries, new("2025-11-03", "2026-04-19"), new(), new Dictionary<string, string>(), CancellationToken.None);
        Check(projection.Days is [{ Day: "2026-04-19" }] && projection.Totals.Total == 3_000_360,
            "Default asynchronous dashboard projection uses the same merged view");
        foreach (int hours in new[] { 0, 1, 3, 6, 12 })
        {
            var buckets = UsageTimeline.Build(days, entries, hours, settings, byModel: true);
            Check(buckets.Length == (hours == 0 ? 1 : 24 / hours) && buckets.Sum(b => b.Totals.Total) == 3_000_360, "Conservation at width " + hours);
            Check(buckets.Sum(b => b.Cost.Usd) == 3.7512m, "Price conservation at width " + hours);
        }
        var hourly = UsageTimeline.Build(days, entries, 1, settings);
        Check(hourly[1].Totals.Total == 1_000_100 && hourly[12].Totals.Total == 2_000_200 && hourly[23].Totals.Total == 60, "Optional shift preserves clock time");
        var modeled = UsageTimeline.AddModels(hourly, entries, 1, settings);
        Check(modeled[1].Models["merge-priced"].Total == 1_000_100, "Lazy model projection uses the same date rule");
        Check(UsageTimeline.AddModels(hourly, entries, 1)[1].Models["merge-priced"].Total == 1_000_100,
            "Lazy model projection without explicit settings honors the default preference too");
        using var csv = new StringWriter(); UsageCsv.Details(csv, entries, settings);
        Check(csv.ToString().Contains("2025-11-03T01:30:00") && csv.ToString().Contains("2026-04-19"), "Export includes original time and selected view date");
        settings.UseHistoricalDateMerge = false;
        Check(HistoryQuery.Apply(entries, new("2026-04-19", "2026-04-19"), settings).Length == 2, "Switching off restores occurrence-time filtering");
        string area = Path.Combine(root, "artifacts/tests/historical-merge-" + Guid.NewGuid().ToString("N"));
        settings.UseHistoricalDateMerge = true; settings.Save(area);
        Check(HistorySettings.Load(area).UseHistoricalDateMerge, "Explicit preference survives reload");
        Console.WriteLine($"PASS: {checks} date-view assertions (retained preference, fixed historical gap, raw times, hourly/models/CSV conservation).");
    }

    // Explicit opt-in, read-only metadata audit; never opens conversation content or writes the usage database.
    public static void Audit(string database, string output)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT id,thread_id,parent_id,agent,at_ms,model,project,input,cached,output,reasoning,evidence FROM events WHERE at_ms >= $first AND at_ms < $last ORDER BY at_ms";
        command.Parameters.AddWithValue("$first", At("2025-11-03T00:00:00+08:00")); command.Parameters.AddWithValue("$last", At("2026-04-20T00:00:00+08:00"));
        using var reader = command.ExecuteReader(); var entries = new List<UsageEntry>();
        while (reader.Read())
        {
            long? Number(int i) => reader.IsDBNull(i) ? null : reader.GetInt64(i);
            entries.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), Number(4), reader.GetString(5), reader.GetString(6), Number(7), Number(8), Number(9), Number(10), reader.GetString(11)));
        }
        var settings = HistorySettings.Load(Path.GetDirectoryName(database)!); settings.UseHistoricalDateMerge = true;
        var days = HistoryQuery.Daily(entries, settings: settings);
        if (days.Length != 1 || days[0].Day != "2026-04-19" || days[0].Totals.Requests != 61 || days[0].Totals.Total != 2_308_793)
            throw new InvalidOperationException("Retained historical metadata differs from the independently audited 5 + 56 requests; inspect before claiming the merge verified.");
        bool totalsConserved = days[0].Totals == UsageTotals.Of(entries), costConserved = days[0].Cost == ApiPricing.Estimate(entries, settings);
        decimal hourlyTotal = UsageTimeline.Build(days, entries.ToArray(), 1, settings).Sum(b => b.Totals.Total);
        if (!totalsConserved || !costConserved || hourlyTotal != 2_308_793) throw new InvalidOperationException("Historical merge changes totals, costs or hourly allocation.");
        var result = new { status = "passed", checkedAt = DateTimeOffset.Now, connectionMode = "ReadOnly", rawDates = entries.GroupBy(e => e.Day).Select(g => new { day = g.Key, totals = UsageTotals.Of(g) }), statisticalDays = days,
            totalsConserved, costConserved, hourlyTotal };
        File.WriteAllText(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS: read-only retained metadata audit: 5 + 56 = 61 requests, 2,308,793 Token, one statistical date, source dates retained.");
    }
}
