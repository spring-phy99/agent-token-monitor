using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class QuotaHistoryTests
{
    internal static void Run(string root)
    {
        string area = Path.Combine(root, "artifacts", "tests", "quota-history-" + Guid.NewGuid().ToString("N"));
        string data = Path.Combine(area, "data");
        DateTimeOffset start = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var week = new QuotaObservation("Codex", "private-account", "codex", 10080, 65, start, start.AddDays(2));
        var latest = week with { RemainingPercent = 58, ObservedAt = start.AddHours(1) };
        var gemini = week with { Tool = "Antigravity", Pool = "Gemini", RemainingPercent = 62 };
        string Read(DateTimeOffset? time = null) => UsageStore.ReadQuotaHistoryDescription(data, time ?? start.AddHours(2));
        static void Check(bool pass, string reason) { if (!pass) throw new InvalidOperationException(reason); }
        try
        {
            Check(Read().Contains("Codex：暂无额度记录") && !Read().Contains("Antigravity") && !Directory.Exists(data), "Empty quota history must be read-only");
            using var store = new UsageStore(data);
            store.AppendQuotaObservations([latest, week, latest, gemini, gemini with { WindowMinutes = 300, RemainingPercent = 100, ResetsAt = null },
                week with { WindowMinutes = 300, RemainingPercent = 100, ResetsAt = null },
                week with { Pool = "other", WindowMinutes = 300, RemainingPercent = 0 },
                week with { Pool = "invalid", RemainingPercent = double.NaN }, week with { Pool = "invalid", RemainingPercent = 101 }]);
            using (var read = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(data, "usage.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            {
                read.Open();
                using var count = read.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM quota_observations";
                Check((long)count.ExecuteScalar()! == 6, "Duplicate observations and out-of-range values must not add history");
            }
            string history = Read();
            Check(history.Contains("每周　剩余 58%") && history.Contains("2026-12-04 08:00:00 65%")
                && history.Contains("重置于 2026-12-06 08:00") && !history.Contains("private-account"), "Codex observation time, reset, history and privacy");
            Check(!history.Contains("Antigravity") && !history.Contains("Gemini")
                && history.Contains("5 小时　剩余 100%") && history.Contains("other · 5 小时　剩余 0%")
                && history.Contains("重置时间未知"), "Antigravity quota rows are omitted while Codex pools retain endpoints");
            Check(Read(start.AddDays(4)).Contains("已过重置时间"), "An expired observation must not be projected as refreshed");
            store.AppendQuotaObservations([latest with { RemainingPercent = 2 }]);
            Check(Read().Contains("每周　同一时刻记录不一致"), "Conflicting observations at the same instant are ambiguous");
            store.AppendQuotaObservations([week with { AccountKey = "second-account", RemainingPercent = 23, ObservedAt = start.AddHours(3) }]);
            Check(Read().Contains("每周　剩余 23%") && !Read().Contains("65%"), "Accounts cannot inherit each other's history");
            store.AppendQuotaObservations([week with { ObservedAt = start.AddHours(3) }]);
            Check(Read().Contains("最近同一时刻有多个账户"), "Multiple newest accounts must not be selected arbitrarily");
            var earlier = week with { AccountKey = "", ObservedAt = start.AddHours(4), RemainingPercent = 1 };
            store.AppendQuotaObservations([earlier, earlier with { WindowMinutes = 300, RemainingPercent = 100 },
                earlier with { ObservedAt = start.AddHours(5), RemainingPercent = 9, ResetsAt = null, ResetHint = "4d 1h" }]);
            string unbound = Read();
            string current = unbound.Split("此前独立观测")[0];
            Check(current.Contains("账户未识别") && current.Contains("每周　剩余 9%") && !current.Contains("5 小时")
                && current.Contains("观测时约 4d 1h 后重置") && unbound.Contains("2026-12-04 12:00:00　每周 1%，5 小时 100%"),
                "Unknown accounts show separately dated observations; prior windows cannot fill the newest snapshot");
            store.AppendQuotaObservations([week with { ResetsAt = null, ResetHint = "4d 1h", ObservedAt = start.AddDays(1), RemainingPercent = 62 },
                week with { ResetsAt = null, ResetHint = "4d", ObservedAt = start.AddDays(1).AddHours(1), RemainingPercent = 62 }]);
            Check(!Read().Contains("2026-12-05 08:00:00 62%"), "A changing relative countdown alone is not a balance change");
            store.BeginBatch();
            store.AppendQuotaObservations([week with { RemainingPercent = 17, ObservedAt = start.AddHours(6) }]);
            store.RollbackBatch();
            Check(!Read().Contains("17%"), "Rolled-back batch must not leak a quota observation");
        }
        finally { if (Directory.Exists(area)) Directory.Delete(area, recursive: true); }
        Console.WriteLine("PASS: quota history covers Codex windows, timestamps, replay, conflicts, isolated accounts and rollback");
    }
}
