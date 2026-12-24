using System.Text.Json;

namespace CodexTokenMonitor.Core;

public sealed record SessionInfo(string Id, string Title, string Source, DateTime Updated, string[] Paths)
{
    public string Tool { get; init; } = "Codex";
    public override string ToString()
    {
        string prefix = Tool == "Antigravity" ? "[AG] " : Tool == "WorkBuddy" ? "[WB] " : "";
        return $"{Updated.ToLocalTime():MM-dd HH:mm}  {prefix}{Title}  [{Id}]  {Source} ({Paths.Length} 段)";
    }
}

public sealed class SessionCatalog(string home, string[]? explicitLogs = null, string? antigravityHome = null, string? workbuddyHome = null)
{
    private readonly Dictionary<string, (long Size, DateTime Write, string Id, string Source)> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Size, DateTime Write, string Title)> wbTitleCache = new(StringComparer.OrdinalIgnoreCase);
    private (long Length, long WriteTicks) agSummaryStamp;
    private Dictionary<string, AntigravitySummary> agSummaries = new(StringComparer.OrdinalIgnoreCase);
    public string Home { get; } = System.IO.Path.GetFullPath(home);
    public string? AntigravityHome { get; } = AntigravityPaths.ResolveHome(home, antigravityHome);
    public string? WorkBuddyHome { get; } = WorkBuddyPaths.ResolveHome(home, workbuddyHome);
    public int Unreadable { get; private set; }
    public static string DefaultHome => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } custom
        ? custom : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    public SessionInfo[] Refresh(CancellationToken token = default)
    {
        Unreadable = 0;
        List<string> paths = [];
        if (explicitLogs is { Length: > 0 }) paths.AddRange(explicitLogs);
        else
        {
            foreach (string directory in new[] { "sessions", "archived_sessions" })
            {
                string root = System.IO.Path.Combine(Home, directory);
                if (!Directory.Exists(root)) continue;
                try
                {
                    paths.AddRange(Directory.EnumerateFiles(root, "*.jsonl", new EnumerationOptions
                    { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }));
                }
                catch (IOException) { Unreadable++; }
                catch (UnauthorizedAccessException) { Unreadable++; }
            }
        }
        Dictionary<string, string> titles = [];
        // Only the documented title index is read; no database, config or authentication probing.
        string indexPath = System.IO.Path.Combine(Home, "session_index.jsonl");
        if (explicitLogs is not { Length: > 0 } && File.Exists(indexPath))
        {
            try
            {
                using var index = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // Bound discovery memory even for an unexpectedly damaged index.
                if (index.Length <= 16 * 1024 * 1024)
                {
                    using var text = new StreamReader(index);
                    while (text.ReadLine() is string line)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            if (LogEvent.Text(doc.RootElement, "id") is string id && LogEvent.Text(doc.RootElement, "thread_name") is string title)
                                titles[id] = title[..Math.Min(title.Length, 160)];
                        }
                        catch (JsonException) { }
                    }
                }
            }
            catch (IOException) { Unreadable++; }
            catch (UnauthorizedAccessException) { Unreadable++; }
        }
        var found = new Dictionary<string, (long Size, DateTime Write, string Id, string Source)>(StringComparer.OrdinalIgnoreCase);
        foreach (string candidate in paths.Where(p => !p.EndsWith(".db", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string path = JsonlTail.SafePath(candidate);
                var info = new FileInfo(path);
                if (cache.TryGetValue(path, out var old) && old.Size == info.Length && old.Write == info.LastWriteTimeUtc)
                { found[path] = old; continue; }
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var meta = ReadHeader(stream, token);
                string? id = meta?.Kind == "session_meta" ? meta.Id : null;
                if (id is null && explicitLogs is not { Length: > 0 }) continue;
                found[path] = (info.Length, info.LastWriteTimeUtc, id ?? "file:" + path, meta?.Origin ?? "未知客户端");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Unreadable++; }
        }
        cache.Clear();
        foreach (var pair in found) cache[pair.Key] = pair.Value;
        var codexSessions = found.GroupBy(p => p.Value.Id).Select(group => new SessionInfo(group.Key,
            titles.GetValueOrDefault(group.Key) ?? group.Key,
            string.Join(" / ", group.Select(p => p.Value.Source).Distinct()), group.Max(p => p.Value.Write),
            group.Select(p => p.Key).Order(StringComparer.OrdinalIgnoreCase).ToArray())).ToList();

        if (explicitLogs is { Length: > 0 })
        {
            foreach (string candidate in explicitLogs.Where(p => p.EndsWith(".db", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    string safe = JsonlTail.SafeSourcePath(candidate);
                    var (_, ticks) = AntigravityDbReader.WalAwareStamp(safe);
                    string id = System.IO.Path.GetFileNameWithoutExtension(safe);
                    codexSessions.Add(new SessionInfo(id, id, "Antigravity", new DateTime(ticks, DateTimeKind.Utc), [safe]) { Tool = "Antigravity" });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Unreadable++; }
            }
        }
        else if (AntigravityHome is string agRoot && Directory.Exists(System.IO.Path.Combine(agRoot, "conversations")))
        {
            string summaryPath = System.IO.Path.Combine(agRoot, "conversation_summaries.db");
            try
            {
                var stamp = AntigravityDbReader.WalAwareStamp(summaryPath);
                if (stamp != agSummaryStamp && AntigravityDbReader.TryReadSummaries(agRoot, token) is { } summaries)
                {
                    agSummaries = summaries;
                    agSummaryStamp = stamp;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unreadable++; }
            try
            {
                foreach (string dbPath in Directory.EnumerateFiles(System.IO.Path.Combine(agRoot, "conversations"), "*.db",
                    new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var (len, ticks) = AntigravityDbReader.WalAwareStamp(dbPath);
                        if (len == 0) continue;
                        string id = System.IO.Path.GetFileNameWithoutExtension(dbPath);
                        string title = agSummaries.TryGetValue(id, out var summary) && summary.Title.Length > 0 ? summary.Title : id;
                        codexSessions.Add(new SessionInfo(id, title, "Antigravity", new DateTime(ticks, DateTimeKind.Utc), [dbPath]) { Tool = "Antigravity" });
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unreadable++; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unreadable++; }
        }

        if (explicitLogs is null or { Length: 0 } && WorkBuddyHome is string wbRoot && Directory.Exists(System.IO.Path.Combine(wbRoot, "projects")))
        {
            string projRoot = System.IO.Path.Combine(wbRoot, "projects");
            var dirOpts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var liveWbKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string projDir in Directory.EnumerateDirectories(projRoot, "*", dirOpts))
                {
                    token.ThrowIfCancellationRequested();
                    foreach (string jsonlPath in Directory.EnumerateFiles(projDir, "*.jsonl", dirOpts))
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var info = new FileInfo(jsonlPath);
                            if (info.Length == 0) continue;
                            liveWbKeys.Add(jsonlPath);
                            string id = System.IO.Path.GetFileNameWithoutExtension(jsonlPath);
                            string title;
                            if (wbTitleCache.TryGetValue(jsonlPath, out var cached) && cached.Size == info.Length && cached.Write == info.LastWriteTimeUtc)
                                title = cached.Title;
                            else
                            {
                                title = WorkBuddyLogReader.ReadTitleFromFile(jsonlPath, token) ?? id;
                                wbTitleCache[jsonlPath] = (info.Length, info.LastWriteTimeUtc, title);
                            }
                            codexSessions.Add(new SessionInfo(id, title, "WorkBuddy", info.LastWriteTimeUtc, [jsonlPath]) { Tool = "WorkBuddy" });
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unreadable++; }
                    }
                }
                foreach (string stale in wbTitleCache.Keys.Where(k => !liveWbKeys.Contains(k)).ToArray())
                    wbTitleCache.Remove(stale);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unreadable++; }
        }

        return codexSessions.OrderByDescending(s => s.Updated).ToArray();
    }

    private static LogEvent? ReadHeader(FileStream stream, CancellationToken token)
    {
        // A session header can include the full instruction text. Bound discovery by the
        // supported JSONL line size, using one extra byte to recognize its delimiter.
        int limit = (int)Math.Min(stream.Length, JsonlTail.MaximumLineBytes + 1L);
        byte[] buffer = new byte[Math.Min(8192, limit)];
        int used = 0;
        while (used < limit)
        {
            token.ThrowIfCancellationRequested();
            if (used == buffer.Length) Array.Resize(ref buffer, Math.Min(used * 2, limit));
            int read = stream.Read(buffer.AsSpan(used));
            if (read == 0) break;
            int newline = Array.IndexOf(buffer, (byte)'\n', used, read);
            if (newline >= 0) { used = newline; break; }
            used += read;
        }
        if (used == 0 || used > JsonlTail.MaximumLineBytes) return null;
        var data = buffer.AsMemory(0, used);
        if (data.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) data = data[3..];
        try { return LogEvent.Parse(data); }
        catch (JsonException) { return null; }
    }
}
