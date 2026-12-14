using System.Text.Json;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class FastTierIntegrationTests
{
    public static void Run(string root)
    {
        SpeedTierStoreTests.Run(root);
        SpeedTierSummaryTests.Run();
        string area = Path.Combine(root, "artifacts", "tests", "speed-tier-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(area);
        try
        {
            CodexSpeedTierReaderTests.Run(area);
            VerifyCollection(area);
            Console.WriteLine("PASS: speed tier reader, migration, persistence, filtered estimates and collection");
        }
        finally { Directory.Delete(area, recursive: true); }
    }

    private static void VerifyCollection(string area)
    {
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data");
        string sessions = Path.Combine(home, "sessions");
        Directory.CreateDirectory(sessions);
        string thread = Guid.NewGuid().ToString(), turn = Guid.NewGuid().ToString();
        string path = Path.Combine(sessions, "active.jsonl");
        static string Line(string type, object payload) => JsonSerializer.Serialize(new { type, payload, timestamp = "2026-12-02T02:00:00Z" });
        string Usage(string responseId, string turnId) => Line("token_usage_record", new
        {
            response_id = responseId, thread_id = thread, turn_id = turnId,
            usage = new { input_tokens = 100, cached_input_tokens = 40, output_tokens = 10 }
        });
        File.WriteAllLines(path, [Line("session_meta", new { id = thread }),
            Line("turn_context", new { model = "gpt-6.2-sol", turn_id = turn }),
            Usage("with-tag", turn), Usage("without-tag", Guid.NewGuid().ToString())]);
        HistoryCollector.Collect(home, data);
        string log = Path.Combine(home, "logs_2.sqlite");
        WriteFastTag(log, thread, turn);
        var unchanged = HistoryCollector.Collect(home, data);
        if (unchanged.Updated != 0 || unchanged.Failed != 0)
            throw new InvalidOperationException("A late tier tag must apply even when the session file is unchanged.");
        File.Delete(log);
        new CodexSpeedSampler(home, data).Poll(CancellationToken.None);
        using var reopened = new UsageStore(data);
        var rows = reopened.ReadAll();
        if (rows.Length != 2 || rows.Single(e => e.ResponseId == "with-tag").RequestedSpeed != RequestedSpeed.Fast ||
            rows.Single(e => e.ResponseId == "without-tag").RequestedSpeed != RequestedSpeed.Unknown ||
            rows.Sum(e => e.Total) != 220)
            throw new InvalidOperationException("A fresh process must retain the matched tier and original token totals after log rotation.");
    }

    internal static void WriteFastTag(string log, string thread, string turn)
    {
        using var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = log, Pooling = false }.ToString());
        writer.Open();
        using var command = writer.CreateCommand();
        command.CommandText = """
            CREATE TABLE logs(id INTEGER PRIMARY KEY,ts INTEGER,ts_nanos INTEGER,target TEXT,thread_id TEXT,feedback_log_body TEXT);
            INSERT INTO logs VALUES(1,10,1,'feedback_tags',$thread,$body);
            """;
        command.Parameters.AddWithValue("$thread", thread);
        command.Parameters.AddWithValue("$body", $"session_loop{{thread_id={thread}}}:turn{{turn.id={turn}}}: tags_json={{\"service_tier\":\"priority\"}}");
        command.ExecuteNonQuery();
    }
}
