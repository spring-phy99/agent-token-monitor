using System.Text.Json;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

internal static class CoreOptimizationTests
{
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool v, string why) { checks++; if (!v) throw new InvalidOperationException(why); }
        var m = new Measurements();
        m.Feed(new(10000, "session_meta", "", Id: "child") { ParentId = "parent", CreatedAt = 10000 });
        m.Feed(new(2000, "token_usage_record", "", Id: "p", ThreadId: "parent", Usage: new(100, 0, 100, 0)));
        m.Feed(new(12000, "turn_context", "", Model: "context", TurnId: "turn"));
        m.Feed(new(14000, "token_usage_record", "", Id: "c", ThreadId: "child", Model: "actual", Usage: new(10, 0, 10, 0)));
        Check(m.Samples.Count == 1 && m.Samples[0].Usage.Output == 10 && m.Samples[0].Model == "actual", "Shared owner filtering/model provenance");
        m.Feed(new(86400001, "token_usage_record", "", Id: "c", ThreadId: "child", Model: "corrected", Usage: new(20, 0, 20, 0)));
        Check(m.Samples.Single().Usage.Input == 20 && m.Samples[0].At == 86400001 && m.RevisedResponses == 1, "Revision replaces a complete observation");
        m = new(); m.Feed(new(1, "turn_context", "", TurnId: "turn"));
        m.Feed(new(2000, "event_msg", "token_count", Usage: new(100, 0, 10, 0), Total: new(100, 0, 10, 0)));
        m.Feed(new(6000, "token_usage_record", "", Id: "different", Usage: new(200, 0, 20, 0)));
        Check(m.Samples.Sum(s => s.Usage.Input) == 300, "One native record does not erase an independent legacy response");
        m.Feed(new(9000, "token_usage_record", "", Id: "matching", Usage: new(100, 0, 10, 0) { CacheWriteInput = 0 }));
        Check(m.Samples.Count == 2 && m.LegacySamples == 0 && m.SupersededSamples.Count == 1, "Delayed matching native supersedes only one equal legacy record");
        m = new(); m.Feed(new(1, "event_msg", "token_count", Usage: new(29976, 0, 464, 0), Total: new(110919, 58496, 1574, 346)));
        Check(m.UnallocatedInput == 80943 && m.UnallocatedOutput == 1110 && m.Samples.Count == 1, "Initial baseline is reported without inventing a request");

        string area = Path.Combine(root, "artifacts/optimization-20261029/core/cases-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(area);
        string path = Path.Combine(area, "active.jsonl");
        string Meta() => JsonSerializer.Serialize(new { timestamp = "2026-10-29T00:00:00Z", type = "session_meta", payload = new { id = "owner", cwd = "test" } }) + "\n";
        string Native(int id, int value = 100) => JsonSerializer.Serialize(new { timestamp = "2026-10-29T00:00:05Z", type = "token_usage_record", payload = new { response_id = "r" + id, thread_id = "owner", usage = new { input_tokens = value, cached_input_tokens = 0, output_tokens = 10, reasoning_output_tokens = 2, cache_write_input_tokens = 0 } } }) + "\n";
        File.WriteAllText(path, Meta() + string.Concat(Enumerable.Range(0, 1000).Select(i => Native(i))));
        var first = HistoryProjectionReader.Read(path, null);
        Check(first.Parsed.Entries.Length == 1000 && first.Checkpoint!.Events.Length == 0 && first.Checkpoint.State!.Recent.Length <= 128, "Compact state has bounded reconciliation window");
        var rows = first.Parsed.Entries.ToDictionary(e => e.Id);
        var cursor = JsonSerializer.Deserialize<HistoryCheckpoint>(JsonSerializer.Serialize(first.Checkpoint));
        File.AppendAllText(path, Native(1000));
        var next = HistoryProjectionReader.Read(path, cursor);
        Check(next.IsDelta && next.Parsed.Entries.Length == 1 && next.Parsed.Entries[0].CacheWriteInput == 0, "Append emits only delta, preserving cache-write observation");
        foreach (var id in next.RemovedIds) rows.Remove(id); foreach (var e in next.Parsed.Entries) rows[e.Id] = e;
        Check(rows.Values.Sum(e => e.Input) == 100100 && rows.Count == 1001, "Independent arithmetic for cumulative delta persistence");
        var idle = HistoryProjectionReader.Read(path, next.Checkpoint);
        Check(idle.BytesRead == 0 && idle.Parsed.Entries.Length == 0, "No-change scan emits no write set");
        File.AppendAllText(path, Native(1000, 220).TrimEnd());
        var eof = HistoryProjectionReader.Read(path, idle.Checkpoint);
        Check(eof.Parsed.Entries.Single().Input == 220, "Valid EOF correction is visible");
        File.AppendAllText(path, "\n" + Native(1001));
        var after = HistoryProjectionReader.Read(path, eof.Checkpoint);
        foreach (var e in after.Parsed.Entries) rows[e.Id] = e;
        Check(rows.Values.Sum(e => e.Input) == 100320 && rows.Count == 1002, "EOF replay plus append is idempotent by response identity");
        // A compatibility notice arriving beyond the compact cursor window must
        // trigger a full reconciliation, not become a second counted response.
        string late = JsonSerializer.Serialize(new { timestamp = "2026-10-29T00:00:05Z", type = "event_msg", payload = new { type = "token_count", info = new {
            last_token_usage = new { input_tokens = 100, cached_input_tokens = 0, output_tokens = 10, reasoning_output_tokens = 2 },
            total_token_usage = new { input_tokens = 100, cached_input_tokens = 0, output_tokens = 10, reasoning_output_tokens = 2 } } } }) + "\n";
        // No turn ID means a near-time match is necessary; all fixture responses
        // use the same timestamp and the recent window can legitimately match one.
        File.AppendAllText(path, late);
        var notice = HistoryProjectionReader.Read(path, after.Checkpoint);
        foreach (var id in notice.RemovedIds) rows.Remove(id); foreach (var e in notice.Parsed.Entries) rows[e.Id] = e;
        Check(rows.Count == 1002, "Late duplicate notification does not add a request");

        string distant = Path.Combine(area, "distant.jsonl");
        File.WriteAllText(distant, Meta() + "{\"type\":\"turn_context\",\"payload\":{\"turn_id\":\"turn\"}}\n"
            + Native(0, 777) + string.Concat(Enumerable.Range(1, 300).Select(i => Native(i))));
        var beforeDistant = HistoryProjectionReader.Read(distant, null);
        File.AppendAllText(distant, late.Replace("\"input_tokens\":100", "\"input_tokens\":777", StringComparison.Ordinal));
        var reconciled = HistoryProjectionReader.Read(distant, beforeDistant.Checkpoint);
        Check(!reconciled.IsDelta && reconciled.Parsed.Entries.Length == 301 && reconciled.Parsed.Entries.Sum(e => e.Input) == 30777,
            "Beyond-window compatibility notice triggers complete reconciliation without duplicate usage");

        var observations = new List<object>();
        string sampleDirectory = Path.Combine(root, "artifacts/independent-review-20261029/accounting");
        if (!Directory.Exists(sampleDirectory)) Console.WriteLine("SKIP: optional local telemetry samples are unavailable; synthetic assertions still run.");
        foreach (string sample in Directory.Exists(sampleDirectory) ? Directory.EnumerateFiles(sampleDirectory, "telemetry-*.jsonl") : [])
        {
            var native = new Dictionary<string, (long Input, long Output)>(); string? owner = null;
            foreach (var line in File.ReadLines(sample))
            {
                using var doc = JsonDocument.Parse(line); var r = doc.RootElement; var p = r.GetProperty("payload");
                if (r.GetProperty("type").GetString() == "session_meta" && owner is null) owner = p.GetProperty("id").GetString();
                if (r.GetProperty("type").GetString() != "token_usage_record" || p.GetProperty("thread_id").GetString() != owner) continue;
                var u = p.GetProperty("usage"); native[p.GetProperty("response_id").GetString()!] = (u.GetProperty("input_tokens").GetInt64(), u.GetProperty("output_tokens").GetInt64());
            }
            var parsed = HistoryLogReader.Read(sample);
            Check(parsed.Entries.Length == native.Count && parsed.Entries.Sum(e => e.Input) == native.Values.Sum(e => e.Input)
                && parsed.Entries.Sum(e => e.Output) == native.Values.Sum(e => e.Output), "Independent native oracle: " + Path.GetFileName(sample));
            observations.Add(new { file = Path.GetFileName(sample), count = native.Count, input = native.Values.Sum(e => e.Input), output = native.Values.Sum(e => e.Output) });
        }
        File.WriteAllText(Path.Combine(area, "results.json"), JsonSerializer.Serialize(new { checks, observations }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS: {checks} core optimization assertions; evidence {area}");
    }
}
