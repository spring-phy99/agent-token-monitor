using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class CodexSpeedTierReaderTests
{
    // runDirectory is the caller's per-run directory under artifacts/tests.
    public static void Run(string runDirectory)
    {
        string home = Path.Combine(runDirectory, "debug-log-" + Guid.NewGuid().ToString("N"));
        const string thread = "01010101-0000-4000-8000-000000000001";
        const string other = "01010101-0000-4000-8000-000000000002";
        const string turnA = "01010101-0000-4000-8000-100000000001";
        const string turnB = "01010101-0000-4000-8000-100000000002";
        const string turnC = "01010101-0000-4000-8000-100000000003";
        const string turnD = "01010101-0000-4000-8000-100000000004";
        const string turnE = "01010101-0000-4000-8000-100000000005";
        const string fast = """{"feature.fast_mode":true,"service_tier":"priority"}""";
        const string standard = """{"feature.fast_mode":true,"service_tier":"default"}""";
        static string Tag(string threadId, string turnId, string json, string? nested = null) =>
            $"session_loop{{thread_id={threadId}}}:submission_dispatch{{op=turn}}:codex.turn_input{{turn.id=\"{turnId}\"}}:" +
            $"turn{{thread.id={threadId} turn.id={turnId}}}:session_task.run:run_turn{{conversation.id={threadId} turn.id={turnId}}}:" +
            $"run_sampling_request{{turn_id={turnId} model=fixture}}:try_run_sampling_request{{turn_id={nested ?? turnId} model=fixture}}: tags_json={json}";
        static void Require(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Speed tier reader: " + why);
        }
        try
        {
            Directory.CreateDirectory(home);
            Require(CodexSpeedTierReader.Read(home) is null && !Directory.EnumerateFiles(home).Any(), "missing optional DB stays absent");
            string db = Path.Combine(home, "logs_2.sqlite");
            using var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
            writer.Open();
            using var cmd = writer.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA wal_autocheckpoint=0;
                CREATE TABLE logs(id INTEGER PRIMARY KEY AUTOINCREMENT, ts INTEGER, ts_nanos INTEGER, target TEXT, thread_id TEXT, feedback_log_body TEXT);
                """;
            cmd.ExecuteNonQuery();
            void Add(string threadId, string body, string target = "feedback_tags", long timestamp = 17)
            {
                cmd.Parameters.Clear();
                cmd.CommandText = "INSERT INTO logs(ts,ts_nanos,target,thread_id,feedback_log_body) VALUES($ts,99,$target,$thread,$body)";
                cmd.Parameters.AddWithValue("$ts", timestamp);
                cmd.Parameters.AddWithValue("$target", target);
                cmd.Parameters.AddWithValue("$thread", threadId);
                cmd.Parameters.AddWithValue("$body", body);
                cmd.ExecuteNonQuery();
            }
            Add(thread, Tag(thread, turnA, fast));
            Add(thread, Tag(thread, turnA, fast));
            Add(thread, Tag(thread, turnB, standard));
            Add(thread, Tag(thread, turnC, standard));
            Add(thread, Tag(thread, turnC, fast));
            Add(thread, Tag(thread, turnC, fast)); // mixed observations must stay unknown
            Add(other, Tag(other, turnA, standard)); // same turn id, separate thread
            Add(thread, Tag(thread, turnD, """{"feature.fast_mode":true}"""));
            Add(thread, Tag(thread, turnD, """{"nested":{"service_tier":"priority"}}"""));
            Add(thread, Tag(thread, turnD, """{"service_tier":"""));
            Add(thread, Tag(thread, turnD, fast, turnA));
            Add(thread, Tag(thread, turnD, fast), "some_other_target");
            Add(thread, Tag(other, turnD, fast));
            Add(thread, Tag(thread, turnE, """{"service_tier":"new_tier"}"""));

            var batch = CodexSpeedTierReader.Read(home) ?? throw new InvalidOperationException("Could not read live WAL");
            var tiers = batch.Evidence.ToDictionary(x => (x.ThreadId, x.TurnId), x => x.Speed);
            Require(tiers.Count == 5 && tiers[(thread, turnA)] == RequestedSpeed.Fast && tiers[(thread, turnB)] == RequestedSpeed.Standard
                && tiers[(thread, turnC)] == RequestedSpeed.Unknown && tiers[(other, turnA)] == RequestedSpeed.Standard
                && tiers[(thread, turnE)] == RequestedSpeed.Unknown, "WAL tags, scope, feature flags and conflicts");
            Require(CodexSpeedTierReader.Read(home, batch.Cursor) is { Evidence.Count: 0 }, "unchanged tip returns no observations");
            Add(thread, Tag(thread, turnD, fast));
            var delta = CodexSpeedTierReader.Read(home, batch.Cursor);
            Require(delta is { Evidence.Count: 1 } && delta.Evidence[0] == new TurnSpeedEvidence(thread, turnD, RequestedSpeed.Fast),
                "incremental query only reads newer rows");

            // Simulate a replaced log reusing ids through the old watermark.
            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM logs; DELETE FROM sqlite_sequence WHERE name='logs'";
            cmd.ExecuteNonQuery();
            Add(thread, Tag(thread, turnB, fast), timestamp: 21);
            for (int i = 0; i < batch.Cursor.Id; i++) Add(thread, "", "other", 21);
            var replacement = CodexSpeedTierReader.Read(home, batch.Cursor);
            Require(replacement is { Evidence.Count: 1 } && replacement.Evidence[0] == new TurnSpeedEvidence(thread, turnB, RequestedSpeed.Fast),
                "reused ids do not hide earlier rows in a rotated DB");

            cmd.Parameters.Clear();
            cmd.CommandText = """
                INSERT INTO logs(ts,ts_nanos,target,thread_id,feedback_log_body) VALUES
                  (21,99,'feedback_tags',CAST($thread AS BLOB),$body),
                  (21,99,'feedback_tags',$thread,CAST($body AS BLOB)),
                  (NULL,'invalid','feedback_tags',$thread,$body)
                """;
            cmd.Parameters.AddWithValue("$thread", thread);
            cmd.Parameters.AddWithValue("$body", Tag(thread, turnA, fast));
            cmd.ExecuteNonQuery();
            Require(CodexSpeedTierReader.Read(home) is { Evidence.Count: 1 } valid && valid.Evidence[0].TurnId == turnB,
                "malformed tail timestamp and non-text identity/body preserve valid rows");
            cmd.Parameters.Clear();
            cmd.CommandText = "PRAGMA journal_mode=DELETE; BEGIN EXCLUSIVE";
            cmd.ExecuteNonQuery();
            try { Require(CodexSpeedTierReader.Read(home, batch.Cursor) is null, "exclusive lock leaves the previous cursor eligible for retry"); }
            finally
            {
                cmd.CommandText = "ROLLBACK";
                cmd.ExecuteNonQuery();
            }
            Require(CodexSpeedTierReader.Read(home, batch.Cursor)?.Evidence.Count == 1, "lock release permits replay");
            cmd.CommandText = "DROP TABLE logs";
            cmd.ExecuteNonQuery();
            Require(CodexSpeedTierReader.Read(home) is null, "unrecognized schema remains optional");
        }
        finally
        {
            if (Directory.Exists(home)) Directory.Delete(home, true);
        }
    }
}
