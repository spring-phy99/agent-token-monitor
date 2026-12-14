using System.Text;
using System.Text.Json;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class StoreOptimizationTests
{
    public static void Run(string root)
    {
        string area = Path.Combine(root, "artifacts", "tests", "store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(area);
        try { RunCases(area); }
        finally { Directory.Delete(area, recursive: true); }
    }

    private static void RunCases(string area)
    {
        int checks = 0;
        void Check(bool condition, string label) { checks++; if (!condition) throw new InvalidOperationException(label); }
        const long at = 1792454400000;
        UsageEntry Entry(string id, long input = 100, bool? account = false) => new(id, "thread", null, "主会话", at, "gpt-6.1-sol", "", input, 0, 10, 0, "逐请求记录")
            { Context = new("openai", account, ""), ResponseId = id };
        string revisionData = Path.Combine(area, "usage-revision");
        using (var reader = new UsageStore(revisionData))
        using (var writer = new UsageStore(revisionData))
        {
            var empty = reader.ReadSnapshot();
            writer.SetMetadata("last_source_audit", "2026-12-02");
            Check(writer.ReadUsageRevision() == empty.Revision, "A scan bookkeeping change leaves the usage snapshot current");
            var live = new RealtimeUsage("live", "live-thread", at, "gpt-6.1-sol", 100, 0, 10, 0, "api") { ResponseId = "live-response" };
            writer.AppendRealtime([live]);
            var added = reader.ReadSnapshot();
            Check(added.Revision > empty.Revision && added.Records.Length == 1, "A different connection immediately sees the committed live usage revision");
            writer.AppendRealtime([live]);
            Check(reader.ReadUsageRevision() == added.Revision, "Retrying identical telemetry leaves the usage revision unchanged");
            writer.AssignRealtimeProject("live-thread", @"D:\chosen");
            using var reopened = new UsageStore(revisionData);
            var assigned = reopened.ReadSnapshot();
            Check(assigned.Revision > added.Revision && assigned.Records.Single().Project == @"D:\chosen"
                && added.Records.Single().Project.Length == 0, "Changing project attribution updates a reopened connection without changing the row count or an earlier snapshot");
            writer.AppendRealtime([live with { CacheWriteInput = 20 }]);
            var enriched = reader.ReadSnapshot();
            Check(enriched.Revision > assigned.Revision && enriched.Records.Single().CacheWriteInput == 20, "A same-ID telemetry enrichment advances the snapshot revision");
            writer.ReplaceFile("file", "1", new([Entry("log")], new()));
            var inserted = reader.ReadSnapshot();
            writer.ReplaceFile("file", "2", new([Entry("log", input: 140)], new()));
            var replaced = reader.ReadSnapshot();
            Check(inserted.Revision > enriched.Revision && replaced.Revision > inserted.Revision
                && replaced.Records.Single(e => e.Id == "log").Input == 140, "File insertion and replacement are visible across connections");
            writer.BeginBatch();
            try { writer.ReplaceFile("temp", "1", new([Entry("uncommitted")], new())); }
            finally { writer.RollbackBatch(); }
            Check(reader.ReadUsageRevision() == replaced.Revision && reader.ReadAll().All(e => e.Id != "uncommitted"),
                "Rolling back an import also rolls back its revision increment");
        }
        using (var store = new UsageStore(Path.Combine(area, "contexts")))
        {
            store.ReplaceFile("a", "1", new([Entry("first")], new()));
            store.ReplaceFile("b", "1", new([Entry("second", account: true)], new()));
            Check(store.ReadAll().Single(e => e.Id == "first").Context.ChatGptAccount == false, "Later thread identity cannot change earlier event");
            store.ReplaceFile("c", "1", new([Entry("first", account: true)], new()));
            var first = store.ReadAll().Single(e => e.Id == "first");
            Check(first.ContextConflict && first.Context.ChatGptAccount is null, "Conflicting evidence on same event is unknown");
            Check(store.ContextConflicts == 1, "Identity conflict is observable");
            store.ReplaceFile("new", "1", new([Entry("revision", 220) with { At = at + 1000 }], new()));
            store.ReplaceFile("old", "1", new([Entry("revision", 200)], new()));
            Check(store.ReadAll().Single(e => e.Id == "revision").Input == 220 && store.UsageConflicts == 1, "Old source cannot overwrite newer same-ID usage and conflict stays visible");
            store.ReplaceFile("late-notification", "1", new([Entry("second", account: true) with { At = at + 86400000, Model = "new-context-model" }], new()));
            var repeated = store.ReadAll().Single(e => e.Id == "second");
            Check(repeated.At == at && repeated.Model == "gpt-6.1-sol", "Identical stable response notification cannot shift day or context model");
            Check(repeated.UsageConflict, "Different model observations remain visible as a conflict");
            store.ReplaceFile("explicit-revision", "1", new([Entry("second", account: true) with
                { At = at + 1000, Model = "gpt-6.1-terra", Evidence = "逐请求记录 · 已修订" }], new()));
            var corrected = store.ReadAll().Single(e => e.Id == "second");
            Check(corrected.At == at + 1000 && corrected.Model == "gpt-6.1-terra" && corrected.UsageConflict,
                "Explicit model-only revision replaces the complete observation and retains conflict evidence");
        }
        using (var store = new UsageStore(Path.Combine(area, "retention")))
        {
            store.ReplaceFile("source", "1", new([Entry("a"), Entry("b")], new()));
            store.ReplaceFile("source", "2", new([Entry("b")], new()));
            Check(store.ReadAll().Sum(e => e.Input) == 200 && store.RetainedSourceRecords == 1, "Truncation retains known usage with source gap");
            store.ReplaceFile("source", "3", new([Entry("c", 200)], new()), incremental: true);
            Check(store.ReadAll().Length == 3, "Delta insertion leaves prior evidence intact");
            store.ReplaceFile("source", "4", new([], new()), incremental: true, supersededIds: ["a"]);
            Check(store.ReadAll().Length == 2 && store.RetainedSourceRecords == 0, "Explicit replacement removes only confirmed superseded identity");
        }
        using (var store = new UsageStore(Path.Combine(area, "reconcile")))
        {
            var log = Entry("response-A") with { Id = UsageEntry.Hash("response:thread:response-A") };
            store.ReplaceFile("source", "1", new([log], new()));
            store.AppendRealtime([new("same", "thread", at + 50, "gpt-6.1-sol", 100, 0, 10, 0, "api"),
                new("unknown", "thread", at + 300000, "gpt-6.1-sol", 200, 0, 20, 0, "api")]);
            Check(store.ReadAll().Length == 1 && store.Reconciliation().Matched == 1, "Near unique equal observation reconciles without double count");
            Check(store.ReadPendingRealtime().Single().Entry.Input == 200 && store.Reconciliation().PendingInput == 200, "Unmatched no-ID observation is visible but not invented certainty");
            store.AppendRealtime([new("known", "thread", at + 400000, "gpt-6.1-sol", 300, 0, 30, 0, "api") { ResponseId = "response-B" }]);
            Check(store.ReadAll().Sum(e => e.Input) == 400, "Independent stable response supplements partial log history");
            store.AppendRealtime([new("exact", "thread", at + 400001, "gpt-6.1-sol", 100, 0, 10, 0, "api") { ResponseId = "response-A" }]);
            Check(store.ReadAll().Sum(e => e.Input) == 400 && store.Reconciliation().Matched == 1 && store.Reconciliation().Pending == 2,
                "Exact cross-source ID reserves the log before weaker matching");
            var weakA = log with { Id = "weakA", ResponseId = null, At = at + 50 };
            var weakB = weakA with { Id = "weakB", At = at + 100 };
            var ambiguous = UsageReconciliation.Build([log], [weakA, weakB]);
            var reversed = UsageReconciliation.Build([log], [weakB, weakA]);
            Check(ambiguous.Summary.Matched == 0 && ambiguous.Summary.Pending == 2
                && ambiguous.Pending.SequenceEqual(reversed.Pending), "Competing weak observations remain pending in either arrival order");
        }
        string migration = Path.Combine(area, "migration"); Directory.CreateDirectory(migration);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(migration, "usage.sqlite"), Pooling = false }.ToString()))
        {
            db.Open(); using var command = db.CreateCommand(); command.CommandText = """
                CREATE TABLE events(id TEXT PRIMARY KEY,thread_id TEXT NOT NULL,parent_id TEXT,agent TEXT NOT NULL,at_ms INTEGER,model TEXT NOT NULL,project TEXT NOT NULL,input INTEGER,cached INTEGER,output INTEGER,reasoning INTEGER,evidence TEXT NOT NULL);
                CREATE TABLE accounting_context(thread_id TEXT PRIMARY KEY,provider TEXT NOT NULL,chatgpt_account INTEGER,agent_kind TEXT NOT NULL);
                INSERT INTO events VALUES('old','thread',NULL,'自动审查',1792454400000,'codex-auto-review','',100,0,10,0,'逐请求记录');
                INSERT INTO accounting_context VALUES('thread','chatgpt',1,'guardian');
                """; command.ExecuteNonQuery();
        }
        using (var store = new UsageStore(migration)) Check(store.ReadAll().Single().ContextInferred, "Legacy thread context migration retains its inferential status");
        using (var store = new UsageStore(migration)) Check(store.CountAll() == 1, "Migration is restart-idempotent");
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "collector"); Directory.CreateDirectory(Path.Combine(home, "sessions"));
        string path = Path.Combine(home, "sessions", "rollout-test.jsonl");
        string Header() => JsonSerializer.Serialize(new { timestamp = "2026-10-20T00:00:00Z", type = "session_meta", payload = new { id = "verify-thread", timestamp = "2026-10-20T00:00:00Z" } });
        string Row(int n, int input) => JsonSerializer.Serialize(new { timestamp = $"2026-10-20T00:00:{n:00}Z", type = "token_usage_record", payload = new { response_id = "r" + n, thread_id = "verify-thread", usage = new { input_tokens = input, cached_input_tokens = 0, output_tokens = 10, reasoning_output_tokens = 0 } } });
        File.WriteAllText(path, Header() + "\n" + string.Join('\n', Enumerable.Range(1, 20).Select(n => Row(n, 100))) + "\n", new UTF8Encoding(false));
        HistoryCollector.Collect(home, data); DateTime write = File.GetLastWriteTimeUtc(path);
        string original = File.ReadAllText(path); File.WriteAllText(path, original.Replace(Row(11, 100), Row(11, 900)), new UTF8Encoding(false)); File.SetLastWriteTimeUtc(path, write);
        HistoryCollector.Collect(home, data, verifyUnchanged: true);
        using (var store = new UsageStore(data)) Check(store.ReadAll().Sum(e => e.Input) == 2800, "Strong verification detects unchanged-metadata middle modification");
        File.AppendAllText(path, Row(21, 100) + "\n", new UTF8Encoding(false)); HistoryCollector.Collect(home, data);
        using (var store = new UsageStore(data)) Check(store.ReadAll().Sum(e => e.Input) == 2900, "Append after strong verification uses refreshed checkpoint");
        foreach (var (name, timestamp, intervening) in new[]
        {
            ("later", "2026-10-21T00:00:00Z", 1),
            ("missing", (string?)null, 1),
            ("older", "2026-10-19T00:00:00Z", 1),
            ("outside-checkpoint", "2026-10-19T00:00:00Z", 129),
        })
        {
            string logHome = Path.Combine(area, name, "home");
            string imported = Path.Combine(area, name, "incremental"), fresh = Path.Combine(area, name, "fresh");
            string file = Path.Combine(logHome, "sessions", "fixture.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string Revision(int n, int output, string? time) => JsonSerializer.Serialize(new { timestamp = time,
                type = "token_usage_record", payload = new { response_id = "r" + n, thread_id = "verify-thread",
                    model = "gpt-6.1-sol", usage = new { input_tokens = 1000, cached_input_tokens = 500, output_tokens = output, reasoning_output_tokens = 0 } } });
            const string initialTime = "2026-10-20T01:00:00Z";
            File.WriteAllLines(file, new[] { Header(), Revision(0, 10, initialTime) }
                .Concat(Enumerable.Range(1, intervening).Select(n => Revision(n, 7, initialTime))));
            HistoryCollector.Collect(logHome, imported);
            if (name == "missing")
            {
                // A schema-2 index can already contain the historical false conflict.
                using var old = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = Path.Combine(imported, "usage.sqlite"), Pooling = false }.ToString());
                old.Open();
                using var downgrade = old.CreateCommand();
                downgrade.CommandText = """
                    DROP TABLE source_heads;
                    INSERT OR IGNORE INTO event_conflicts SELECT id,0 FROM events;
                    PRAGMA user_version=2;
                    """;
                downgrade.ExecuteNonQuery();
            }
            File.AppendAllLines(file, [Revision(0, 20, timestamp)]);
            var scan = HistoryCollector.Collect(logHome, imported);
            Check(scan.Failed == 0 && scan.RevisedResponses == 1 && scan.UsageConflicts == 0
                && scan.IncrementalFiles == (name is "outside-checkpoint" or "missing" ? 0 : 1), name + " correct append or replay path");
            HistoryCollector.Collect(logHome, fresh);
            UsageEntry[] Read(string directory)
            { using var store = new UsageStore(directory); return store.ReadAll(); }
            var expected = Read(fresh);
            var updated = expected.Single(e => e.ResponseId == "r0");
            Check(updated.Output == 20 && updated.At == (timestamp is null ? null : DateTimeOffset.Parse(timestamp).ToUnixTimeMilliseconds())
                && !updated.UsageConflict && ApiPricing.Estimate([updated], new()).Usd == .00125m, name + " independent revision and pricing expectation");
            Check(Read(imported).SequenceEqual(expected), name + " reopened incremental view equals fresh import");
            HistoryCollector.Collect(logHome, imported, verifyUnchanged: true);
            Check(Read(imported).SequenceEqual(expected), name + " strong verification preserves the same projectable ledger");
        }
        var firstSource = Entry("shared");
        var secondSource = firstSource with { Input = 75, At = at + 2000 };
        using (var forward = new UsageStore(Path.Combine(area, "forward")))
        using (var backward = new UsageStore(Path.Combine(area, "backward")))
        {
            forward.ReplaceFile("a", "1", new([firstSource], new()));
            forward.ReplaceFile("b", "1", new([secondSource], new()));
            backward.ReplaceFile("b", "1", new([secondSource], new()));
            backward.ReplaceFile("a", "1", new([firstSource], new()));
            Check(forward.ReadAll().SequenceEqual(backward.ReadAll()) && forward.ReadAll().Single().UsageConflict,
                "True cross-source conflicts are independent of collection order");
            forward.ReplaceFile("a", "2", new([secondSource], new()));
            Check(!forward.ReadAll().Single().UsageConflict && forward.UsageConflicts == 0,
                "Only the current independent source heads contribute to conflicts");
        }
        Console.WriteLine($"PASS: {checks} storage/reconciliation/verification assertions; isolated output: {area}");
    }
}
