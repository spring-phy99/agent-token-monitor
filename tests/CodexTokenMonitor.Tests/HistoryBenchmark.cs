using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexTokenMonitor.History;

internal static class HistoryBenchmark
{
    public static void Run(string output)
    {
        const int count = 50_000, sessions = 500, repeats = 7;
        long start = DateTimeOffset.Parse("2026-09-21T04:00:00Z").ToUnixTimeMilliseconds();
        var rows = Enumerable.Range(0, count).Select(i =>
        {
            int thread = i % sessions;
            return new UsageEntry("request-" + i, "session-" + thread, thread == 0 ? null : "session-" + (thread - 1) / 4,
                thread == 0 ? "主会话" : "子智能体", start + (i % 30) * 86_400_000L,
                i % 10 == 0 ? "unpublished" : i % 3 == 0 ? "gpt-6-astra" : "gpt-6.1-sol",
                @"D:\project-" + i % 50, 1000 + i % 100, 500, 100, 20, "synthetic");
        }).ToArray();
        var settings = new HistorySettings();
        var filter = new HistoryFilter("2026-09-21", "2026-10-20", Search: "project");
        UsageEntry[] selected = HistoryQuery.Apply(rows, filter, settings);
        if (UsageTotals.Of(selected).Total != 57_475_000m) throw new InvalidOperationException("Fixture token total differs from the independent arithmetic expectation.");
        var results = new List<object>();
        Measure("filter", () => HistoryQuery.Apply(rows, filter, settings));
        Measure("totals", () => UsageTotals.Of(selected));
        Measure("pricing", () => ApiPricing.Estimate(selected, settings));
        Measure("daily", () => HistoryQuery.Daily(selected, settings: settings));
        Measure("session_tree", () => HistoryQuery.Sessions(selected, rows, settings));
        var representation = new
        {
            selectedIds = selected.Select(e => e.Id), totals = UsageTotals.Of(selected), cost = ApiPricing.Estimate(selected, settings),
            daily = HistoryQuery.Daily(selected, settings: settings), tree = HistoryQuery.Sessions(selected, rows, settings)
        };
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(representation))));
        var report = new { scope = "Synthetic 50,000-request, 500-session in-memory query stages; excludes ingestion, SQLite I/O and grid painting", count, sessions, repeats, warmups = 2, digest, stages = results };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(report));

        void Measure<T>(string name, Func<T> operation)
        {
            for (int i = 0; i < 2; i++) GC.KeepAlive(operation());
            var elapsed = new double[repeats]; var allocated = new long[repeats];
            for (int i = 0; i < repeats; i++)
            {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long before = GC.GetAllocatedBytesForCurrentThread(); long clock = Stopwatch.GetTimestamp();
                T value = operation(); elapsed[i] = Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
                allocated[i] = GC.GetAllocatedBytesForCurrentThread() - before; GC.KeepAlive(value);
            }
            results.Add(new { name, median_ms = elapsed.Order().ElementAt(repeats / 2), max_ms = elapsed.Max(), median_allocated_bytes = allocated.Order().ElementAt(repeats / 2) });
        }
    }
}
