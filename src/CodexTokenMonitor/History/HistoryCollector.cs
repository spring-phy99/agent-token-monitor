using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text.Json;

namespace CodexTokenMonitor.History;

public static class HistoryCollector
{
    private const string ParserVersion = "history-11-quotas";
    private const string AntigravityVersion = "history-9-effort";
    private const string WorkBuddyVersion = "wb-2";
    private readonly record struct DiscoveredFile(string Path, string Key, bool Compressed, long Length, long WriteTicks, long CreationTicks, bool IsAntigravity = false, string SummaryTag = "", bool IsWorkBuddy = false);
    private sealed record ProbeOutcome(DiscoveredFile File, string? Previous, string? Fingerprint, bool Unchanged, bool UpgradeFingerprint, ScanFailure? Failure);

    public static ScanReport Collect(string home, string dataDirectory, IProgress<ScanProgress>? progress = null, CancellationToken token = default, bool verifyUnchanged = false, string? antigravityHome = null, string? workbuddyHome = null)
        => Collect(home, dataDirectory, new CodexSpeedSampler(home, dataDirectory), progress, token, verifyUnchanged, antigravityHome, workbuddyHome);

    internal static ScanReport Collect(string home, string dataDirectory, CodexSpeedSampler speedSampler, IProgress<ScanProgress>? progress,
        CancellationToken token, bool verifyUnchanged, string? antigravityHome, string? workbuddyHome = null)
    {
        string identity = UsageEntry.Hash(Path.GetFullPath(dataDirectory).ToUpperInvariant())[..24];
        using var gate = new Mutex(false, "Local\\CodexTokenMonitor.History." + identity);
        bool acquired;
        try { acquired = gate.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("另一个统计进程正在更新，请稍后重试。");
        try
        {
            var watch = Stopwatch.StartNew();
            var settings = HistorySettings.Load(dataDirectory);
            string? resolvedAg = Core.AntigravityPaths.ResolveHome(home, antigravityHome, settings.IncludeAntigravity);
            string? resolvedWb = Core.WorkBuddyPaths.ResolveHome(home, workbuddyHome, settings.IncludeWorkBuddy);
            using var store = new UsageStore(dataDirectory);
            if (settings.IncludeCodex) speedSampler.Poll(token, store);
            var known = store.Fingerprints();
            string auditDay = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd");
            bool audit = verifyUnchanged || store.Metadata("last_source_audit") != auditDay;
            var codexFiles = settings.IncludeCodex
                ? DiscoverWithMetadata(home, allowMissing: resolvedAg is not null || resolvedWb is not null)
                : [];
            var agSummaryResult = resolvedAg is not null
                ? Core.AntigravityDbReader.ReadSummariesDetailed(resolvedAg, token)
                : null;
            bool agSummaryMissingWithExistingAttribution = agSummaryResult is { Status: Core.AntigravitySummariesStatus.FileMissing }
                && known.Values.Any(HasAntigravitySummaryTag);
            bool agSummaryFailed = agSummaryResult is { Status: Core.AntigravitySummariesStatus.Failed }
                || agSummaryMissingWithExistingAttribution;
            Dictionary<string, Core.AntigravitySummary> agSummaries = agSummaryResult?.Summaries
                ?? new(StringComparer.OrdinalIgnoreCase);
            var agFiles = resolvedAg is not null && !agSummaryFailed
                ? DiscoverAntigravityWithMetadata(resolvedAg, agSummaries)
                : [];
            var wbFiles = resolvedWb is not null
                ? DiscoverWorkBuddyWithMetadata(resolvedWb)
                : [];
            var files = agFiles.Length == 0 && wbFiles.Length == 0 ? codexFiles : [.. codexFiles, .. agFiles, .. wbFiles];
            int totalFiles = files.Length + (agSummaryFailed ? 1 : 0);
            double discoverySeconds = watch.Elapsed.TotalSeconds, probeSeconds = 0, readSeconds = 0, writeSeconds = 0;
            int updated = 0, unchanged = 0, failed = 0, importedNew = 0;
            int metadataSkipped = 0, incremental = 0, full = 0, probes = 0; long bytesRead = 0;
            var upgraded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var emptyPaths = new List<string>();
            var failures = new List<ScanFailure>();
            if (agSummaryFailed)
            {
                failed++;
                string summaryPath = agSummaryResult!.SourcePath ?? Path.Combine(resolvedAg!, "conversation_summaries.db");
                string failureKind = agSummaryMissingWithExistingAttribution
                    ? nameof(FileNotFoundException)
                    : agSummaryResult.FailureKind ?? "SqliteException";
                string failureReason = agSummaryMissingWithExistingAttribution
                    ? "Antigravity 摘要数据库暂不可用（文件缺失），已保留既有会话归属与指纹。"
                    : agSummaryResult.FailureMessage ?? "Failed to read Antigravity conversation summaries.";
                failures.Add(new(summaryPath, failureKind, failureReason));
            }
            var needProbe = new List<(DiscoveredFile File, string? Previous)>();

            // Phase 1: Classify empty files & metadata-skipped files in O(N) using WIN32_FIND_DATA (zero extra FileInfo syscalls).
            long phaseAt = Stopwatch.GetTimestamp();
            for (int i = 0; i < files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var f = files[i];
                // Keep empty placeholders on disk and check them on every run.
                // Do not replace previously indexed records if a source is temporarily empty.
                if (f.Length == 0) { emptyPaths.Add(f.Path); continue; }
                string? previous = known.GetValueOrDefault(f.Key);
                if (!audit && MetadataMatches(f, previous))
                {
                    metadataSkipped++; unchanged++; continue;
                }
                needProbe.Add((f, previous));
            }
            probeSeconds += Stopwatch.GetElapsedTime(phaseAt).TotalSeconds;

            // Phase 2: Head/tail fingerprint probing (parallel when many files need probing, e.g. daily audit).
            var toProcess = new List<(DiscoveredFile File, string? Previous, string Fingerprint)>();
            if (needProbe.Count > 0)
            {
                phaseAt = Stopwatch.GetTimestamp();
                var outcomes = new ProbeOutcome[needProbe.Count];
                int maxDop = Math.Clamp(Environment.ProcessorCount, 2, 8);
                if (needProbe.Count >= 8)
                {
                    Parallel.For(0, needProbe.Count, new ParallelOptions { MaxDegreeOfParallelism = maxDop, CancellationToken = token }, i =>
                    {
                        var (f, previous) = needProbe[i];
                        outcomes[i] = ProbeOne(f, previous, verifyUnchanged);
                    });
                }
                else
                {
                    for (int i = 0; i < needProbe.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var (f, previous) = needProbe[i];
                        outcomes[i] = ProbeOne(f, previous, verifyUnchanged);
                    }
                }
                probeSeconds += Stopwatch.GetElapsedTime(phaseAt).TotalSeconds;

                for (int i = 0; i < outcomes.Length; i++)
                {
                    var o = outcomes[i];
                    if (o.Failure is not null) { failed++; failures.Add(o.Failure); continue; }
                    probes++;
                    if (o.Unchanged)
                    {
                        unchanged++;
                        if (o.UpgradeFingerprint && o.Fingerprint is not null) upgraded[o.File.Key] = o.Fingerprint;
                    }
                    else
                    {
                        toProcess.Add((o.File, o.Previous, o.Fingerprint!));
                    }
                }
            }

            // Phase 3: Read/decompress/parse changed & new files (parallel for multi-file batches) and commit in SQLite batches.
            if (toProcess.Count > 0)
            {
                long lastProgress = 0;
                int maxDop = Math.Clamp(Environment.ProcessorCount, 2, 6);
                const int BatchChunk = 64;

                for (int chunkStart = 0; chunkStart < toProcess.Count; chunkStart += BatchChunk)
                {
                    token.ThrowIfCancellationRequested();
                    int chunkCount = Math.Min(BatchChunk, toProcess.Count - chunkStart);
                    var checkpoints = new HistoryCheckpoint?[chunkCount];
                    for (int j = 0; j < chunkCount; j++)
                    {
                        var item = toProcess[chunkStart + j];
                        checkpoints[j] = verifyUnchanged || item.File.Compressed || item.File.IsAntigravity || item.File.IsWorkBuddy ? null : store.Checkpoint(item.File.Key);
                    }

                    var readResults = new (HistoryReadResult? Result, ScanFailure? Failure)[chunkCount];
                    long readAt = Stopwatch.GetTimestamp();
                    (HistoryReadResult? Result, ScanFailure? Failure) ReadOne(DiscoveredFile f, HistoryCheckpoint? checkpoint)
                    {
                        try
                        {
                            if (f.IsAntigravity)
                            {
                                string cid = Path.GetFileNameWithoutExtension(f.Path);
                                agSummaries.TryGetValue(cid, out var summary);
                                var parsedAg = Core.AntigravityDbReader.ReadConversation(f.Path, summary, token);
                                var history = new ParsedHistory(parsedAg.Entries, new ParseDiagnostics());
                                return (new HistoryReadResult(history, null, f.Length, false), null);
                            }
                            if (f.IsWorkBuddy)
                            {
                                var parsedWb = Core.WorkBuddyLogReader.ReadFile(f.Path, token);
                                var history = new ParsedHistory(parsedWb.Entries, parsedWb.Diagnostics)
                                {
                                    QuotaObservations = parsedWb.QuotaObservations,
                                    WorkBuddyCredits = parsedWb.CreditCharges
                                };
                                return (new HistoryReadResult(history, null, parsedWb.BytesRead, false), null);
                            }
                            return (HistoryProjectionReader.Read(f.Path, checkpoint, token), null);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ZstdSharp.ZstdException or Microsoft.Data.Sqlite.SqliteException)
                        {
                            return (null, new(f.Path, ex.GetType().Name, ex.Message));
                        }
                    }
                    if (chunkCount >= 4)
                    {
                        Parallel.For(0, chunkCount, new ParallelOptions { MaxDegreeOfParallelism = maxDop, CancellationToken = token }, j =>
                        {
                            var item = toProcess[chunkStart + j];
                            readResults[j] = ReadOne(item.File, checkpoints[j]);
                        });
                    }
                    else
                    {
                        for (int j = 0; j < chunkCount; j++)
                        {
                            token.ThrowIfCancellationRequested();
                            var item = toProcess[chunkStart + j];
                            readResults[j] = ReadOne(item.File, checkpoints[j]);
                        }
                    }
                    readSeconds += Stopwatch.GetElapsedTime(readAt).TotalSeconds;

                    long writeAt = Stopwatch.GetTimestamp();
                    store.BeginBatch();
                    try
                    {
                        for (int j = 0; j < chunkCount; j++)
                        {
                            token.ThrowIfCancellationRequested();
                            int globalIdx = chunkStart + j;
                            var item = toProcess[globalIdx];
                            if (globalIdx == 0 || watch.ElapsedMilliseconds - lastProgress >= 100)
                            {
                                progress?.Report(new(unchanged + updated + failed, totalFiles,
                                    $"处理{(item.Previous is null ? "新增" : "变化")}日志 · 已跳过 {unchanged:N0} 个缓存文件"));
                                lastProgress = watch.ElapsedMilliseconds;
                            }
                            var (result, failure) = readResults[j];
                            if (failure is not null || result is null)
                            {
                                failed++;
                                if (failure is not null) failures.Add(failure);
                                continue;
                            }
                            bytesRead += result.BytesRead;
                            if (result.IsDelta && checkpoints[j]?.State is { HasOlderSamples: true } state)
                            {
                                var recentIds = state.Recent.Select(s => s.ResponseId).ToHashSet(StringComparer.Ordinal);
                                if (result.Parsed.Entries.Any(e => e.ResponseId is not null && !recentIds.Contains(e.ResponseId)
                                    && store.HasIndexedResponse(item.File.Key, e.Id)))
                                {
                                    long replayAt = Stopwatch.GetTimestamp();
                                    try
                                    {
                                        result = HistoryProjectionReader.Read(item.File.Path, null, token);
                                        bytesRead += result.BytesRead;
                                    }
                                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ZstdSharp.ZstdException)
                                    {
                                        failed++; failures.Add(new(item.File.Path, ex.GetType().Name, ex.Message));
                                        continue;
                                    }
                                    readSeconds += Stopwatch.GetElapsedTime(replayAt).TotalSeconds;
                                }
                            }
                            if (result.Incremental) incremental++; else full++;
                            store.ReplaceFile(item.File.Key, item.Fingerprint, result.Parsed, result.Checkpoint,
                                incremental: result.IsDelta, supersededIds: result.RemovedIds);
                            updated++;
                            if (item.Previous is null) importedNew++;
                        }
                        store.CommitBatch();
                    }
                    catch
                    {
                        store.RollbackBatch();
                        throw;
                    }
                    writeSeconds += Stopwatch.GetElapsedTime(writeAt).TotalSeconds;
                }
            }

            store.UpdateFingerprints(upgraded);
            if (failed == 0) store.SetMetadata("last_source_audit", auditDay);
            var diagnostics = store.Diagnostics();
            var present = files.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (agSummaryFailed && resolvedAg is not null)
                AddPresentAntigravityKeys(resolvedAg, present);
            int missing = known.Keys.Count(k => !present.Contains(k));
            var reconciliation = store.Reconciliation();
            var report = new ScanReport(totalFiles, updated, unchanged, failed, missing,
                files.Count(f => f.Compressed),
                diagnostics.Sum(d => d.Malformed), diagnostics.Sum(d => d.Oversized), diagnostics.Sum(d => d.Inherited),
                diagnostics.Sum(d => d.InvalidUsage), diagnostics.Sum(d => d.MissingTimestamp), diagnostics.Sum(d => d.PendingTail),
                diagnostics.Sum(d => d.Legacy), store.CountAll(), watch.Elapsed.TotalSeconds, DateTimeOffset.Now)
                { EmptyFiles = emptyPaths.Count, EmptyPaths = emptyPaths.ToArray(), Failures = failures.ToArray(),
                  MetadataSkipped = metadataSkipped, ProbeFiles = probes, IncrementalFiles = incremental, FullFiles = full, SourceBytesRead = bytesRead,
                  NewFiles = importedNew, PendingRealtime = reconciliation.Pending, MatchedRealtime = reconciliation.Matched,
                  RetainedSourceRecords = store.RetainedSourceRecords, ContextConflicts = store.ContextConflicts, UsageConflicts = store.UsageConflicts,
                  RevisedResponses = diagnostics.Sum(d => d.RevisedResponses), UnallocatedBaselines = diagnostics.Sum(d => d.UnallocatedBaselines),
                  UnallocatedInput = diagnostics.Sum(d => d.UnallocatedInput), UnallocatedOutput = diagnostics.Sum(d => d.UnallocatedOutput),
                  DiscoverySeconds = discoverySeconds, ProbeSeconds = probeSeconds, ReadSeconds = readSeconds, WriteSeconds = writeSeconds };
            store.SaveReport(report);
            progress?.Report(new(totalFiles, totalFiles, $"更新完成 · {report.Records:N0} 条请求"));
            return report;
        }
        finally { gate.ReleaseMutex(); }
    }

    private static ProbeOutcome ProbeOne(DiscoveredFile f, string? previous, bool verifyUnchanged)
    {
        try
        {
            string fingerprint = f.IsAntigravity
                ? AntigravityFingerprint(f)
                : f.IsWorkBuddy
                    ? WorkBuddyFingerprint(f)
                    : Fingerprint(f.Path, f.Compressed, f.Length, f.WriteTicks, f.CreationTicks);
            // Explicit verification always reparses without checkpoints. Head/tail fingerprints are only a daily fast check.
            if (!verifyUnchanged && (previous == fingerprint || !f.IsAntigravity && !f.IsWorkBuddy && previous is not null && CountColons(previous) == 4 && fingerprint.StartsWith(previous + ":", StringComparison.Ordinal)))
                return new(f, previous, fingerprint, Unchanged: true, UpgradeFingerprint: previous != fingerprint, Failure: null);
            return new(f, previous, fingerprint, Unchanged: false, UpgradeFingerprint: false, Failure: null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ZstdSharp.ZstdException)
        {
            return new(f, previous, null, Unchanged: false, UpgradeFingerprint: false, Failure: new(f.Path, ex.GetType().Name, ex.Message));
        }
    }

    private static string AntigravityFingerprint(DiscoveredFile f)
    {
        var (len, ticks) = Core.AntigravityDbReader.WalAwareStamp(f.Path);
        return $"ag:{AntigravityVersion}:{len}:{ticks}:{f.SummaryTag}:{f.CreationTicks}";
    }

    private static string WorkBuddyFingerprint(DiscoveredFile f)
    {
        using var handle = File.OpenHandle(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.None);
        long actualLength = RandomAccess.GetLength(handle);
        int length = (int)Math.Min(512, actualLength);
        Span<byte> ends = stackalloc byte[length * 2];
        if (length > 0)
        {
            ReadExact(handle, ends[..length], 0);
            ReadExact(handle, ends[length..], Math.Max(0, actualLength - length));
        }
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(ends, digest);
        return $"wb:{WorkBuddyVersion}:{actualLength}:{f.WriteTicks}:{Convert.ToHexString(digest)}:{f.CreationTicks}";
    }

    private static DiscoveredFile[] DiscoverWorkBuddyWithMetadata(string workbuddyHome)
    {
        string projectsRoot = Path.Combine(workbuddyHome, "projects");
        if (!Directory.Exists(projectsRoot)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var list = new List<DiscoveredFile>();
        var enumerable = new FileSystemEnumerable<DiscoveredFile>(projectsRoot,
            (ref FileSystemEntry entry) =>
            {
                string fullPath = entry.ToFullPath();
                return new DiscoveredFile(fullPath, Canonical(fullPath), false, entry.Length, entry.LastWriteTimeUtc.Ticks, entry.CreationTimeUtc.Ticks, IsWorkBuddy: true);
            }, options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory &&
                entry.FileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
        };
        foreach (var item in enumerable) list.Add(item);
        list.Sort(static (a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        return list.ToArray();
    }

    private static DiscoveredFile[] DiscoverAntigravityWithMetadata(string antigravityHome, Dictionary<string, Core.AntigravitySummary> summaries)
    {
        string convRoot = Path.Combine(antigravityHome, "conversations");
        if (!Directory.Exists(convRoot)) return [];
        var list = new List<DiscoveredFile>();
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string path in Directory.EnumerateFiles(convRoot, "*.db", options))
        {
            var info = new FileInfo(path);
            var (len, ticks) = Core.AntigravityDbReader.WalAwareStamp(path);
            string cid = Path.GetFileNameWithoutExtension(path);
            string tag = summaries.TryGetValue(cid, out var s)
                ? UsageEntry.Hash($"{s.ProjectPath}|{s.ParentId}|{s.AgentName}")[..12]
                : "none";
            list.Add(new DiscoveredFile(path, Canonical(path), false, len, ticks, info.CreationTimeUtc.Ticks, IsAntigravity: true, SummaryTag: tag));
        }
        list.Sort(static (a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        return list.ToArray();
    }

    private static bool HasAntigravitySummaryTag(string fingerprint)
    {
        if (!fingerprint.StartsWith("ag:", StringComparison.Ordinal)) return false;
        // Format: ag:{ParserVersion}:{len}:{ticks}:{SummaryTag}:{CreationTicks}
        string[] parts = fingerprint.Split(':');
        return parts.Length >= 5 && parts[4].Length > 0 && !string.Equals(parts[4], "none", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddPresentAntigravityKeys(string antigravityHome, HashSet<string> present)
    {
        string convRoot = Path.Combine(antigravityHome, "conversations");
        if (!Directory.Exists(convRoot)) return;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string path in Directory.EnumerateFiles(convRoot, "*.db", options))
                present.Add(Canonical(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static int CountColons(string s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++) if (s[i] == ':') n++;
        return n;
    }

    public static string[] Discover(string home) => DiscoverWithMetadata(home, allowMissing: false).Select(f => f.Path).ToArray();

    private static DiscoveredFile[] DiscoverWithMetadata(string home, bool allowMissing = false)
    {
        if (!Directory.Exists(home))
        {
            if (allowMissing) return [];
            throw new DirectoryNotFoundException("日志目录不存在：" + home);
        }
        var byKey = new Dictionary<string, DiscoveredFile>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string folder in new[] { "sessions", "archived_sessions" })
        {
            string root = Path.Combine(home, folder);
            if (!Directory.Exists(root)) continue;
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string rawRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            bool preserveRawPrefix = !string.Equals(fullRoot, rawRoot, StringComparison.Ordinal);
            var enumerable = new FileSystemEnumerable<DiscoveredFile>(root,
                (ref FileSystemEntry entry) =>
                {
                    string fullPath = entry.ToFullPath();
                    string path = preserveRawPrefix && fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
                        ? rawRoot + fullPath[fullRoot.Length..]
                        : fullPath;
                    bool zst = entry.FileName.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase);
                    return new DiscoveredFile(path, Canonical(fullPath), zst, entry.Length, entry.LastWriteTimeUtc.Ticks, entry.CreationTimeUtc.Ticks);
                }, options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory &&
                    (entry.FileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || entry.FileName.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase))
            };
            foreach (var item in enumerable)
            {
                // Prefer uncompressed .jsonl over .jsonl.zst when both exist for the same canonical key.
                if (!byKey.TryGetValue(item.Key, out var existing) || existing.Compressed && !item.Compressed)
                    byKey[item.Key] = item;
            }
        }
        var result = byKey.Values.ToArray();
        Array.Sort(result, static (a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static string Canonical(string path)
    {
        string value = Path.GetFullPath(path);
        if (value.StartsWith("\\\\?\\", StringComparison.Ordinal)) value = value[4..];
        return value.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;
    }

    // Preserved for reflection callers in audit/benchmark tools.
    private static string Fingerprint(string path)
    {
        var info = new FileInfo(path);
        return Fingerprint(path, path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase), info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
    }

    private static string Fingerprint(string path, bool compressed, long fileLength, long writeTicks, long creationTicks)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.None);
        long actualLength = RandomAccess.GetLength(handle);
        int length = (int)Math.Min(512, actualLength);
        Span<byte> ends = stackalloc byte[length * 2];
        if (length > 0)
        {
            ReadExact(handle, ends[..length], 0);
            ReadExact(handle, ends[length..], Math.Max(0, actualLength - length));
        }
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(ends, digest);
        return $"{ParserVersion}:{compressed}:{actualLength}:{writeTicks}:{Convert.ToHexString(digest)}:{creationTicks}";
    }

    private static void ReadExact(Microsoft.Win32.SafeHandles.SafeFileHandle handle, Span<byte> destination, long offset)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int read = RandomAccess.Read(handle, destination[total..], offset + total);
            if (read == 0) throw new EndOfStreamException("Unexpected end of file while reading fingerprint.");
            total += read;
        }
    }

    private static bool MetadataMatches(DiscoveredFile f, string? previous)
    {
        if (previous is null) return false;
        if (f.IsAntigravity) return previous == $"ag:{AntigravityVersion}:{f.Length}:{f.WriteTicks}:{f.SummaryTag}:{f.CreationTicks}";
        if (f.IsWorkBuddy)
        {
            // Format: wb:WorkBuddyVersion:Length:WriteTicks:Hash:CreationTicks
            ReadOnlySpan<char> wbSpan = previous.AsSpan();
            int w0 = wbSpan.IndexOf(':'); if (w0 < 0 || !wbSpan[..w0].SequenceEqual("wb")) return false;
            wbSpan = wbSpan[(w0 + 1)..];
            int w1 = wbSpan.IndexOf(':'); if (w1 < 0 || !wbSpan[..w1].SequenceEqual(WorkBuddyVersion)) return false;
            wbSpan = wbSpan[(w1 + 1)..];
            int w2 = wbSpan.IndexOf(':'); if (w2 < 0 || !long.TryParse(wbSpan[..w2], out long wbLen) || wbLen != f.Length) return false;
            wbSpan = wbSpan[(w2 + 1)..];
            int w3 = wbSpan.IndexOf(':'); if (w3 < 0 || !long.TryParse(wbSpan[..w3], out long wbWrite) || wbWrite != f.WriteTicks) return false;
            wbSpan = wbSpan[(w3 + 1)..];
            int w4 = wbSpan.IndexOf(':'); if (w4 < 0) return false;
            ReadOnlySpan<char> wbCreatedSpan = wbSpan[(w4 + 1)..];
            return wbCreatedSpan.IndexOf(':') < 0 && long.TryParse(wbCreatedSpan, out long wbCreated) && wbCreated == f.CreationTicks;
        }
        ReadOnlySpan<char> span = previous.AsSpan();
        // Format: ParserVersion:Compressed:Length:WriteTicks:Hash:CreationTicks
        int c0 = span.IndexOf(':'); if (c0 < 0 || !span[..c0].SequenceEqual(ParserVersion)) return false;
        span = span[(c0 + 1)..];
        int c1 = span.IndexOf(':'); if (c1 < 0 || !span[..c1].SequenceEqual(f.Compressed ? "True" : "False")) return false;
        span = span[(c1 + 1)..];
        int c2 = span.IndexOf(':'); if (c2 < 0 || !long.TryParse(span[..c2], out long length) || length != f.Length) return false;
        span = span[(c2 + 1)..];
        int c3 = span.IndexOf(':'); if (c3 < 0 || !long.TryParse(span[..c3], out long write) || write != f.WriteTicks) return false;
        span = span[(c3 + 1)..];
        int c4 = span.IndexOf(':'); if (c4 < 0) return false;
        ReadOnlySpan<char> createdSpan = span[(c4 + 1)..];
        if (createdSpan.IndexOf(':') >= 0) return false;
        return long.TryParse(createdSpan, out long created) && created == f.CreationTicks;
    }

    public static Dictionary<string, string> Titles(string home, string? antigravityHome = null, string? workbuddyHome = null)
    {
        var result = new Dictionary<string, string>(); string path = Path.Combine(home, "session_index.jsonl");
        if (File.Exists(path))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file);
                while (reader.ReadLine() is string line)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        if (Core.LogEvent.Text(doc.RootElement, "id") is string id && Core.LogEvent.Text(doc.RootElement, "thread_name") is string title)
                            result[id] = title[..Math.Min(title.Length, 120)];
                    }
                    catch (JsonException) { }
                }
            }
            catch (IOException) { }
        }
        string? resolvedAg = Core.AntigravityPaths.ResolveHome(home, antigravityHome);
        if (resolvedAg is not null)
        {
            foreach (var (id, summary) in Core.AntigravityDbReader.ReadSummaries(resolvedAg))
            {
                if (summary.Title.Length > 0 && !result.ContainsKey(id))
                    result[id] = summary.Title[..Math.Min(summary.Title.Length, 120)];
            }
        }
        string? resolvedWb = Core.WorkBuddyPaths.ResolveHome(home, workbuddyHome);
        if (resolvedWb is not null)
        {
            foreach (var (id, title) in Core.WorkBuddyLogReader.ReadTitles(resolvedWb))
            {
                if (title.Length > 0 && !result.ContainsKey(id))
                    result[id] = title;
            }
        }
        return result;
    }
}
