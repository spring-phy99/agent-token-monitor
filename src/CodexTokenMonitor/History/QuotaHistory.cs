using System.Globalization;
using Microsoft.Data.Sqlite;

namespace CodexTokenMonitor.History;

internal sealed record QuotaObservation(string Tool, string AccountKey, string Pool, int WindowMinutes,
    double RemainingPercent, DateTimeOffset ObservedAt, DateTimeOffset? ResetsAt)
{
    public string? ResetHint { get; init; }
}

public sealed partial class UsageStore
{
    // Keep source ownership: reparsing a changed log replaces its observations without losing other copies.
    private void EnsureQuotaHistory() => Execute("""
        CREATE TABLE IF NOT EXISTS quota_observations(
          source TEXT NOT NULL, tool TEXT NOT NULL, account_key TEXT NOT NULL, pool TEXT NOT NULL,
          minutes INTEGER NOT NULL, at_ms INTEGER NOT NULL, remaining REAL NOT NULL, reset_ms INTEGER NOT NULL, reset_hint TEXT NOT NULL,
          PRIMARY KEY(source,tool,account_key,pool,minutes,at_ms,remaining,reset_ms,reset_hint)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS quota_latest ON quota_observations(tool,at_ms DESC,account_key);
        CREATE INDEX IF NOT EXISTS quota_stream ON quota_observations(tool,account_key,pool,minutes,at_ms DESC,remaining,reset_ms);
        CREATE TABLE IF NOT EXISTS workbuddy_credits(
          source TEXT NOT NULL, event_id TEXT NOT NULL, at_ms INTEGER NOT NULL,
          model TEXT NOT NULL, credit REAL NOT NULL, original_credit REAL,
          PRIMARY KEY(source,event_id)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS wb_credits_time ON workbuddy_credits(at_ms DESC);
        """);

    internal void AppendQuotaObservations(IReadOnlyList<QuotaObservation> snapshots)
    {
        if (snapshots.Count == 0) return;
        if (batchTransaction is not null)
        {
            SaveQuotaObservations(batchTransaction, "", true, snapshots);
            return;
        }
        using var transaction = connection.BeginTransaction();
        SaveQuotaObservations(transaction, "", true, snapshots);
        transaction.Commit();
    }

    private const long NoReset = long.MinValue;

    private void SaveQuotaObservations(SqliteTransaction transaction, string path, bool incremental, IReadOnlyList<QuotaObservation> snapshots)
    {
        if (incremental && snapshots.Count == 0) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$source", path);
        if (!incremental)
        {
            command.CommandText = "DELETE FROM quota_observations WHERE source=$source";
            command.ExecuteNonQuery();
        }
        if (snapshots.Count == 0) return;
        command.CommandText = """
            INSERT OR IGNORE INTO quota_observations(source,tool,account_key,pool,minutes,at_ms,remaining,reset_ms,reset_hint)
            VALUES($source,$tool,$account,$pool,$minutes,$at,$remaining,$reset,$hint)
            """;
        var tool = command.Parameters.Add("$tool", SqliteType.Text);
        var account = command.Parameters.Add("$account", SqliteType.Text);
        var pool = command.Parameters.Add("$pool", SqliteType.Text);
        var minutes = command.Parameters.Add("$minutes", SqliteType.Integer);
        var at = command.Parameters.Add("$at", SqliteType.Integer);
        var remaining = command.Parameters.Add("$remaining", SqliteType.Real);
        var reset = command.Parameters.Add("$reset", SqliteType.Integer);
        var hint = command.Parameters.Add("$hint", SqliteType.Text);
        command.Prepare();
        foreach (var snapshot in snapshots)
        {
            if (snapshot.Tool is not ("Codex" or "Antigravity" or "WorkBuddy") || string.IsNullOrWhiteSpace(snapshot.Pool)
                || snapshot.WindowMinutes <= 0 || !double.IsFinite(snapshot.RemainingPercent)
                || snapshot.RemainingPercent is < 0 or > 100) continue;
            tool.Value = snapshot.Tool;
            account.Value = snapshot.AccountKey;
            pool.Value = snapshot.Pool;
            minutes.Value = snapshot.WindowMinutes;
            at.Value = snapshot.ObservedAt.ToUnixTimeMilliseconds();
            remaining.Value = snapshot.RemainingPercent;
            reset.Value = snapshot.ResetsAt?.ToUnixTimeMilliseconds() ?? NoReset;
            hint.Value = snapshot.ResetsAt.HasValue ? "" : snapshot.ResetHint?.Trim() ?? "";
            command.ExecuteNonQuery();
        }
    }

    private void SaveWorkBuddyCredits(SqliteTransaction transaction, string path, bool incremental, IReadOnlyList<WorkBuddyCreditCharge> charges)
    {
        if (incremental && charges.Count == 0) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$source", path);
        if (!incremental)
        {
            command.CommandText = "DELETE FROM workbuddy_credits WHERE source=$source";
            command.ExecuteNonQuery();
        }
        if (charges.Count == 0) return;
        command.CommandText = """
            INSERT OR REPLACE INTO workbuddy_credits(source,event_id,at_ms,model,credit,original_credit)
            VALUES($source,$id,$at,$model,$credit,$orig)
            """;
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var at = command.Parameters.Add("$at", SqliteType.Integer);
        var model = command.Parameters.Add("$model", SqliteType.Text);
        var credit = command.Parameters.Add("$credit", SqliteType.Real);
        var orig = command.Parameters.Add("$orig", SqliteType.Real);
        command.Prepare();
        foreach (var ch in charges)
        {
            if (string.IsNullOrWhiteSpace(ch.EventId) || !double.IsFinite(ch.Credit) || ch.Credit <= 0) continue;
            id.Value = ch.EventId;
            at.Value = ch.AtMs;
            model.Value = ch.Model;
            credit.Value = ch.Credit;
            orig.Value = ch.OriginalCredit is double oc && double.IsFinite(oc) && oc > 0 ? oc : DBNull.Value;
            command.ExecuteNonQuery();
        }
    }

    internal static string ReadQuotaHistoryDescription(string dataDirectory, DateTimeOffset? now = null)
    {
        const string noCodex = "Codex：暂无额度记录。更新统计时会读取会话日志里的额度。";
        string file = Path.Combine(dataDirectory, "usage.sqlite");
        if (!File.Exists(file)) return noCodex;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2 }.ToString());
        db.Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='quota_observations'";
        if (command.ExecuteScalar() is null) return noCodex;
        var lines = new List<string>();
        long nowMs = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        foreach (string tool in new[] { "Codex" })
        {
            if (lines.Count > 0) lines.Add("");
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$tool", tool);
            command.CommandText = """
                SELECT DISTINCT account_key,at_ms FROM quota_observations WHERE tool=$tool
                AND at_ms=(SELECT MAX(at_ms) FROM quota_observations WHERE tool=$tool) LIMIT 2
                """;
            string account;
            long latest;
            using (var rows = command.ExecuteReader())
            {
                if (!rows.Read()) { lines.Add(noCodex); continue; }
                account = rows.GetString(0);
                latest = rows.GetInt64(1);
                if (rows.Read()) { lines.Add(tool + "：最近同一时刻有多个账户，无法确定额度。"); continue; }
            }

            lines.Add(tool + (account.Length == 0 ? "（账户未识别，最近一次观测）" : "（最近观测的账户）"));
            command.Parameters.AddWithValue("$account", account);
            string scope = "tool=$tool AND account_key=$account";
            if (account.Length == 0)
            {
                scope += " AND at_ms=$latest";
                command.Parameters.AddWithValue("$latest", latest);
            }
            command.CommandText = $"SELECT DISTINCT pool,minutes FROM quota_observations WHERE {scope} ORDER BY pool,minutes DESC";
            var streams = new List<(string Pool, int Window)>();
            using (var rows = command.ExecuteReader())
                while (rows.Read()) streams.Add((rows.GetString(0), rows.GetInt32(1)));
            var poolParam = command.Parameters.Add("$pool", SqliteType.Text);
            var minutesParam = command.Parameters.Add("$minutes", SqliteType.Integer);
            command.CommandText = $"""
                SELECT at_ms,MIN(remaining),MAX(remaining),MIN(reset_ms),MAX(reset_ms),MIN(reset_hint),MAX(reset_hint)
                FROM quota_observations WHERE {scope} AND pool=$pool AND minutes=$minutes
                GROUP BY at_ms ORDER BY at_ms DESC
                """;
            foreach (var (pool, minutes) in streams)
            {
                poolParam.Value = pool;
                minutesParam.Value = minutes;
                using var rows = command.ExecuteReader();
                if (!rows.Read()) continue;
                string label = QuotaWindow(tool, pool, minutes);
                long at = rows.GetInt64(0);
                var (value, reset) = ReadQuotaState(rows);
                string resetLabel = reset == NoReset ? "重置时间未知" : (reset <= nowMs ? "已过重置时间 " : "重置于 ") + QuotaTime(reset);
                if (reset == NoReset && rows.GetString(5) is { Length: > 0 } hint && hint == rows.GetString(6))
                    resetLabel = $"观测时约 {hint} 后重置";
                lines.Add(value.HasValue
                    ? $"{label}　剩余 {QuotaPercent(value.Value)}　·　{QuotaTime(at)} 观测　·　{resetLabel}"
                    : $"{label}　同一时刻记录不一致　·　{QuotaTime(at)}");
                if (!value.HasValue || account.Length == 0) continue;
                var previous = new List<string>();
                while (previous.Count < 3 && rows.Read())
                {
                    var older = ReadQuotaState(rows);
                    if (older.Value is null) break;
                    if (older == (value, reset)) continue;
                    previous.Add($"{QuotaTime(rows.GetInt64(0))} {QuotaPercent(older.Value.Value)}");
                    (value, reset) = older;
                }
                if (previous.Count > 0) lines.Add("  此前　" + string.Join("　·　", previous));
            }
            if (account.Length == 0) AddUnboundQuotaHistory(command, tool, latest, lines);
        }
        return string.Join("\n", lines) + "\n时间均为北京时间。";
    }

    private static void AddUnboundQuotaHistory(SqliteCommand command, string tool, long latest, List<string> lines)
    {
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$tool", tool);
        command.Parameters.AddWithValue("$latest", latest);
        command.CommandText = """
            SELECT at_ms,pool,minutes,MIN(remaining),MAX(remaining) FROM quota_observations
            WHERE tool=$tool AND account_key='' AND at_ms IN (
              SELECT DISTINCT at_ms FROM quota_observations WHERE tool=$tool AND account_key='' AND at_ms<$latest
              ORDER BY at_ms DESC LIMIT 3
            ) GROUP BY at_ms,pool,minutes ORDER BY at_ms DESC,pool,minutes DESC
            """;
        using var rows = command.ExecuteReader();
        long? last = null;
        var readings = new List<string>();
        while (rows.Read())
        {
            long at = rows.GetInt64(0);
            if (!last.HasValue) lines.Add("此前独立观测（账户未识别）");
            else if (last != at) { lines.Add(QuotaTime(last.Value) + "　" + string.Join("，", readings)); readings.Clear(); }
            last = at;
            string value = rows.GetDouble(3) == rows.GetDouble(4) ? QuotaPercent(rows.GetDouble(3)) : "记录不一致";
            readings.Add($"{QuotaWindow(tool, rows.GetString(1), rows.GetInt32(2))} {value}");
        }
        if (last.HasValue) lines.Add(QuotaTime(last.Value) + "　" + string.Join("，", readings));
    }

    private static string QuotaWindow(string tool, string pool, int minutes)
    {
        string window = minutes switch { 10080 => "每周", 300 => "5 小时", 1440 => "每日", _ => $"{minutes} 分钟" };
        return pool.Equals(tool, StringComparison.OrdinalIgnoreCase) ? window : $"{pool} · {window}";
    }

    private static (double? Value, long Reset) ReadQuotaState(SqliteDataReader row)
    {
        double minimum = row.GetDouble(1);
        long reset = row.GetInt64(3);
        return minimum == row.GetDouble(2) && reset == row.GetInt64(4) ? (minimum, reset) : (null, NoReset);
    }

    private static string QuotaTime(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms)
        .ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static string QuotaPercent(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "%";
}
