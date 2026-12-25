using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace CodexTokenMonitor.History;

internal readonly record struct QuotaTrendPoint(DateTimeOffset At, double? Percent, DateTimeOffset? ResetsAt,
    string? ResetHint, bool Anonymous, bool ConnectPrevious = false, double? Delta = null, bool ResetBoundary = false)
{
    private static readonly Regex Countdown = new(@"^(?:(?<d>[0-9]{1,2})(?:d|天)\s*)?(?:(?<h>[0-9]{1,2})(?:h|小时)\s*)?(?:(?<m>[0-9]{1,2})(?:m|分钟))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal bool IsExpired(DateTimeOffset now, int windowMinutes)
    {
        if (ResetsAt is { } reset) return now >= reset;
        // Never carry an observation without a reset timestamp beyond the latest possible end of its window.
        TimeSpan age = now - At;
        return age >= TimeSpan.FromMinutes(windowMinutes) ||
            (ResetHint is { } hint && CountdownUpperBound(hint) is { } bound && age >= bound);
    }

    private static TimeSpan? CountdownUpperBound(string hint)
    {
        if (hint == "<1m") return TimeSpan.FromMinutes(1);
        var match = Countdown.Match(hint);
        if (!match.Success || match.Length == 0) return null;
        int Units(string name) => match.Groups[name].Success
            ? int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture) : 0;
        int precision = match.Groups["m"].Success ? 1 : match.Groups["h"].Success ? 60 : 1440;
        return TimeSpan.FromMinutes(Units("d") * 1440 + Units("h") * 60 + Units("m") + precision);
    }
}

internal sealed record QuotaPoolTrend(string Tool, string Pool, string Label, QuotaWindowTrend FiveHour,
    QuotaWindowTrend Weekly, bool AmbiguousAccount = false, int PrimaryWindowMinutes = 10080);

internal sealed record WorkBuddyCreditModel(string Model, double Credits, int Requests);
internal sealed record WorkBuddyCreditDay(string Day, double Credits, int Requests);
internal sealed record WorkBuddyCreditSummary(
    double TotalCredits,
    double TodayCredits,
    double Last7DaysCredits,
    double Last30DaysCredits,
    int ChargedRequests,
    DateTimeOffset? FirstAt,
    DateTimeOffset? LatestAt,
    WorkBuddyCreditModel[] TopModels,
    WorkBuddyCreditDay[] DailyTotals);

internal sealed class QuotaWindowTrend(QuotaTrendPoint? latest, QuotaTrendPoint[] points)
{
    internal QuotaTrendPoint? Latest { get; } = latest;
    internal DateTimeOffset? FirstObservation => points.Length == 0 ? null : points[0].At;
    internal static readonly QuotaWindowTrend Empty = new(null, []);

    // Keep real samples at each pixel's endpoints and extremes. A removed break must never join two cycles.
    internal QuotaTrendPoint[] GetPoints(DateTimeOffset start, DateTimeOffset end, int pixelWidth)
    {
        if (end < start || pixelWidth <= 0) return [];
        int first = LowerBound(start, inclusive: true), limit = LowerBound(end, inclusive: false);
        if (first == limit) return [];
        if (end == start || limit - first <= 2L * pixelWidth)
        {
            var visible = points[first..limit];
            visible[0] = visible[0] with { ConnectPrevious = false };
            return visible;
        }
        double bucketsPerTick = pixelWidth / (double)(end - start).Ticks;
        int Bucket(int index) => Math.Min(pixelWidth - 1, (int)((points[index].At - start).Ticks * bucketsPerTick));
        var result = new List<QuotaTrendPoint>();
        Span<int> keep = stackalloc int[6];
        int previous = first - 1;
        for (int head = first; head < limit;)
        {
            int bucket = Bucket(head), min = -1, max = -1, reset = -1, conflict = -1, tail = head;
            while (tail < limit && Bucket(tail) == bucket)
            {
                var point = points[tail];
                if (point.Percent is double value)
                {
                    if (min < 0 || value < points[min].Percent) min = tail;
                    if (max < 0 || value > points[max].Percent) max = tail;
                }
                else if (conflict < 0) conflict = tail;
                if (reset < 0 && point.ResetBoundary) reset = tail;
                tail++;
            }
            keep[0] = head; keep[1] = tail - 1; keep[2] = min; keep[3] = max; keep[4] = reset; keep[5] = conflict;
            keep.Sort();
            foreach (int index in keep)
            {
                if (index <= previous) continue;
                bool connect = result.Count > 0;
                for (int i = previous + 1; connect && i <= index; i++) connect = points[i].ConnectPrevious;
                result.Add(points[index] with { ConnectPrevious = connect });
                previous = index;
            }
            head = tail;
        }
        return result.ToArray();
    }

    private int LowerBound(DateTimeOffset time, bool inclusive)
    {
        int low = 0, high = points.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (points[mid].At < time || (!inclusive && points[mid].At == time)) low = mid + 1;
            else high = mid;
        }
        return low;
    }
}

internal sealed record QuotaTrendData(DateTimeOffset AsOf, IReadOnlyList<QuotaPoolTrend> Pools, bool IncludesFullHistory = false,
    WorkBuddyCreditSummary? WorkBuddyCredits = null)
{
    private static readonly (string Tool, string Pool, string Label)[] Primary =
        [("Codex", "codex", "Codex")];

    internal static QuotaTrendData Empty(DateTimeOffset now, bool fullHistory = false) => new(now, Primary.Select(p =>
        new QuotaPoolTrend(p.Tool, p.Pool, p.Label, QuotaWindowTrend.Empty, QuotaWindowTrend.Empty)).ToArray(), fullHistory);

    internal DateTimeOffset RangeStart(QuotaPoolTrend pool, bool weekly)
    {
        var start = pool.Tool == "Codex" ? UsageCalendar.HistoricalTargetStart
            : (weekly ? pool.Weekly : pool.FiveHour).FirstObservation ?? AsOf;
        return start < AsOf ? start : AsOf;
    }

    internal static QuotaTrendData Read(string dataDirectory, DateTimeOffset now, bool fullHistory = false)
    {
        string file = Path.Combine(dataDirectory, "usage.sqlite");
        if (!File.Exists(file)) return Empty(now, fullHistory);
        var settings = HistorySettings.Load(dataDirectory);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2 }.ToString());
        db.Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='quota_observations'";
        if (cmd.ExecuteScalar() is null) return Empty(now, fullHistory);
        var pools = Empty(now).Pools.ToDictionary(p => (p.Tool, p.Pool));
        var toolsToRead = settings.IncludeWorkBuddy ? new[] { "Codex", "WorkBuddy" } : new[] { "Codex" };
        foreach (string tool in toolsToRead)
        {
            long historyStart = tool == "Codex" ? UsageCalendar.HistoricalTargetStart.ToUnixTimeMilliseconds() : 0L;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$tool", tool);
            cmd.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$historyStart", historyStart);
            cmd.CommandText = """
                SELECT DISTINCT account_key,at_ms FROM quota_observations WHERE tool=$tool AND
                    at_ms=(SELECT MAX(at_ms) FROM quota_observations WHERE tool=$tool AND at_ms BETWEEN $historyStart AND $now) LIMIT 2
                """;
            string account;
            long latestBatch;
            using (var reader = cmd.ExecuteReader())
            {
                if (!reader.Read()) continue;
                account = reader.GetString(0); latestBatch = reader.GetInt64(1);
                if (reader.Read())
                {
                    foreach (var p in Primary.Where(p => p.Tool == tool))
                        pools[(tool, p.Pool)] = pools[(tool, p.Pool)] with { AmbiguousAccount = true };
                    continue;
                }
            }
            // The latest identified account and the independent anonymous samples are separate streams.
            // An old unknown window is never a substitute for the newest account observation.
            cmd.Parameters.AddWithValue("$account", account);
            cmd.CommandText = tool == "WorkBuddy"
                ? """
                    SELECT account_key,pool,minutes,MAX(at_ms) FROM quota_observations INDEXED BY quota_stream WHERE tool=$tool
                        AND account_key IN ($account,'') AND minutes IN (300,1440,10080) AND at_ms BETWEEN $historyStart AND $now
                        GROUP BY account_key,pool,minutes
                    """
                : """
                    SELECT account_key,pool,minutes,MAX(at_ms) FROM quota_observations INDEXED BY quota_stream WHERE tool=$tool
                        AND account_key IN ($account,'') AND minutes IN (300,10080) AND at_ms BETWEEN $historyStart AND $now
                        GROUP BY account_key,pool,minutes
                    """;
            var streams = new List<(string Scope, string Pool, int Minutes, long Last)>();
            using (var reader = cmd.ExecuteReader())
                while (reader.Read()) streams.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$tool", tool);
            cmd.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            var scopeParam = cmd.Parameters.Add("$scope", SqliteType.Text);
            var poolParam = cmd.Parameters.Add("$pool", SqliteType.Text);
            var windowParam = cmd.Parameters.Add("$window", SqliteType.Integer);
            var startParam = cmd.Parameters.Add("$start", SqliteType.Integer);
            cmd.CommandText = """
                SELECT at_ms, MIN(remaining), MAX(remaining), MIN(reset_ms), MAX(reset_ms),
                    MIN(CASE WHEN reset_ms=-9223372036854775808 THEN reset_hint ELSE '' END),
                    MAX(CASE WHEN reset_ms=-9223372036854775808 THEN reset_hint ELSE '' END)
                    FROM quota_observations WHERE tool=$tool AND account_key=$scope AND pool=$pool AND minutes=$window
                    AND at_ms BETWEEN $start AND $now GROUP BY at_ms ORDER BY at_ms
                """;
            long cutoff = fullHistory ? historyStart : Math.Max(historyStart, now.AddDays(-30).ToUnixTimeMilliseconds());
            foreach (var group in streams.GroupBy(s => (s.Pool, s.Minutes)))
            {
                var points = new List<QuotaTrendPoint>();
                QuotaTrendPoint? latest = null;
                foreach (var stream in group)
                {
                    bool anonymous = stream.Scope.Length == 0;
                    bool offersSummary = stream.Scope == account && (!anonymous || stream.Last == latestBatch);
                    scopeParam.Value = stream.Scope; poolParam.Value = stream.Pool; windowParam.Value = stream.Minutes;
                    startParam.Value = offersSummary ? Math.Min(stream.Last, cutoff) : cutoff;
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        var point = ReadPoint(reader, anonymous);
                        if (offersSummary) latest = point;
                        if (reader.GetInt64(0) >= cutoff) points.Add(point);
                    }
                }
                points.Sort((a, b) => a.At.CompareTo(b.At));
                Segment(points, group.Key.Minutes);
                var window = new QuotaWindowTrend(latest, points.ToArray());
                var key = (tool, group.Key.Pool);
                if (!pools.TryGetValue(key, out var pool))
                {
                    if (latest is null && points.Count == 0) continue;
                    pool = new(tool, key.Pool, $"{tool} · {key.Pool}", QuotaWindowTrend.Empty, QuotaWindowTrend.Empty,
                        PrimaryWindowMinutes: tool == "WorkBuddy" ? group.Key.Minutes : 10080);
                }
                pools[key] = group.Key.Minutes == 300
                    ? pool with { FiveHour = window }
                    : pool with { Weekly = window, PrimaryWindowMinutes = group.Key.Minutes };
            }
        }
        var orderedPools = pools.Values
            .OrderBy(p => p.Tool == "Codex" ? 0 : 1)
            .ThenBy(p => p.Tool == "Codex" && p.Pool == "codex" ? 0 : 1)
            .ThenByDescending(p => (p.Weekly.Latest?.At ?? p.FiveHour.Latest?.At ?? DateTimeOffset.MinValue))
            .ThenBy(p => p.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var wbCredits = settings.IncludeWorkBuddy ? ReadWorkBuddyCredits(db, tx, now, fullHistory) : null;
        return new(now, orderedPools, fullHistory, wbCredits);
    }

    private static WorkBuddyCreditSummary? ReadWorkBuddyCredits(SqliteConnection db, SqliteTransaction tx, DateTimeOffset now, bool fullHistory)
    {
        using var check = db.CreateCommand();
        check.Transaction = tx;
        check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='workbuddy_credits'";
        if (check.ExecuteScalar() is null) return null;

        int todayDayNum = UsageCalendar.DayNumberFromMs(now.ToUnixTimeMilliseconds());
        int last7Start = todayDayNum - 6;
        int last30Start = todayDayNum - 29;
        long nowMs = now.ToUnixTimeMilliseconds();

        double total = 0, today = 0, last7 = 0, last30 = 0;
        int count = 0;
        long? firstMs = null, latestMs = null;
        var byModel = new Dictionary<string, (double Credits, int Requests)>(StringComparer.OrdinalIgnoreCase);
        var byDay = new Dictionary<int, (double Credits, int Requests)>();

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$now", nowMs);
        cmd.CommandText = "SELECT at_ms, model, credit FROM workbuddy_credits WHERE at_ms <= $now AND credit > 0;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long atMs = reader.GetInt64(0);
            string model = reader.GetString(1);
            double credit = reader.GetDouble(2);
            if (!double.IsFinite(credit) || credit <= 0) continue;

            count++;
            total += credit;
            if (!firstMs.HasValue || atMs < firstMs.Value) firstMs = atMs;
            if (!latestMs.HasValue || atMs > latestMs.Value) latestMs = atMs;

            int dayNum = UsageCalendar.DayNumberFromMs(atMs);
            if (dayNum == todayDayNum) today += credit;
            if (dayNum >= last7Start && dayNum <= todayDayNum) last7 += credit;
            if (dayNum >= last30Start && dayNum <= todayDayNum) last30 += credit;

            var mAcc = byModel.GetValueOrDefault(model);
            byModel[model] = (mAcc.Credits + credit, mAcc.Requests + 1);

            if (fullHistory || dayNum >= last30Start)
            {
                var dAcc = byDay.GetValueOrDefault(dayNum);
                byDay[dayNum] = (dAcc.Credits + credit, dAcc.Requests + 1);
            }
        }
        if (count == 0) return null;

        var topModels = byModel
            .OrderByDescending(kv => kv.Value.Credits)
            .Select(kv => new WorkBuddyCreditModel(kv.Key, kv.Value.Credits, kv.Value.Requests))
            .ToArray();
        var dailyTotals = byDay
            .OrderByDescending(kv => kv.Key)
            .Select(kv => new WorkBuddyCreditDay(UsageCalendar.DayString(kv.Key), kv.Value.Credits, kv.Value.Requests))
            .ToArray();
        return new WorkBuddyCreditSummary(
            total, today, last7, last30, count,
            firstMs.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(firstMs.Value) : null,
            latestMs.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(latestMs.Value) : null,
            topModels, dailyTotals);
    }

    private static QuotaTrendPoint ReadPoint(SqliteDataReader reader, bool anonymous)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0));
        double percent = reader.GetDouble(1);
        long reset = reader.GetInt64(3);
        if (percent != reader.GetDouble(2) || reset != reader.GetInt64(4))
            return new(at, null, null, null, anonymous);
        string hint = reader.GetString(5);
        return new(at, percent, reset == long.MinValue ? null : DateTimeOffset.FromUnixTimeMilliseconds(reset),
            hint.Length > 0 && hint == reader.GetString(6) ? hint : null, anonymous);
    }

    private static void Segment(List<QuotaTrendPoint> points, int minutes)
    {
        // Even for one account, intermittent observations do not describe consumption during long gaps.
        var maxGap = minutes == 300 ? TimeSpan.FromHours(1) : minutes == 1440 ? TimeSpan.FromHours(6) : TimeSpan.FromHours(12);
        for (int i = 1; i < points.Count; i++)
        {
            var old = points[i - 1];
            var current = points[i];
            if (old.Anonymous || current.Anonymous || !old.Percent.HasValue || !current.Percent.HasValue) continue;
            bool reset = old.ResetsAt is { } previousReset && old.At < previousReset && current.At >= previousReset;
            // Consecutive Codex responses can round the same future reset a few seconds apart.
            bool sameWindow = old.ResetsAt is { } end && current.ResetsAt is { } nextEnd &&
                end > current.At && nextEnd > current.At && (end - nextEnd).Duration() <= TimeSpan.FromSeconds(5);
            double delta = current.Percent.Value - old.Percent.Value;
            bool connect = !reset && sameWindow && current.At - old.At <= maxGap && delta <= 0;
            points[i] = current with { ResetBoundary = reset, ConnectPrevious = connect, Delta = connect ? delta : null };
        }
    }
}
