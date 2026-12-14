using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace CodexTokenMonitor.History;

internal readonly record struct CodexSpeedLogCursor(long Id, long Timestamp, long Nanoseconds);
internal sealed record CodexSpeedLogBatch(CodexSpeedLogCursor Cursor, IReadOnlyList<TurnSpeedEvidence> Evidence);

internal static partial class CodexSpeedTierReader
{
    public static CodexSpeedLogBatch? Read(string codexHome, CodexSpeedLogCursor? cursor = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(codexHome, "logs_2.sqlite");
        if (!File.Exists(path)) return null;

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private,
                Pooling = false, DefaultTimeout = 1
            }.ToString());
            connection.Open();
            // A single WAL-aware snapshot covers both the cursor and the matching rows.
            using var transaction = connection.BeginTransaction(deferred: true);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT id,ts,ts_nanos FROM logs
                WHERE typeof(id)='integer' AND typeof(ts)='integer' AND typeof(ts_nanos)='integer'
                ORDER BY id DESC LIMIT 1
                """;
            CodexSpeedLogCursor tip;
            using (var rows = command.ExecuteReader())
                tip = rows.Read() ? new(rows.GetInt64(0), rows.GetInt64(1), rows.GetInt64(2)) : default;
            if (tip.Id == 0 || tip == cursor) return new(tip, []);

            long start = 0;
            if (cursor is { Id: > 0 } previous && previous.Id < tip.Id)
            {
                // A rotated database can reuse row ids. Replay the retained window if
                // the previous marker vanished or its timestamp changed.
                command.CommandText = "SELECT 1 FROM logs WHERE id=$id AND ts=$ts AND ts_nanos=$ns";
                command.Parameters.AddWithValue("$id", previous.Id);
                command.Parameters.AddWithValue("$ts", previous.Timestamp);
                command.Parameters.AddWithValue("$ns", previous.Nanoseconds);
                if (command.ExecuteScalar() is not null) start = previous.Id;
            }

            command.Parameters.Clear();
            command.CommandText = """
                SELECT thread_id, feedback_log_body FROM logs
                WHERE id > $start AND id <= $end AND target = 'feedback_tags'
                  AND typeof(thread_id)='text' AND typeof(feedback_log_body)='text'
                  AND typeof(ts)='integer' AND typeof(ts_nanos)='integer'
                  AND instr(feedback_log_body, '"service_tier"') > 0
                  AND length(CAST(feedback_log_body AS BLOB)) <= 262144
                """;
            command.Parameters.AddWithValue("$start", start);
            command.Parameters.AddWithValue("$end", tip.Id);
            var turns = new Dictionary<(Guid Thread, Guid Turn), RequestedSpeed>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(reader.GetString(0), "D", out var thread) ||
                    !TryReadTag(reader.GetString(1), thread, out var turn, out var speed)) continue;
                var key = (thread, turn);
                turns[key] = turns.TryGetValue(key, out var seen) && seen != speed ? RequestedSpeed.Unknown : speed;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(tip, turns.Select(kv => new TurnSpeedEvidence(
                kv.Key.Thread.ToString("D"), kv.Key.Turn.ToString("D"), kv.Value)).ToArray());
        }
        catch (SqliteException) { return null; } // Optional debug log can be locked, rotated, or use another schema.
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool TryReadTag(string body, Guid thread, out Guid turn, out RequestedSpeed speed)
    {
        turn = default;
        speed = RequestedSpeed.Unknown;
        const string marker = " tags_json=";
        int split = body.IndexOf(marker, StringComparison.Ordinal);
        if (split < 0 || !body.StartsWith("session_loop{", StringComparison.Ordinal)) return false;
        bool sawThread = false, sawTurn = false;
        foreach (Match span in TraceSpan().Matches(body[..split]))
        {
            foreach (Match field in IdentityField().Matches(span.Groups["fields"].Value))
            {
                var value = field.Groups["value"].ValueSpan;
                if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
                if (!Guid.TryParseExact(value, "D", out var id)) return false;
                if (field.Groups["key"].ValueSpan.StartsWith("turn", StringComparison.Ordinal))
                {
                    if (sawTurn && turn != id) return false;
                    turn = id;
                    sawTurn = true;
                }
                else
                {
                    if (id != thread) return false;
                    if (span.Groups["scope"].ValueSpan.SequenceEqual("session_loop")) sawThread = true;
                }
            }
        }
        if (!sawThread || !sawTurn) return false;

        try
        {
            using var tags = JsonDocument.Parse(body.AsMemory(split + marker.Length));
            if (tags.RootElement.ValueKind != JsonValueKind.Object) return false;
            bool seen = false;
            foreach (var field in tags.RootElement.EnumerateObject())
            {
                if (!field.NameEquals("service_tier"u8)) continue;
                RequestedSpeed next = field.Value.ValueKind != JsonValueKind.String ? RequestedSpeed.Unknown :
                    field.Value.GetString() switch
                    {
                        "priority" => RequestedSpeed.Fast,
                        "default" => RequestedSpeed.Standard,
                        _ => RequestedSpeed.Unknown
                    };
                speed = seen && speed != next ? RequestedSpeed.Unknown : next;
                seen = true;
            }
            return seen;
        }
        catch (JsonException) { return false; }
    }

    [GeneratedRegex(@"(?:^|:)(?<scope>session_loop|codex\.turn_input|turn|run_turn|run_sampling_request|try_run_sampling_request)\{(?<fields>[^{}\r\n]*)\}(?=:)", RegexOptions.CultureInvariant)]
    private static partial Regex TraceSpan();

    [GeneratedRegex("""(?:^| )(?<key>thread_id|thread\.id|conversation\.id|turn_id|turn\.id)=(?<value>"[^"]*"|[^ }\r\n]+)(?= |$)""", RegexOptions.CultureInvariant)]
    private static partial Regex IdentityField();
}
