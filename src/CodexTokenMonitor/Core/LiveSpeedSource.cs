namespace CodexTokenMonitor.Core;

public sealed record SpeedReading(SessionInfo? Session, Sample? Latest, string Stage, double? LastEvent, int Watched, int Unreadable, double? StageSince = null)
{
    public double? AgeSeconds(DateTimeOffset now) => Latest?.At is double at ? Math.Max(0, (now.ToUnixTimeMilliseconds() - at) / 1000d) : null;
    public bool Active(DateTimeOffset now) => Stage is "generating" or "tools" && LastEvent is double at && now.ToUnixTimeMilliseconds() - at <= 120_000;
    public double? RecentRate(DateTimeOffset now) => AgeSeconds(now) is <= 120 ? Latest?.Rate : null;
    public double? ActiveElapsedSeconds(DateTimeOffset now)
    {
        if (!Active(now)) return null;
        double? anchor = StageSince ?? LastEvent;
        return anchor is double start ? Math.Max(0, (now.ToUnixTimeMilliseconds() - start) / 1000d) : null;
    }
}

// Reuses the read-only incremental reader. Auto mode bounds work to eight recently written sessions.
public sealed class LiveSpeedSource(string home, string[]? logs = null, string? antigravityHome = null, string? workbuddyHome = null) : IDisposable
{
    private readonly SessionCatalog catalog = new(home, logs, antigravityHome, workbuddyHome);
    private readonly Dictionary<string, SessionReader> readers = [];
    private DateTimeOffset nextDiscovery = DateTimeOffset.MinValue;
    public SessionInfo[] Sessions { get; private set; } = [];
    public SpeedReading Poll(string? selectedId, DateTimeOffset now, CancellationToken token = default)
    {
        if (now >= nextDiscovery)
        { Sessions = catalog.Refresh(token); nextDiscovery = now.AddSeconds(5); }
        var watched = selectedId is null ? Sessions.Take(8).ToArray() : Sessions.Where(s => s.Id == selectedId).ToArray();
        foreach (string obsolete in readers.Keys.Except(watched.Select(s => s.Id)).ToArray()) { readers[obsolete].Dispose(); readers.Remove(obsolete); }
        foreach (var session in watched)
        {
            if (!readers.TryGetValue(session.Id, out var reader)) { reader = new(); readers.Add(session.Id, reader); }
            reader.Update(session.Paths, token);
        }
        var target = watched.OrderByDescending(s => readers[s.Id].Measurements.LastEvent ?? double.MinValue).FirstOrDefault();
        if (target is null) return new(null, null, "idle", null, 0, catalog.Unreadable);
        var measurements = readers[target.Id].Measurements;
        // Missing/invalid timing stays missing. Do not substitute tokens divided by polling time.
        var latest = measurements.Samples.OrderByDescending(s => s.At).FirstOrDefault();
        return new(target, latest, measurements.Stage, measurements.LastEvent, watched.Length, catalog.Unreadable + readers.Values.Sum(r => r.Unreadable), measurements.StageSince);
    }
    public void Dispose() { foreach (var reader in readers.Values) reader.Dispose(); readers.Clear(); }
}
