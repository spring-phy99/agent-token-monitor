using System.Text.Json;
using CodexTokenMonitor.History;

internal static class CodexQuotaTests
{
    internal static void Run(string root)
    {
        string area = Path.Combine(root, "artifacts", "tests", "codex-quota-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(area, "test.jsonl");
        const long reset = 1_796_889_335;
        static string Token(int second, object limits) => JsonSerializer.Serialize(new
        {
            timestamp = $"2026-12-04T06:00:{second:00}Z", type = "event_msg", payload = new { type = "token_count", rate_limits = limits }
        });
        static object Window(int minutes, decimal used, long? resetsAt = reset) =>
            new { window_minutes = minutes, used_percent = used, resets_at = resetsAt };
        static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Codex quota: " + message);
        }

        try
        {
            Directory.CreateDirectory(area);
            const string meta = """{"type":"session_meta","payload":{"id":"one","creator_account_id":"private-account","account_scoped":true}}""";
            File.WriteAllLines(path, [meta,
                Token(0, new { limit_id = "codex", primary = Window(10080, 42), secondary = (object?)null }),
                Token(1, new { limit_id = "review", primary = Window(300, 0), secondary = Window(10080, 100) }),
                Token(2, new { primary = Window(0, 15), secondary = Window(300, 100.1m) }),
                Token(3, new { primary = new { window_minutes = 300 }, secondary = Window(10080, -1) })]);
            var first = HistoryProjectionReader.Read(path, null);
            var rows = first.Parsed.QuotaObservations;
            Check(rows.Length == 3 && rows[0].WindowMinutes == 10080 && rows[0].RemainingPercent == 58 &&
                rows[0].ResetsAt?.ToUnixTimeSeconds() == reset && rows[0].ObservedAt.Minute == 0, "weekly-only primary and reset timestamp");
            Check(rows[1].Pool == "review" && rows[1].RemainingPercent == 100 && rows[2].RemainingPercent == 0, "pool identity and valid endpoints");
            string account = rows[0].AccountKey;
            Check(account.Length > 0 && !account.Contains("private-account"), "account-scoped observation omits private identity");
            File.AppendAllText(path, Token(4, new { primary = Window(300, 12.5m, long.MaxValue) }) + "\n");
            var next = HistoryProjectionReader.Read(path, first.Checkpoint);
            var only = next.Parsed.QuotaObservations.Single();
            Check(next.Incremental && only.AccountKey == account && only.Pool == "codex" && only.RemainingPercent == 87.5 && only.ResetsAt is null,
                "incremental scope, decimal usage, optional reset and legacy unnamed limit");
            var replay = HistoryProjectionReader.Read(path, next.Checkpoint! with { Version = "accounting-state-5-credits" });
            Check(!replay.Incremental && replay.Parsed.QuotaObservations.Length == 4, "old checkpoints backfill historical windows");
            File.WriteAllLines(path, ["""{"type":"session_meta","payload":{"id":"child","forked_from_id":"parent","timestamp":"2026-12-04T06:00:08Z"}}""",
                Token(6, new { primary = Window(300, 18) }), Token(6, new { primary = Window(300, 18) }),
                Token(9, new { primary = Window(300, 28) })]);
            var child = HistoryProjectionReader.Read(path, null).Parsed.QuotaObservations.Single();
            Check(child.RemainingPercent == 72 && child.AccountKey == "", "parent replay excluded and unscoped session remains anonymous");
        }
        finally { if (Directory.Exists(area)) Directory.Delete(area, recursive: true); }
        Console.WriteLine("PASS: Codex quota source windows, account scope, backfill and incremental capture");
    }
}
