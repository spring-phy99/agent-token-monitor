namespace CodexTokenMonitor.Core;

// One selected conversation in memory. Full history streams on first selection;
// subsequent polling parses appended bytes only. Late/rewritten segments trigger a replay.
public sealed class SessionReader : IDisposable
{
    private readonly Dictionary<string, JsonlTail> tails = new(StringComparer.OrdinalIgnoreCase);
    private double? lastAt;
    private bool needsReload;
    private string? antigravityDbPath;
    private (long Length, long WriteTicks) antigravityStamp;
    private string? workbuddyLogPath;
    private (long Length, long WriteTicks) workbuddyStamp;
    public Measurements Measurements { get; private set; } = new();
    public long BytesRead { get; private set; }
    public int Reloads { get; private set; }
    public int Unreadable { get; private set; }
    public int MalformedLines => tails.Values.Sum(t => t.MalformedLines);
    public int OversizedLines => tails.Values.Sum(t => t.OversizedLines);
    public bool Changed { get; private set; }

    public void Update(IEnumerable<string> paths, CancellationToken token = default)
    {
        string[] requested = paths.Select(JsonlTail.SafeSourcePath).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (requested.Length == 1 && requested[0].EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            UpdateAntigravity(requested[0], token);
            return;
        }
        if (requested.Length == 1 && WorkBuddyPaths.IsWorkBuddyLogPath(requested[0]))
        {
            UpdateWorkBuddy(requested[0], token);
            return;
        }
        if (antigravityDbPath is not null) { antigravityDbPath = null; antigravityStamp = default; needsReload = true; }
        if (workbuddyLogPath is not null) { workbuddyLogPath = null; workbuddyStamp = default; needsReload = true; }
        bool reload = needsReload || !requested.SequenceEqual(tails.Keys.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        if (ReadCodex(requested, reload, token))
        {
            Reloads++;
            ReadCodex(requested, reload: true, token);
        }
    }

    private bool ReadCodex(string[] requested, bool reload, CancellationToken token)
    {
        if (reload) Reset(requested);
        Unreadable = 0;
        Changed = reload;
        bool invalidated = false;
        long bytesBefore = tails.Values.Sum(t => t.BytesRead);
        var enumerators = new List<IEnumerator<LogEvent>>();
        var queue = new PriorityQueue<(LogEvent Event, IEnumerator<LogEvent> Reader, int Index), (double At, int Index, long Seq)>();
        long seq = 0;
        try
        {
            int i = 0;
            foreach (var tail in tails.Values)
            {
                var reader = tail.Read(token).GetEnumerator();
                enumerators.Add(reader);
                if (MoveNext(reader)) queue.Enqueue((reader.Current, reader, i), (reader.Current.At ?? 0, i, seq++));
                i++;
            }
            while (queue.TryDequeue(out var next, out _))
            {
                token.ThrowIfCancellationRequested();
                if (!reload && next.Event.At.HasValue && lastAt.HasValue && next.Event.At < lastAt) invalidated = true;
                Measurements.Feed(next.Event);
                if (next.Event.At.HasValue) lastAt = Math.Max(lastAt ?? next.Event.At.Value, next.Event.At.Value);
                if (MoveNext(next.Reader)) queue.Enqueue((next.Reader.Current, next.Reader, next.Index), (next.Reader.Current.At ?? 0, next.Index, seq++));
            }
        }
        finally { foreach (var reader in enumerators) reader.Dispose(); }
        BytesRead += tails.Values.Sum(t => t.BytesRead) - bytesBefore;
        foreach (var tail in tails.Values) Changed |= tail.Changed;
        needsReload = Unreadable > 0;
        return !reload && (invalidated || tails.Values.Any(t => t.ResetDetected));
    }
    private bool MoveNext(IEnumerator<LogEvent> reader)
    {
        try { return reader.MoveNext(); }
        catch (IOException) { Unreadable++; Changed = true; return false; }
        catch (UnauthorizedAccessException) { Unreadable++; Changed = true; return false; }
    }
    private void UpdateAntigravity(string dbPath, CancellationToken token)
    {
        Unreadable = 0;
        Changed = false;
        if (!string.Equals(antigravityDbPath, dbPath, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var tail in tails.Values) tail.Dispose();
            tails.Clear();
            antigravityDbPath = dbPath;
            antigravityStamp = default;
            workbuddyLogPath = null; workbuddyStamp = default;
            Measurements = new();
            Changed = true;
        }
        try
        {
            var stamp = AntigravityDbReader.WalAwareStamp(dbPath);
            if (!Changed && stamp == antigravityStamp) return;
            var data = AntigravityDbReader.ReadConversation(dbPath, token: token);
            Measurements = Measurements.FromAntigravity(data);
            antigravityStamp = stamp;
            BytesRead += stamp.Length;
            Changed = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Unreadable++;
            Changed = true;
        }
    }

    private void UpdateWorkBuddy(string logPath, CancellationToken token)
    {
        Unreadable = 0;
        Changed = false;
        if (!string.Equals(workbuddyLogPath, logPath, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var tail in tails.Values) tail.Dispose();
            tails.Clear();
            antigravityDbPath = null; antigravityStamp = default;
            workbuddyLogPath = logPath;
            workbuddyStamp = default;
            Measurements = new();
            Changed = true;
        }
        try
        {
            var info = new FileInfo(logPath);
            var stamp = (info.Exists ? info.Length : 0L, info.Exists ? info.LastWriteTimeUtc.Ticks : 0L);
            if (!Changed && stamp == workbuddyStamp) return;
            var data = WorkBuddyLogReader.ReadFile(logPath, token);
            Measurements = Measurements.FromWorkBuddy(data);
            workbuddyStamp = stamp;
            BytesRead += data.BytesRead;
            Changed = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unreadable++;
            Changed = true;
        }
    }

    private void Reset(string[] paths)
    {
        foreach (var tail in tails.Values) tail.Dispose();
        tails.Clear();
        antigravityDbPath = null; antigravityStamp = default;
        workbuddyLogPath = null; workbuddyStamp = default;
        foreach (string path in paths) tails[path] = new(path);
        Measurements = new(); lastAt = null; needsReload = false;
    }
    public void Dispose() { foreach (var tail in tails.Values) tail.Dispose(); tails.Clear(); }
}
