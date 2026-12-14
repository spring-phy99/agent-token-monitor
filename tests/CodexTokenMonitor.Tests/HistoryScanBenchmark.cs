using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CodexTokenMonitor.History;

internal static class HistoryScanBenchmark
{
    public static void VerifyProjection(string home, string output)
    {
        var files = HistoryCollector.Discover(home).Select(p => new FileInfo(p)).Where(f => f.Length > 0).ToArray();
        var sample = files.Where(f => !f.Name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) && f.Length < 100_000_000).OrderByDescending(f => f.Length).Take(2)
            .Concat(files.Where(f => f.Name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) && f.Length < 2_000_000).OrderByDescending(f => f.Length).Take(3))
            .Concat(files.Where(f => f.Length < 500_000).OrderBy(f => f.Name, StringComparer.Ordinal).Take(4)).DistinctBy(f => f.FullName).ToArray();
        var results = new List<object>(); int stable = 0;
        foreach (var info in sample)
        {
            long length = info.Length, write = info.LastWriteTimeUtc.Ticks;
            var expected = HistoryLogReader.Read(info.FullName); var actual = HistoryProjectionReader.Read(info.FullName, null);
            var after = new FileInfo(info.FullName);
            bool changed = after.Length != length || after.LastWriteTimeUtc.Ticks != write;
            if (!changed)
            {
                if (!actual.Parsed.Entries.SequenceEqual(expected.Entries) || actual.Parsed.Diagnostics != expected.Diagnostics)
                    throw new InvalidOperationException("Real accounting projection differs: " + info.Name);
                stable++;
            }
            results.Add(new { file = info.Name, length, requests = actual.Parsed.Entries.Length, changedWhileReading = changed, parity = changed ? "not_compared_live_source_changed" : "passed" });
        }
        if (stable < 5) throw new InvalidOperationException("Too few stable real files for a meaningful parity check.");
        var report = new { status = "passed", originalLogsWritten = false, accountingDatabaseWritten = false, stableFiles = stable, files = results };
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
    public static void Run(string root, string home, string data, string output)
    {
        // Use only a copied statistics database. Source logs are always read-only.
        if (Path.GetFullPath(data).Equals(Path.GetFullPath(Path.Combine(root, "artifacts/preview/data")), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Profile a copy of the ledger, never the canonical database.");
        var total = Stopwatch.StartNew(); var stage = Stopwatch.StartNew();
        var files = HistoryCollector.Discover(home); double discoverMs = stage.Elapsed.TotalMilliseconds;
        using var store = new UsageStore(data); var known = store.Fingerprints();
        var canonical = typeof(HistoryCollector).GetMethod("Canonical", BindingFlags.NonPublic | BindingFlags.Static)!;
        var fingerprint = typeof(HistoryCollector).GetMethod("Fingerprint", BindingFlags.NonPublic | BindingFlags.Static)!;
        double probeMs = 0, parseMs = 0, saveMs = 0; long parseBytes = 0;
        int unchanged = 0; var parsed = new List<object>();
        foreach (string path in files)
        {
            if (new FileInfo(path).Length == 0) continue;
            stage.Restart(); string key = (string)canonical.Invoke(null, [path])!;
            string mark = (string)fingerprint.Invoke(null, [path])!; probeMs += stage.Elapsed.TotalMilliseconds;
            if (known.GetValueOrDefault(key) == mark) { unchanged++; continue; }
            long size = new FileInfo(path).Length; stage.Restart();
            var result = HistoryLogReader.Read(path); double readMs = stage.Elapsed.TotalMilliseconds;
            parseMs += readMs; parseBytes += size; stage.Restart();
            store.ReplaceFile(key, mark, result); double writeMs = stage.Elapsed.TotalMilliseconds; saveMs += writeMs;
            parsed.Add(new { file = Path.GetFileName(path), size, requests = result.Entries.Length, readMs, writeMs });
        }
        stage.Restart(); int records = store.ReadAll().Length; double queryMs = stage.Elapsed.TotalMilliseconds;
        var report = new { files = files.Length, unchanged, updated = parsed.Count, parseBytes,
            discoverMs, probeMs, parseMs, saveMs, queryMs, totalMs = total.Elapsed.TotalMilliseconds, records, parsed };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
