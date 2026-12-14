using System.Text;
using System.Text.Json;
using CodexTokenMonitor.History;
using ZstdSharp;

internal static class HistoryIncrementalTests
{
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool value, string why) { checks++; if (!value) throw new InvalidOperationException("Incremental history: " + why); }
        string area = Path.Combine(root, "artifacts/tests/history-incremental-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), sessions = Path.Combine(home, "sessions");
        Directory.CreateDirectory(sessions); string path = Path.Combine(sessions, "active.jsonl");
        string Meta(string id = "owner", string? parent = null) => JsonSerializer.Serialize(new { timestamp = "2026-10-27T00:00:00Z", type = "session_meta",
            payload = new { id, cwd = @"D:\project", creator_account_id = "ACCOUNT_PRIVATE_MARKER", model_provider = "openai", forked_from_id = parent,
                source = parent is null ? (object)"cli" : new { subagent = new { thread_spawn = new { parent_thread_id = parent } } } } }) + "\n";
        string Context(string turn = "turn") => JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = "gpt-6.1-sol", turn_id = turn, cwd = @"D:\project" } }) + "\n";
        string Native(string id, string turn = "turn", string thread = "owner", int input = 100) => JsonSerializer.Serialize(new { timestamp = "2026-10-27T00:00:05Z", type = "token_usage_record",
            payload = new { response_id = id, turn_id = turn, thread_id = thread, usage = new { input_tokens = input, cached_input_tokens = 50, output_tokens = 10, reasoning_output_tokens = 2 } } }) + "\n";
        string Legacy(string turn = "turn") => Context(turn) + "{\"timestamp\":\"2026-10-27T00:00:05Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"input_tokens\":100,\"cached_input_tokens\":50,\"output_tokens\":10,\"reasoning_output_tokens\":2},\"total_token_usage\":{\"input_tokens\":100,\"output_tokens\":10}}}}\n";
        var canonical = new Dictionary<string, UsageEntry>();
        void Equal(HistoryReadResult result, string message)
        {
            if (!result.IsDelta) canonical.Clear();
            foreach (string id in result.RemovedIds) canonical.Remove(id);
            foreach (var row in result.Parsed.Entries) canonical[row.Id] = row;
            var actual = new ParsedHistory(canonical.Values.ToArray(), result.Parsed.Diagnostics);
            var expected = HistoryLogReader.Read(path);
            Check(actual.Entries.OrderBy(e => e.Id).SequenceEqual(expected.Entries.OrderBy(e => e.Id)), message + " records match full reader");
            Check(actual.Diagnostics == expected.Diagnostics, message + " diagnostics match full reader");
        }
        File.WriteAllText(path, Meta() + Context() + Native("first")
            + "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"content\":\"TRANSCRIPT_PRIVATE_MARKER\"}}\n");
        var first = HistoryProjectionReader.Read(path, null); Equal(first, "initial");
        Check(!first.Incremental && first.BytesRead == new FileInfo(path).Length, "First scan reads the source once");
        string json = JsonSerializer.Serialize(first.Checkpoint);
        Check(!json.Contains("ACCOUNT_PRIVATE_MARKER") && !json.Contains("TRANSCRIPT_PRIVATE_MARKER"), "Cursor persists no account IDs, transcript text or raw anchor bytes");
        var persisted = JsonSerializer.Deserialize<HistoryCheckpoint>(json)!;
        string extra = Native("second"); File.AppendAllText(path, extra);
        var next = HistoryProjectionReader.Read(path, persisted); Equal(next, "append after restart");
        Check(next.Incremental && next.BytesRead == Encoding.UTF8.GetByteCount(extra), "Only appended bytes read after serialized cursor recovery");
        var idle = HistoryProjectionReader.Read(path, next.Checkpoint); Equal(idle, "idle");
        Check(idle.Incremental && idle.BytesRead == 0, "No raw history replay without new bytes");

        File.AppendAllText(path, Native("eof").TrimEnd());
        var eof = HistoryProjectionReader.Read(path, idle.Checkpoint); Equal(eof, "valid EOF");
        File.AppendAllText(path, "\n" + Native("after-eof"));
        var afterEof = HistoryProjectionReader.Read(path, eof.Checkpoint); Equal(afterEof, "append after EOF");
        Check(canonical.Count == 4, "Complete EOF accepted once across next newline");
        byte[] utf8 = Encoding.UTF8.GetBytes("{\"type\":\"response_item\",\"payload\":{\"text\":\"中文\"}}\n" + Native("after-utf8"));
        int split = Array.IndexOf(utf8, (byte)0xE4) + 1;
        using (var file = new FileStream(path, FileMode.Append)) file.Write(utf8.AsSpan(0, split));
        var partial = HistoryProjectionReader.Read(path, afterEof.Checkpoint); Equal(partial, "partial UTF8");
        using (var file = new FileStream(path, FileMode.Append)) file.Write(utf8.AsSpan(split));
        var completed = HistoryProjectionReader.Read(path, partial.Checkpoint); Equal(completed, "completed UTF8");
        Check(canonical.Count == 5 && completed.Parsed.Diagnostics.PendingTail == 0, "Partial UTF8 recovered without lost or duplicated request");

        File.WriteAllText(path, Meta() + Legacy());
        var old = HistoryProjectionReader.Read(path, completed.Checkpoint); Equal(old, "truncation"); Check(!old.Incremental, "Truncation resets cursor");
        File.AppendAllText(path, Native("late-native"));
        var native = HistoryProjectionReader.Read(path, old.Checkpoint); Equal(native, "late native");
        Check(native.Parsed.Entries.Length == 1 && native.Parsed.Entries[0].Evidence == "逐请求记录", "Late native record supersedes a previous scan's legacy record");
        File.AppendAllText(path, Legacy());
        var reverse = HistoryProjectionReader.Read(path, native.Checkpoint); Equal(reverse, "late compatibility notification");
        Check(canonical.Count == 1, "Legacy notification cannot duplicate an existing native response");

        File.WriteAllText(path, Meta("child", "parent") + Context() + Native("parent-copy", thread: "parent") + Native("own-child", thread: "child"));
        var child = HistoryProjectionReader.Read(path, reverse.Checkpoint); Equal(child, "fork ownership");
        Check(child.Parsed.Entries.Length == 1 && child.Parsed.Entries[0].ParentId == "parent", "Only child's own usage retained");
        string replacement = path + ".replacement"; File.WriteAllText(replacement, Meta() + Context() + Native("replaced")); File.Move(replacement, path, true);
        var replaced = HistoryProjectionReader.Read(path, child.Checkpoint); Equal(replaced, "file replacement"); Check(!replaced.Incremental, "Replacement resets cursor");
        File.AppendAllText(path, "{bad}\n[]\n{\"incomplete\":");
        var broken = HistoryProjectionReader.Read(path, replaced.Checkpoint); Equal(broken, "malformed and pending");
        Check(broken.Parsed.Diagnostics.Malformed == 2 && broken.Parsed.Diagnostics.PendingTail == 1, "Separate malformed records from incomplete tail");
        File.AppendAllText(path, "1}\n" + Native("recovered"));
        var recovered = HistoryProjectionReader.Read(path, broken.Checkpoint); Equal(recovered, "pending completion");
        var staleVersion = HistoryProjectionReader.Read(path, recovered.Checkpoint! with { Version = "stale-version" });
        Equal(staleVersion, "cache version fallback"); Check(!staleVersion.Incremental, "Unknown cache version falls back safely");

        string compressed = path + ".zst";
        using (var compressor = new Compressor()) File.WriteAllBytes(compressed, compressor.Wrap(File.ReadAllBytes(path)).ToArray());
        var zstd = HistoryProjectionReader.Read(compressed, recovered.Checkpoint);
        Check(zstd.Checkpoint is null && !zstd.Incremental, "Changed zstd is fully decoded; never seek into compressed bytes");
        Check(zstd.Parsed.Entries.OrderBy(e => e.Id).SequenceEqual(canonical.Values.OrderBy(e => e.Id)) && zstd.Parsed.Diagnostics == recovered.Parsed.Diagnostics, "Compressed source has identical accounting");
        File.Delete(compressed);

        var scanned = HistoryCollector.Collect(home, data);
        Check(scanned.Updated == 1 && scanned.FullFiles == 1, "Collector builds first cursor");
        Check(scanned.NewFiles == 1 && scanned.ChangedFiles == 0, "New-file count is separate from all checked files");
        var skipped = HistoryCollector.Collect(home, data);
        Check(skipped.MetadataSkipped == 1 && skipped.ProbeFiles == 0 && skipped.SourceBytesRead == 0 && skipped.Unchanged == 1, "Unchanged file does not open or parse source contents");
        File.AppendAllText(path, Native("collector-append"));
        var appended = HistoryCollector.Collect(home, data);
        Check(appended.IncrementalFiles == 1 && appended.FullFiles == 0 && appended.SourceBytesRead == Encoding.UTF8.GetByteCount(Native("collector-append")), "Collector persists append cursor transactionally");
        Check(appended.NewFiles == 0 && appended.ChangedFiles == 1, "Append is a changed existing file, not a new history file");
        using (var store = new UsageStore(data)) Check(store.CountAll() == store.ReadAll().Length, "SQL count matches merged source priority");
        var audited = HistoryCollector.Collect(home, data, verifyUnchanged: true);
        Check(audited.MetadataSkipped == 0 && audited.ProbeFiles == 1 && audited.FullFiles == 1, "Explicit source audit validates full source rather than trusting head/tail");
        DateTime write = File.GetLastWriteTimeUtc(path);
        string text = File.ReadAllText(path); File.WriteAllText(path, text.Replace("collector-append", "collector-change", StringComparison.Ordinal)); File.SetLastWriteTimeUtc(path, write);
        var auditChanged = HistoryCollector.Collect(home, data, verifyUnchanged: true);
        Check(auditChanged.Updated == 1 && auditChanged.FullFiles == 1, "Source audit detects timestamp-preserving tail rewrite");
        using (var store = new UsageStore(data)) Check(store.ReadAll().Any(e => e.Id == UsageEntry.Hash("response:owner:collector-append")), "Unexplained source disappearance retains prior observation instead of treating it as retraction");
        File.WriteAllText(path, "");
        var empty = HistoryCollector.Collect(home, data);
        Check(empty.EmptyFiles == 1 && empty.Records == auditChanged.Records, "Temporarily empty source preserves all recorded usage");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        bool cancelled = false; try { HistoryProjectionReader.Read(path, null, cancellation.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "Cancellation prevents checkpoint commit");
        data = Path.Combine(area, "late-native-data");
        File.WriteAllText(path, Meta() + Legacy());
        var legacyScan = HistoryCollector.Collect(home, data);
        File.AppendAllText(path, Native("late-native-stored"));
        var nativeScan = HistoryCollector.Collect(home, data);
        Check(nativeScan.Records == legacyScan.Records && nativeScan.IncrementalFiles == 1, "Persistent late-native import replaces rather than adds to the prior legacy request");
        using (var store = new UsageStore(data))
        {
            var rows = store.ReadAll(); Check(rows.Length == 1 && rows[0].Evidence == "逐请求记录", "Old legacy row and file link removed together");
            store.ReplaceFile("second-source", "fixture", new(rows, new(0, 0, 0, 0, 0, 0, 0)));
            string sourceKey = store.Fingerprints().Keys.Single(k => k.EndsWith("active.jsonl", StringComparison.OrdinalIgnoreCase));
            store.ReplaceFile(sourceKey, "fixture", new([], new(0, 0, 0, 0, 0, 0, 0)), supersededIds: rows.Select(e => e.Id).ToArray());
            Check(store.ReadAll().Length == 1, "Removing one source retains rows linked to another source");
            store.ReplaceFile("second-source", "fixture", new([], new(0, 0, 0, 0, 0, 0, 0)), supersededIds: rows.Select(e => e.Id).ToArray());
            Check(store.ReadAll().Length == 0, "Only explicit supersession removes a confirmed orphan");
        }
        Console.WriteLine($"PASS: {checks} incremental history assertions (restart, privacy, append bytes, rewrite, EOF, UTF8, zstd and cross-batch deduplication).");
    }
}
