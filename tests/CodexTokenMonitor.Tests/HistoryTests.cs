using System.Text;
using System.Text.Json;
using CodexTokenMonitor.History;
using ZstdSharp;

internal static class HistoryTests
{
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool yes, string message) { checks++; if (!yes) throw new InvalidOperationException("History: " + message); }
        string area = Path.Combine(root, "artifacts/tests/history-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), sessions = Path.Combine(home, "sessions");
        Directory.CreateDirectory(sessions);
        string Meta(string id, string? parent = null) => JsonSerializer.Serialize(new
        {
            timestamp = "2026-10-08T00:00:00Z", type = "session_meta", payload = new
            { id, cwd = @"D:\science", forked_from_id = parent, source = parent is null ? (object)"vscode" : new { subagent = new { thread_spawn = new { parent_thread_id = parent } } } }
        }) + "\n";
        string Usage(string id, string thread, string at, int input = 100, int output = 10) => JsonSerializer.Serialize(new
        {
            timestamp = at, type = "token_usage_record", payload = new
            { response_id = id, thread_id = thread, turn_id = "turn-" + id, usage = new { input_tokens = input, cached_input_tokens = input / 2, output_tokens = output, reasoning_output_tokens = 2 } }
        }) + "\n";
        string Context = "{\"type\":\"turn_context\",\"payload\":{\"model\":\"test-model\",\"cwd\":\"D:\\\\science\"}}\n";
        string a = Path.Combine(sessions, "main.jsonl");
        string original = Meta("main") + Context + Usage("before", "main", "2026-10-08T15:59:59.999Z")
            + Usage("midnight", "main", "2026-10-08T16:00:00Z") + Usage("late", "main", "2026-10-18T01:00:00Z");
        File.WriteAllText(a, original);
        using (var compressor = new Compressor()) File.WriteAllBytes(a + ".zst", compressor.Wrap(Encoding.UTF8.GetBytes(original)).ToArray());
        Check(HistoryCollector.Discover(home).Length == 1, "Prefer plain copy over compressed copy");
        string child = Meta("child", "main") + Context + Usage("copied", "main", "2026-10-09T01:00:00Z") + Usage("child-call", "child", "2026-10-18T02:00:00Z", 200, 20);
        string childPath = Path.Combine(sessions, "child.jsonl.zst");
        using (var compressor = new Compressor()) File.WriteAllBytes(childPath, compressor.Wrap(Encoding.UTF8.GetBytes(child)).ToArray());
        var first = HistoryCollector.Collect(home, data);
        Check(first.Updated == 2 && first.Compressed == 1 && first.Failed == 0, "Import compressed and plain files");
        Check(first.Inherited == 1, "Exclude copied parent response");
        using (var store = new UsageStore(data))
        {
            var rows = store.ReadAll();
            Check(rows.Length == 4, "Four own requests after source deduplication");
            Check(rows.Single(e => e.At == DateTimeOffset.Parse("2026-10-08T16:00:00Z").ToUnixTimeMilliseconds()).Day == "2026-10-09", "Shanghai midnight boundary");
            Check(rows.Count(e => e.Agent == "子智能体" && e.ParentId == "main") == 1, "Child attribution");
            var totals = UsageTotals.Of(rows); Check(totals.Total == 550 && totals.Reasoning == 8, "Reasoning/cache not added to total");
            var daily = HistoryQuery.Daily(rows, "2026-10-08", "2026-10-18");
            Check(daily.Length == 11 && daily.Count(d => d.Totals.Requests == 0) == 8, "Fill every missed calendar date");
            var tree = HistoryQuery.Sessions(rows, rows);
            Check(tree.Length == 2 && tree[0].Subtree.Total == 550 && tree[1].Own.Total == 220 && tree[1].Depth == 1, "Own versus subtree accounting");
            var filtered = HistoryQuery.Apply(rows, new(FirstDay: "2026-10-09", LastDay: "2026-10-09"), new());
            Check(filtered.Length == 1, "Day filter includes start and excludes next midnight");
            var settings = new HistorySettings { Projects = [new(@"D:\science", "实验"), new(@"E:\science", "实验")] };
            Check(settings.ProjectKey(@"D:\science") == settings.ProjectKey(@"E:\science"), "Merge directory aliases");
            settings.Save(data); Check(HistorySettings.Load(data).ProjectName(@"D:\science") == "实验", "Persist project aliases");
        }
        var second = HistoryCollector.Collect(home, data);
        Check(second.Updated == 0 && second.Unchanged == 2 && second.Records == 4, "Unchanged refresh is idempotent");
        File.AppendAllText(a, Usage("added", "main", "2026-10-19T02:00:00Z"));
        Check(HistoryCollector.Collect(home, data).Records == 5, "Catch up on appended history");
        string archive = Path.Combine(home, "archived_sessions"); Directory.CreateDirectory(archive);
        File.Move(a, Path.Combine(archive, "main.jsonl")); File.Delete(a + ".zst");
        Check(HistoryCollector.Collect(home, data).Records == 5, "Archive moves do not duplicate requests");
        byte[] validCompressed = File.ReadAllBytes(childPath); File.WriteAllBytes(childPath, [1, 2, 3, 4]);
        var failed = HistoryCollector.Collect(home, data);
        Check(failed.Failed == 1 && failed.Records == 5, "Unparseable replacement preserves indexed usage");
        File.WriteAllBytes(childPath, validCompressed);
        Check(HistoryCollector.Collect(home, data).Failed == 0, "Retry after source recovery");
        File.Delete(childPath);
        Check(HistoryCollector.Collect(home, data).Records == 5, "Retain indexed history when sources disappear");
        string mixed = Meta("mixed") + Context + "{\"type\":\"turn_context\",\"payload\":{\"turn_id\":\"turn-modern\"}}\n"
            + "{\"timestamp\":\"2026-10-19T03:00:00Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"input_tokens\":100,\"cached_input_tokens\":50,\"output_tokens\":10,\"reasoning_output_tokens\":2}}}}\n"
            + Usage("modern", "mixed", "2026-10-19T03:00:00Z") + "{bad-json}\n" + "{\"unfinished\":";
        string mixedPath = Path.Combine(sessions, "mixed.jsonl"); File.WriteAllText(mixedPath, mixed);
        var parsed = HistoryLogReader.Read(mixedPath);
        Check(parsed.Entries.Length == 1 && parsed.Diagnostics.Malformed == 1 && parsed.Diagnostics.PendingTail == 1, "Modern/legacy precedence and incomplete tail");
        string frames = Path.Combine(sessions, "frames.jsonl.zst");
        using (var compressor = new Compressor())
        {
            byte[] x = compressor.Wrap(Encoding.UTF8.GetBytes(Meta("frames") + Context)).ToArray();
            byte[] y = compressor.Wrap(Encoding.UTF8.GetBytes(Usage("frame-call", "frames", "2026-10-19T04:00:00Z"))).ToArray();
            File.WriteAllBytes(frames, x.Concat(y).ToArray());
        }
        Check(HistoryLogReader.Read(frames).Entries.Length == 1, "Concatenated zstd frames");
        string zero = Path.Combine(sessions, "zero.jsonl"); File.WriteAllText(zero, Meta("zero") + Context + Usage("zero", "zero", "2026-10-19T05:00:00Z", 0));
        Check(HistoryLogReader.Read(zero).Diagnostics.InvalidUsage == 0, "Zero input and zero cache are valid counts");
        Check(!File.ReadAllText(Path.Combine(data, "settings.json")).Contains("prompt", StringComparison.OrdinalIgnoreCase), "Metadata-only settings");
        // Older forks replay parent events with NEW outer timestamps, while
        // task_started.started_at retains its original Unix-second timestamp.
        string ReplayStart(string turn, string originalAt) => JsonSerializer.Serialize(new { timestamp = "2026-10-08T00:00:01Z", type = "event_msg",
            payload = new { type = "task_started", turn_id = turn, started_at = DateTimeOffset.Parse(originalAt).ToUnixTimeSeconds() } }) + "\n";
        string Legacy(string at, int input) => JsonSerializer.Serialize(new { timestamp = at, type = "event_msg", payload = new { type = "token_count",
            info = new { last_token_usage = new { input_tokens = input, cached_input_tokens = input / 2, output_tokens = 10, reasoning_output_tokens = 2 },
                total_token_usage = new { input_tokens = input, cached_input_tokens = input / 2, output_tokens = 10, reasoning_output_tokens = 2 } } } }) + "\n";
        string replayPath = Path.Combine(sessions, "rewritten-fork.jsonl");
        string replay = Meta("replay-child", "main") + Context + ReplayStart("parent-old-turn", "2026-10-07T23:00:00Z")
            + Legacy("2026-10-08T00:00:01.001Z", 1000) + ReplayStart("own-turn", "2026-10-08T00:00:02Z") + Context
            + Legacy("2026-10-08T00:00:03Z", 200);
        File.WriteAllText(replayPath, replay);
        var replayParsed = HistoryLogReader.Read(replayPath);
        Check(replayParsed.Entries.Length == 1 && replayParsed.Entries[0].Total == 210 && replayParsed.Diagnostics.Inherited == 1,
            "Exclude rewritten-time parent history using the original task start, retain the child's own request");
        using (var compressor = new Compressor()) File.WriteAllBytes(replayPath + ".zst", compressor.Wrap(Encoding.UTF8.GetBytes(replay)).ToArray());
        Check(HistoryLogReader.Read(replayPath + ".zst").Entries.SequenceEqual(replayParsed.Entries), "Rewritten-time fork filtering is identical for plain and compressed logs");
        string turnContext(string turn) => JsonSerializer.Serialize(new { timestamp = "2026-10-08T00:00:01Z", type = "turn_context", payload = new { turn_id = turn, model = "test-model" } }) + "\n";
        string oldTurn = Guid.CreateVersion7(DateTimeOffset.Parse("2026-10-07T23:00:00Z")).ToString();
        string ownTurn = Guid.CreateVersion7(DateTimeOffset.Parse("2026-10-08T00:00:02Z")).ToString();
        File.WriteAllText(replayPath, Meta("replay-child", "main") + turnContext(oldTurn) + Legacy("2026-10-08T00:00:01Z", 1000)
            + turnContext(ownTurn) + Legacy("2026-10-08T00:00:03Z", 200));
        Check(HistoryLogReader.Read(replayPath).Entries.Single().Total == 210, "UUIDv7 turn creation provides a fallback when replayed history lacks original task-start metadata");
        File.WriteAllText(replayPath, Meta("replay-child", "main") + ReplayStart("parent-old-turn", "2026-10-07T23:00:00Z") + Context
            + Legacy("2026-10-08T00:00:01.001Z", 1000) + ReplayStart("own-turn", "2026-10-08T00:00:02Z") + Legacy("2026-10-08T00:00:03Z", 200));
        var inheritedModel = HistoryLogReader.Read(replayPath).Entries.Single();
        Check(inheritedModel.Model == "test-model" && inheritedModel.Total == 210, "Retain inherited model metadata when the child omits it, without counting parent usage");
        Console.WriteLine($"PASS: {checks} history assertions (zstd, catch-up, dates, deduplication, ownership, persistence).");
    }
}
