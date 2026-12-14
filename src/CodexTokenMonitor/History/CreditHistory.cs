using System.Globalization;
using System.Text;
using System.Text.Json;
using CodexTokenMonitor.Core;
using Microsoft.Data.Sqlite;

namespace CodexTokenMonitor.History;

internal sealed record CreditSnapshot(string Scope, long At, string Balance)
{
    internal const string Unknown = "?", Unlimited = "unlimited";

    internal static string? ScopeFrom(JsonElement meta)
    {
        // Only account-scoped sessions bind the creator to subsequent observations.
        string? account = LogEvent.Text(meta, "creator_account_id");
        if (LogEvent.Field(meta, "account_scoped").ValueKind != JsonValueKind.True || string.IsNullOrWhiteSpace(account))
            return null;
        return UsageEntry.Hash($"codex-credits:{account.Length}:{account}:{LogEvent.Text(meta, "creator_user_id")}");
    }

    internal static string? BalanceFrom(JsonElement payload)
    {
        var credits = LogEvent.Field(LogEvent.Field(payload, "rate_limits"), "credits");
        if (credits.ValueKind == JsonValueKind.Undefined) return null;
        if (LogEvent.Field(credits, "unlimited").ValueKind == JsonValueKind.True) return Unlimited;
        var raw = LogEvent.Field(credits, "balance");
        string? text = raw.ValueKind switch { JsonValueKind.Number => raw.GetRawText(), JsonValueKind.String => raw.GetString(), _ => null };
        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value.ToString("G29", CultureInfo.InvariantCulture) : Unknown;
    }
}

public sealed partial class UsageStore
{
    private void SaveCreditSnapshots(SqliteTransaction transaction, string path, bool incremental, CreditSnapshot[] snapshots)
    {
        if (incremental && snapshots.Length == 0) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$path", path);
        if (!incremental)
        {
            command.CommandText = "DELETE FROM credit_snapshots WHERE path=$path";
            command.ExecuteNonQuery();
        }
        if (snapshots.Length == 0) return;
        command.CommandText = "INSERT OR IGNORE INTO credit_snapshots(path,scope,at_ms,balance) VALUES($path,$scope,$at,$balance)";
        var scope = command.Parameters.Add("$scope", SqliteType.Text);
        var time = command.Parameters.Add("$at", SqliteType.Integer);
        var balance = command.Parameters.Add("$balance", SqliteType.Text);
        command.Prepare();
        foreach (var snapshot in snapshots)
        {
            scope.Value = snapshot.Scope; time.Value = snapshot.At; balance.Value = snapshot.Balance;
            command.ExecuteNonQuery();
        }
    }

    internal static string ReadCreditHistoryDescription(string dataDirectory)
    {
        const string empty = "Codex 积分余额：暂无本地观测。";
        string file = Path.Combine(dataDirectory, "usage.sqlite");
        if (!File.Exists(file)) return empty;
        using var read = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2 }.ToString());
        read.Open();
        using var tx = read.BeginTransaction(deferred: true);
        using var command = read.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='credit_snapshots'";
        if (command.ExecuteScalar() is null) return empty;
        command.CommandText = """
            SELECT DISTINCT scope FROM credit_snapshots
            WHERE at_ms=(SELECT MAX(at_ms) FROM credit_snapshots) LIMIT 2
            """;
        string scope;
        using (var newest = command.ExecuteReader())
        {
            if (!newest.Read()) return empty;
            scope = newest.GetString(0);
            if (newest.Read()) return "Codex 积分余额：最近的同一时刻有多个账户来源，余额无法确定。";
        }
        // Overlapping sessions can report the same wallet; a disagreement at one time breaks the delta chain.
        command.CommandText = """
            SELECT at_ms, MIN(balance), MAX(balance) FROM credit_snapshots WHERE scope=$scope
            GROUP BY at_ms ORDER BY at_ms DESC
            """;
        command.Parameters.AddWithValue("$scope", scope);
        using var rows = command.ExecuteReader();
        if (!rows.Read()) return empty;
        static string Value(SqliteDataReader row) => row.GetString(1) == row.GetString(2) ? row.GetString(1) : CreditSnapshot.Unknown;
        static string Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string value = Value(rows);
        var display = value switch { CreditSnapshot.Unknown => "未提供或记录不一致", CreditSnapshot.Unlimited => "无限额", _ => value };
        long at = rows.GetInt64(0);
        var text = new StringBuilder($"Codex 积分余额（最近观测）：{display} · {Time(at)} 北京时间");
        if (scope.Length == 0) return text.Append("\n账户归属未知，仅显示最近观测。").ToString();
        int changes = 0;
        while (changes < 5 && rows.Read())
        {
            string older = Value(rows);
            if (older != value && decimal.TryParse(older, NumberStyles.Float, CultureInfo.InvariantCulture, out var before)
                && decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var after))
            {
                // A difference of extreme valid decimal endpoints can overflow. Show the observations themselves.
                string delta;
                try { decimal difference = after - before; delta = (difference > 0 ? "+" : "") + difference.ToString("G29", CultureInfo.InvariantCulture); }
                catch (OverflowException) { delta = "超出范围"; }
                if (changes++ == 0) text.Append("\n同账户最近余额变化（北京时间）");
                text.Append($"\n{Time(at)}  {older} → {value}（{delta}）");
            }
            value = older;
            at = rows.GetInt64(0);
        }
        if (changes == 0) text.Append("\n暂无可比较的余额变动。");
        return text.Append("\n余额为账户级观测，变动可能包含其他会话或产品。").ToString();
    }
}
