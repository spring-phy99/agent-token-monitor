using System.Text.Json;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class CreditHistoryTests
{
    internal static void Run(string root)
    {
        string area = Path.Combine(root, "artifacts/tests/credits-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), folder = Path.Combine(home, "sessions"), data = Path.Combine(area, "data");
        string main = Path.Combine(folder, "one.jsonl"), mirror = Path.Combine(folder, "two.jsonl");
        const string privateId = "private-account-marker";
        string Meta(string id, string account = privateId, bool scoped = true) =>
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { id, creator_account_id = account, account_scoped = scoped } });
        string Balance(int minute, object? balance, bool unlimited = false) =>
            JsonSerializer.Serialize(new { timestamp = $"2026-12-04T00:{minute:00}:00Z", type = "event_msg",
                payload = new { type = "token_count", rate_limits = new { credits = new { balance, unlimited } } } });
        void Check(bool condition, string why) { if (!condition) throw new InvalidOperationException(why); }
        ScanReport Scan() => HistoryCollector.Collect(home, data, antigravityHome: Path.Combine(area, "ag"));
        string Read() => UsageStore.ReadCreditHistoryDescription(data);
        try
        {
            Check(Read().Contains("暂无本地观测") && !Directory.Exists(data), "Reading missing credit history created a database");
            Directory.CreateDirectory(folder);
            File.WriteAllLines(main, [Meta("one"), Balance(0, 100), Balance(2, "99.25")]);
            File.WriteAllLines(mirror, [Meta("two"), Balance(0, "100.00"), Balance(1, 101)]);
            Scan();
            string history = Read();
            Check(history.Contains("99.25 · 2026-12-04 08:02:00") && history.Contains("101 → 99.25（-1.75）")
                && history.Contains("100 → 101（+1）") && !history.Contains(privateId), "Concurrent histories and decimal changes");
            File.AppendAllText(main, Balance(3, null) + "\n" + Balance(4, "9000.0001") + "\n");
            Check(Scan().IncrementalFiles == 1 && !Read().Contains("99.25 → 9000"), "Missing balances break the delta chain across appends");
            File.AppendAllText(main, Balance(5, null, unlimited: true) + "\n");
            Scan();
            Check(Read().Contains("无限额 ·") && !Read().Contains("→ 0（"), "An unlimited observation cannot become a zero balance");
            File.WriteAllLines(mirror, [Meta("other", "other-account"), Balance(6, 250)]);
            Scan();
            Check(Read().Contains("250 ·") && !Read().Contains('→'), "Different accounts never create a common delta");
            File.WriteAllLines(mirror, [Meta("legacy", scoped: false), Balance(7, 275), Balance(8, 280)]);
            Scan();
            Check(Read().Contains("280 ·") && Read().Contains("归属未知") && !Read().Contains('→'), "Legacy creator IDs cannot identify the charged wallet");
            File.WriteAllLines(main, [Meta("one"), Balance(9, "10"), Balance(9, "11")]);
            Scan();
            Check(Read().Contains("未提供或记录不一致") && !Read().Contains('→'), "Tied timestamps with conflicting values remain ambiguous");
            using (var database = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(data, "usage.sqlite"), Pooling = false }.ToString()))
            {
                database.Open();
                using var cmd = database.CreateCommand();
                cmd.CommandText = """
                    DELETE FROM credit_snapshots;
                    UPDATE files SET fingerprint='history-9-effort'||substr(fingerprint,instr(fingerprint,':'));
                    UPDATE history_checkpoints SET projection=json_set(projection,'$.Version','accounting-state-4');
                    """;
                cmd.ExecuteNonQuery();
            }
            Check(Scan().Updated == 2 && Read().Contains("未提供或记录不一致"), "Existing compatible source files backfill their historical credits");
            Check(Scan().Updated == 0, "Unchanged sources do not rescan for credits");
        }
        finally { if (Directory.Exists(area)) Directory.Delete(area, recursive: true); }
        Console.WriteLine("PASS: Codex credit history, scope, timestamp conflicts, historical backfill and incremental capture");
    }
}
