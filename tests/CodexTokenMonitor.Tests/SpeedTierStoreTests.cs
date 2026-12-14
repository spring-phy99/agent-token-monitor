using System.Text.Json;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class SpeedTierStoreTests
{
    public static void Run(string root)
    {
        string directory = Path.Combine(root, "artifacts", "tests", "speed-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            VerifyAccounting(directory);
            VerifyMigration(Path.Combine(directory, "migration"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string Line(string kind, object payload) =>
        JsonSerializer.Serialize(new { timestamp = "2026-12-02T12:00:00Z", type = kind, payload });

    private static string Response(string id, string? turn = null, int input = 100, string thread = "owner") =>
        Line("token_usage_record", new { response_id = id, thread_id = thread, turn_id = turn,
            usage = new { input_tokens = input, cached_input_tokens = 0, output_tokens = 10, reasoning_output_tokens = 2 } });

    private static void VerifyAccounting(string directory)
    {
        string path = Path.Combine(directory, "session.jsonl");
        string db = Path.Combine(directory, "db");
        File.WriteAllLines(path, [Line("session_meta", new { id = "owner" }),
            Line("event_msg", new { type = "turn_started", turn_id = "first" }), Response("one")]);
        using var store = new UsageStore(db);
        using var observer = new UsageStore(db);
        var marker = new TurnSpeedEvidence("owner", "first", RequestedSpeed.Fast);
        var other = new TurnSpeedEvidence("other-owner", "first", RequestedSpeed.Standard);
        Check(store.ApplySpeedEvidence([marker, other]) == 2, "marker before usage");
        void Import(bool expectIncremental)
        {
            var read = HistoryProjectionReader.Read(path, store.Checkpoint(path));
            Check(read.IsDelta == expectIncremental, "incremental checkpoint");
            store.ReplaceFile(path, Guid.NewGuid().ToString(), read.Parsed, read.Checkpoint, read.IsDelta, read.RemovedIds);
        }
        Import(false);
        var first = observer.ReadAll().Single();
        Check(first.RequestedSpeed == RequestedSpeed.Fast && first.TurnId == "first", "exact thread and active turn");
        File.AppendAllLines(path, [Response("two"),
            Line("event_msg", new { type = "turn_complete", turn_id = "first" }), Response("unattributed"),
            Line("turn_context", new { turn_id = "second" }), Response("three", "second"), Response("one", input: 120)]);
        Import(true);
        var before = observer.ReadAll().ToDictionary(e => e.ResponseId!);
        Check(before["two"].RequestedSpeed == RequestedSpeed.Fast && before["one"].RequestedSpeed == RequestedSpeed.Fast
            && before["one"].Input == 120, "checkpoint and revision preserve original turn");
        Check(before["unattributed"].TurnId is null && before["three"].RequestedSpeed == RequestedSpeed.Unknown, "completed turn and missing marker");
        Check(store.ApplySpeedEvidence([new("owner", "second", RequestedSpeed.Standard)]) == 1
            && observer.ReadAll().Single(e => e.ResponseId == "three").RequestedSpeed == RequestedSpeed.Standard, "late marker invalidates other readers");
        long revision = store.ReadUsageRevision();
        Check(store.ApplySpeedEvidence([marker]) == 0 && store.ReadUsageRevision() == revision, "duplicate is a no-op");
        using (var reopened = new UsageStore(db))
            Check(reopened.ReadAll().Single(e => e.ResponseId == "two").RequestedSpeed == RequestedSpeed.Fast, "retained without debug database");
        VerifyLegacyWriter(db, before["two"].Id);
        var compatible = observer.ReadAll();
        Check(compatible.Single(e => e.ResponseId == "two").RequestedSpeed == RequestedSpeed.Fast
            && compatible.Single(e => e.ResponseId == "old-live-response").RequestedSpeed == RequestedSpeed.Unknown, "v4 writer and captured evidence coexist");

        File.AppendAllLines(path, [Response("one", "second", input: 120)]);
        Import(true);
        Check(observer.ReadAll().Single(e => e.ResponseId == "one").RequestedSpeed == RequestedSpeed.Unknown, "conflicting turn IDs for one response");
        var same = before["two"];
        store.ReplaceFile("copy", "1", new([same with { TurnId = "second" }], new()));
        Check(observer.ReadAll().Single(e => e.ResponseId == "two").RequestedSpeed == RequestedSpeed.Unknown, "different current source heads");
        store.ReplaceFile("copy", "2", new([same], new()));
        Check(observer.ReadAll().Single(e => e.ResponseId == "two").RequestedSpeed == RequestedSpeed.Fast, "source head correction");
        Check(store.ApplySpeedEvidence([marker with { Speed = RequestedSpeed.Standard }, marker]) == 1
            && observer.ReadAll().Single(e => e.ResponseId == "two").RequestedSpeed == RequestedSpeed.Unknown, "ambiguity survives replay");

        string fork = Path.Combine(directory, "fork.jsonl");
        File.WriteAllLines(fork, [Line("session_meta", new { id = "child", forked_from_id = "owner" }),
            Line("event_msg", new { type = "turn_started", turn_id = "first" }),
            Response("parent-copy", "first"), Response("child-request", "first", thread: "child")]);
        var parsed = HistoryLogReader.Read(fork);
        store.ReplaceFile(fork, "fork", parsed);
        Check(parsed.Entries.Length == 1 && observer.ReadAll().Single(e => e.ResponseId == "child-request").RequestedSpeed == RequestedSpeed.Unknown,
            "child cannot inherit parent usage or speed");
    }

    private static void VerifyLegacyWriter(string directory, string eventId)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(directory, "usage.sqlite"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Check((long)command.ExecuteScalar()! == 4, "v4 collector can reopen the database");
        command.CommandText = """
            INSERT OR REPLACE INTO event_facts(event_id,provider,chatgpt_account,agent_kind,response_id,cache_write_input,context_conflict,context_inherited,effort)
              SELECT event_id,provider,chatgpt_account,agent_kind,response_id,cache_write_input,context_conflict,context_inherited,effort FROM event_facts WHERE event_id=$id;
            INSERT OR IGNORE INTO live_usage VALUES('old-collector','live-thread',123,'model',10,0,2,0,'api');
            INSERT INTO live_facts VALUES('old-collector','old-live-response',NULL);
            """;
        command.Parameters.AddWithValue("$id", eventId);
        command.ExecuteNonQuery();
    }

    private static void VerifyMigration(string directory)
    {
        Directory.CreateDirectory(directory);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(directory, "usage.sqlite"), Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE events(id TEXT PRIMARY KEY,thread_id TEXT NOT NULL,parent_id TEXT,agent TEXT NOT NULL,
                  at_ms INTEGER,model TEXT NOT NULL,project TEXT NOT NULL,input INTEGER,cached INTEGER,output INTEGER,reasoning INTEGER,evidence TEXT NOT NULL);
                INSERT INTO events VALUES('old','owner',NULL,'',0,'model','',100,0,10,2,'old');
                CREATE TABLE event_facts(event_id TEXT PRIMARY KEY,provider TEXT,chatgpt_account INTEGER,agent_kind TEXT,
                  response_id TEXT,cache_write_input INTEGER,context_conflict INTEGER,context_inherited INTEGER,effort TEXT);
                CREATE TABLE live_facts(event_id TEXT PRIMARY KEY,response_id TEXT,cache_write_input INTEGER);
                CREATE TABLE event_conflicts(event_id TEXT PRIMARY KEY,detected_at INTEGER NOT NULL);
                CREATE TABLE history_checkpoints(path TEXT PRIMARY KEY,projection TEXT NOT NULL);
                INSERT INTO history_checkpoints VALUES('old-session','retained');
                PRAGMA user_version=4;
                """;
            command.ExecuteNonQuery();
        }
        using var store = new UsageStore(directory);
        store.ApplySpeedEvidence([new("owner", "first", RequestedSpeed.Fast)]);
        var old = store.ReadAll().Single();
        Check(old.Total == 110 && old.RequestedSpeed == RequestedSpeed.Unknown && old.TurnId is null, "v4 rows preserved without invented tiers");
        using var inspect = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(directory, "usage.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        inspect.Open();
        using var read = inspect.CreateCommand();
        read.CommandText = "SELECT projection FROM history_checkpoints WHERE path='old-session'";
        Check((string?)read.ExecuteScalar() == "retained", "v4 checkpoints retained");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Fast mode storage: " + description);
    }
}
