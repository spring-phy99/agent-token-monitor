using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace CodexTokenMonitor.History;

// Persist only source facts. The head can move back to a previously observed payload.
internal sealed record SourceObservation(string Id, string ThreadId, string? ParentId, string Agent, long? At,
    string Model, string Project, long? Input, long? Cached, long? Output, long? Reasoning, string Evidence,
    Core.UsageContext Context, string? ResponseId, long? CacheWriteInput, string Effort = "", string? TurnId = null)
{
    public static SourceObservation From(UsageEntry e) => new(e.Id, e.ThreadId, e.ParentId, e.Agent, e.At,
        e.Model, e.Project, e.Input, e.Cached, e.Output, e.Reasoning, e.Evidence, e.Context, e.ResponseId, e.CacheWriteInput, e.Effort, e.TurnId);
    public UsageEntry ToEntry() => new(Id, ThreadId, ParentId, Agent, At, Model, Project, Input, Cached, Output, Reasoning, Evidence)
        { Context = Context, ResponseId = ResponseId, CacheWriteInput = CacheWriteInput, Effort = Effort ?? "", TurnId = TurnId };
}

[JsonSerializable(typeof(SourceObservation))]
[JsonSerializable(typeof(ParseDiagnostics))]
[JsonSerializable(typeof(HistoryCheckpoint))]
[JsonSerializable(typeof(ScanReport))]
internal sealed partial class StoreJsonContext : JsonSerializerContext;

public sealed partial class UsageStore : IDisposable
{
    private const int SchemaVersion = 4;
    private readonly SqliteConnection connection;
    private SqliteTransaction? batchTransaction;
    public string DirectoryPath { get; }

    public UsageStore(string directory)
    {
        DirectoryPath = Path.GetFullPath(directory);
        Directory.CreateDirectory(DirectoryPath);
        connection = new(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(DirectoryPath, "usage.sqlite"), DefaultTimeout = 15, Pooling = false }.ToString());
        connection.Open();
        using (var version = connection.CreateCommand())
        {
            version.CommandText = "PRAGMA user_version";
            if ((long)version.ExecuteScalar()! > SchemaVersion)
                throw new InvalidDataException("数据库版本高于此程序支持的版本，请使用对应版本程序。");
        }
        Execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=15000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-32000;");
        Execute("""
            CREATE TABLE IF NOT EXISTS events(
              id TEXT PRIMARY KEY, thread_id TEXT NOT NULL, parent_id TEXT, agent TEXT NOT NULL,
              at_ms INTEGER, model TEXT NOT NULL, project TEXT NOT NULL,
              input INTEGER, cached INTEGER, output INTEGER, reasoning INTEGER, evidence TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS events_at ON events(at_ms);
            CREATE INDEX IF NOT EXISTS events_thread ON events(thread_id);
            CREATE TABLE IF NOT EXISTS files(path TEXT PRIMARY KEY, fingerprint TEXT NOT NULL, diagnostics TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS file_events(path TEXT NOT NULL, event_id TEXT NOT NULL,
              PRIMARY KEY(path,event_id), FOREIGN KEY(event_id) REFERENCES events(id) ON DELETE CASCADE);
            CREATE INDEX IF NOT EXISTS file_events_event ON file_events(event_id);
            CREATE TABLE IF NOT EXISTS metadata(key TEXT PRIMARY KEY,value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS accounting_context(thread_id TEXT PRIMARY KEY,
              provider TEXT NOT NULL,chatgpt_account INTEGER,agent_kind TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS live_usage(id TEXT PRIMARY KEY,thread_id TEXT NOT NULL,at_ms INTEGER NOT NULL,
              model TEXT NOT NULL,input INTEGER NOT NULL,cached INTEGER,output INTEGER NOT NULL,reasoning INTEGER,auth_mode TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS live_usage_thread ON live_usage(thread_id);
            CREATE TABLE IF NOT EXISTS live_projects(thread_id TEXT PRIMARY KEY,project TEXT NOT NULL,user_assigned INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS history_checkpoints(path TEXT PRIMARY KEY,projection TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS credit_snapshots(path TEXT NOT NULL, scope TEXT NOT NULL, at_ms INTEGER NOT NULL, balance TEXT NOT NULL,
              PRIMARY KEY(path,scope,at_ms,balance)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS credit_snapshots_time ON credit_snapshots(at_ms DESC,scope);
            CREATE INDEX IF NOT EXISTS credit_snapshots_account ON credit_snapshots(scope,at_ms DESC,balance);
            -- Additive metadata: running v4 collectors can keep writing their existing tables.
            CREATE TABLE IF NOT EXISTS event_speed_turns(event_id TEXT PRIMARY KEY REFERENCES events(id) ON DELETE CASCADE,
              turn_id TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS turn_speed_evidence(thread_id TEXT COLLATE NOCASE NOT NULL,turn_id TEXT COLLATE NOCASE NOT NULL,requested_speed INTEGER NOT NULL,
              PRIMARY KEY(thread_id,turn_id)) WITHOUT ROWID;
            """);
        EnsureQuotaHistory();
        Migrate();
        EnsureUsageRevision();
    }

    internal void BeginBatch()
    {
        if (batchTransaction is not null) throw new InvalidOperationException("Batch transaction already active.");
        batchTransaction = connection.BeginTransaction();
    }

    internal void CommitBatch()
    {
        if (batchTransaction is null) return;
        batchTransaction.Commit();
        batchTransaction.Dispose();
        batchTransaction = null;
        view = null;
    }

    internal void RollbackBatch()
    {
        if (batchTransaction is null) return;
        try { batchTransaction.Rollback(); } catch { }
        batchTransaction.Dispose();
        batchTransaction = null;
        view = null;
    }

    // A new connection's PRAGMA data_version cannot be compared with an earlier connection.
    // These triggers also observe writes from collectors that predate this revision counter.
    private void EnsureUsageRevision()
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM metadata WHERE key='usage_revision'";
        if (command.ExecuteScalar() is not null) return;
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        foreach (var (name, change) in new[]
        {
            ("file_added", "INSERT ON files"),
            ("file_replaced", "UPDATE OF diagnostics ON files"),
            ("live_added", "INSERT ON live_usage"),
            ("live_facts_added", "INSERT ON live_facts"),
            ("live_facts_changed", "UPDATE ON live_facts WHEN OLD.response_id IS NOT NEW.response_id OR OLD.cache_write_input IS NOT NEW.cache_write_input"),
            ("project_added", "INSERT ON live_projects"),
            ("project_changed", "UPDATE ON live_projects WHEN OLD.project IS NOT NEW.project")
        })
        {
            command.CommandText = $"CREATE TRIGGER IF NOT EXISTS usage_revision_{name} AFTER {change} BEGIN UPDATE metadata SET value=value+1 WHERE key='usage_revision'; END;";
            command.ExecuteNonQuery();
        }
        command.CommandText = "INSERT OR IGNORE INTO metadata(key,value) VALUES('usage_revision','0')";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    // A scheduled collector or the telemetry receiver can commit while the dashboard stays open.
    internal static long ReadCommittedRevision(string directory)
    {
        using var reader = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "usage.sqlite"), Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = 2, Pooling = false
        }.ToString());
        reader.Open();
        return ReadRevision(reader, null);
    }

    internal long ReadUsageRevision(SqliteTransaction? transaction = null) => ReadRevision(connection, transaction);

    private static long ReadRevision(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var version = connection.CreateCommand();
        version.Transaction = transaction;
        version.CommandText = "SELECT CAST(value AS INTEGER) FROM metadata WHERE key='usage_revision'";
        return (long)version.ExecuteScalar()!;
    }

    private void Migrate()
    {
        using (var version = connection.CreateCommand())
        {
            version.CommandText = "PRAGMA user_version";
            if ((long)version.ExecuteScalar()! == SchemaVersion) return;
        }
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        if ((long)command.ExecuteScalar()! == SchemaVersion) { transaction.Commit(); return; }
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS event_facts(event_id TEXT PRIMARY KEY,
              provider TEXT NOT NULL,chatgpt_account INTEGER,agent_kind TEXT NOT NULL,
              response_id TEXT,cache_write_input INTEGER,context_conflict INTEGER NOT NULL DEFAULT 0,
              context_inherited INTEGER NOT NULL DEFAULT 0,effort TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS facts_response ON event_facts(response_id);
            CREATE TABLE IF NOT EXISTS live_facts(event_id TEXT PRIMARY KEY,response_id TEXT,cache_write_input INTEGER);
            CREATE TABLE IF NOT EXISTS source_observations(path TEXT NOT NULL,event_id TEXT NOT NULL,
              revision TEXT NOT NULL,observed_at INTEGER NOT NULL,body TEXT NOT NULL,
              PRIMARY KEY(path,event_id,revision));
            CREATE TABLE IF NOT EXISTS source_gaps(path TEXT NOT NULL,event_id TEXT NOT NULL,
              detected_at INTEGER NOT NULL,PRIMARY KEY(path,event_id));
            CREATE TABLE IF NOT EXISTS event_conflicts(event_id TEXT PRIMARY KEY,detected_at INTEGER NOT NULL);
            INSERT OR IGNORE INTO event_facts(event_id,provider,chatgpt_account,agent_kind,context_inherited)
              SELECT e.id,COALESCE(c.provider,''),c.chatgpt_account,COALESCE(c.agent_kind,''),1
              FROM events e LEFT JOIN accounting_context c ON c.thread_id=e.thread_id;
            CREATE TABLE IF NOT EXISTS source_heads(path TEXT NOT NULL,event_id TEXT NOT NULL,revision TEXT NOT NULL,
              PRIMARY KEY(path,event_id),
              FOREIGN KEY(path,event_id) REFERENCES file_events(path,event_id) ON DELETE CASCADE,
              FOREIGN KEY(path,event_id,revision) REFERENCES source_observations(path,event_id,revision));
            CREATE INDEX IF NOT EXISTS source_heads_event ON source_heads(event_id);
            DELETE FROM history_checkpoints;
            """;
        command.ExecuteNonQuery();
        if (!ColumnExists(transaction, "event_facts", "effort"))
        {
            command.CommandText = "ALTER TABLE event_facts ADD COLUMN effort TEXT NOT NULL DEFAULT '';";
            command.ExecuteNonQuery();
        }
        command.CommandText = "PRAGMA user_version=4;";
        command.ExecuteNonQuery(); transaction.Commit();
    }

    private bool ColumnExists(SqliteTransaction transaction, string table, string column)
    {
        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = $"PRAGMA table_info({table});";
        using var reader = check.ExecuteReader();
        while (reader.Read())
            if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void Execute(string sql)
    { using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }

    public Dictionary<string, string> Fingerprints()
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT path,fingerprint FROM files";
        using var reader = command.ExecuteReader(); var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }

    public void ReplaceFile(string path, string fingerprint, ParsedHistory parsed, HistoryCheckpoint? checkpoint = null,
        bool incremental = false, string[]? supersededIds = null)
    {
        bool ownTransaction = batchTransaction is null;
        var transaction = batchTransaction ?? connection.BeginTransaction();
        try
        {
            ReplaceFileCore(transaction, path, fingerprint, parsed, checkpoint, incremental, supersededIds);
            if (ownTransaction) { transaction.Commit(); view = null; }
        }
        finally
        {
            if (ownTransaction) transaction.Dispose();
        }
    }

    private void ReplaceFileCore(SqliteTransaction transaction, string path, string fingerprint, ParsedHistory parsed,
        HistoryCheckpoint? checkpoint, bool incremental, string[]? supersededIds)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        List<string>? removed = null;
        if (!incremental)
        {
            using var prior = connection.CreateCommand();
            prior.Transaction = transaction;
            prior.CommandText = "SELECT event_id FROM file_events WHERE path=$path";
            prior.Parameters.AddWithValue("$path", path);
            using var reader = prior.ExecuteReader();
            if (reader.Read())
            {
                var incoming = new HashSet<string>(parsed.Entries.Length, StringComparer.Ordinal);
                foreach (var entry in parsed.Entries) incoming.Add(entry.Id);
                do
                {
                    string priorId = reader.GetString(0);
                    if (!incoming.Contains(priorId)) (removed ??= []).Add(priorId);
                } while (reader.Read());
            }
        }

        if (parsed.Entries.Length > 0)
        {
            using var insertEvent = connection.CreateCommand();
            insertEvent.Transaction = transaction;
            insertEvent.CommandText = "INSERT OR IGNORE INTO events VALUES($id,$thread,$parent,$agent,$at,$model,$project,$input,$cached,$output,$reasoning,$evidence)";
            AddEventParameters(insertEvent);
            insertEvent.Prepare();

            using var insertNew = connection.CreateCommand();
            insertNew.Transaction = transaction;
            insertNew.CommandText = """
                INSERT OR IGNORE INTO file_events VALUES($path,$id);
                INSERT OR IGNORE INTO source_observations VALUES($path,$id,$revision,$seen,$body);
                INSERT INTO source_heads VALUES($path,$id,$revision)
                  ON CONFLICT(path,event_id) DO UPDATE SET revision=excluded.revision WHERE revision<>excluded.revision;
                INSERT OR REPLACE INTO event_facts(event_id,provider,chatgpt_account,agent_kind,response_id,cache_write_input,context_conflict,context_inherited,effort)
                  VALUES($id,$provider,$account,$kind,$response,$write,0,0,$effort);
                INSERT INTO event_speed_turns(event_id,turn_id) SELECT $id,$turn WHERE $turn IS NOT NULL;
                """;
            insertNew.Parameters.Add("$path", SqliteType.Text).Value = path;
            insertNew.Parameters.Add("$id", SqliteType.Text);
            insertNew.Parameters.Add("$revision", SqliteType.Text);
            insertNew.Parameters.Add("$seen", SqliteType.Integer).Value = nowMs;
            insertNew.Parameters.Add("$body", SqliteType.Text);
            insertNew.Parameters.Add("$provider", SqliteType.Text);
            insertNew.Parameters.Add("$account", SqliteType.Integer);
            insertNew.Parameters.Add("$kind", SqliteType.Text);
            insertNew.Parameters.Add("$response", SqliteType.Text);
            insertNew.Parameters.Add("$write", SqliteType.Integer);
            insertNew.Parameters.Add("$effort", SqliteType.Text);
            insertNew.Parameters.Add("$turn", SqliteType.Text);
            insertNew.Prepare();

            SqliteCommand? updateExisting = null;
            SqliteCommand? sources = null;
            SqliteCommand? project = null;
            try
            {
                foreach (var e in parsed.Entries)
                {
                    BindEvent(insertEvent, e);
                    int inserted = insertEvent.ExecuteNonQuery();
                    string body = JsonSerializer.Serialize(SourceObservation.From(e), StoreJsonContext.Default.SourceObservation);
                    string revision = HashUtf8(body);

                    if (inserted == 1)
                    {
                        // Fast path: brand-new event in `events` has no other sources, no conflicts, and no gaps.
                        insertNew.Parameters["$id"].Value = e.Id;
                        insertNew.Parameters["$revision"].Value = revision;
                        insertNew.Parameters["$body"].Value = body;
                        insertNew.Parameters["$provider"].Value = e.Context.Provider;
                        insertNew.Parameters["$account"].Value = (object?)e.Context.ChatGptAccount ?? DBNull.Value;
                        insertNew.Parameters["$kind"].Value = e.Context.AgentKind;
                        insertNew.Parameters["$response"].Value = (object?)e.ResponseId ?? DBNull.Value;
                        insertNew.Parameters["$write"].Value = (object?)e.CacheWriteInput ?? DBNull.Value;
                        insertNew.Parameters["$effort"].Value = e.Effort ?? "";
                        insertNew.Parameters["$turn"].Value = (object?)e.TurnId ?? DBNull.Value;
                        insertNew.ExecuteNonQuery();
                    }
                    else
                    {
                        if (updateExisting is null)
                        {
                            updateExisting = connection.CreateCommand();
                            updateExisting.Transaction = transaction;
                            updateExisting.CommandText = """
                                INSERT OR IGNORE INTO file_events VALUES($path,$id);
                                INSERT OR IGNORE INTO source_observations VALUES($path,$id,$revision,$seen,$body);
                                INSERT INTO source_heads VALUES($path,$id,$revision)
                                  ON CONFLICT(path,event_id) DO UPDATE SET revision=excluded.revision WHERE revision<>excluded.revision;
                                DELETE FROM source_gaps WHERE path=$path AND event_id=$id;
                                """;
                            updateExisting.Parameters.Add("$path", SqliteType.Text).Value = path;
                            updateExisting.Parameters.Add("$id", SqliteType.Text);
                            updateExisting.Parameters.Add("$revision", SqliteType.Text);
                            updateExisting.Parameters.Add("$seen", SqliteType.Integer).Value = nowMs;
                            updateExisting.Parameters.Add("$body", SqliteType.Text);
                            updateExisting.Prepare();
                            sources = SourceHeads(transaction);
                            project = EventProjection(transaction);
                        }
                        updateExisting.Parameters["$id"].Value = e.Id;
                        updateExisting.Parameters["$revision"].Value = revision;
                        updateExisting.Parameters["$body"].Value = body;
                        updateExisting.ExecuteNonQuery();
                        ProjectEvent(e.Id, e, sources!, project!);
                    }
                }
            }
            finally
            {
                updateExisting?.Dispose();
                sources?.Dispose();
                project?.Dispose();
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO files VALUES($path,$fingerprint,$diagnostics) ON CONFLICT(path) DO UPDATE SET fingerprint=excluded.fingerprint,diagnostics=excluded.diagnostics";
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        command.Parameters.AddWithValue("$diagnostics", JsonSerializer.Serialize(parsed.Diagnostics, StoreJsonContext.Default.ParseDiagnostics));
        command.ExecuteNonQuery();
        SaveCreditSnapshots(transaction, path, incremental, parsed.CreditSnapshots);
        SaveQuotaObservations(transaction, path, incremental, parsed.QuotaObservations);
        SaveWorkBuddyCredits(transaction, path, incremental, parsed.WorkBuddyCredits);

        if (removed is { Count: > 0 })
        {
            // A missing observation in a truncated/replaced file is not evidence that usage never happened.
            command.Parameters.Clear();
            command.CommandText = "INSERT OR IGNORE INTO source_gaps VALUES($path,$id,$at)";
            command.Parameters.AddWithValue("$path", path);
            command.Parameters.Add("$id", SqliteType.Text);
            command.Parameters.AddWithValue("$at", nowMs);
            command.Prepare();
            foreach (string id in removed) { command.Parameters["$id"].Value = id; command.ExecuteNonQuery(); }
        }

        if (supersededIds is { Length: > 0 })
        {
            // Only an explicit reducer decision may supersede an old legacy identity. Observations stay auditable.
            command.Parameters.Clear();
            command.CommandText = """
                DELETE FROM file_events WHERE path=$path AND event_id=$id;
                DELETE FROM source_gaps WHERE path=$path AND event_id=$id;
                DELETE FROM events WHERE id=$id AND NOT EXISTS(SELECT 1 FROM file_events WHERE event_id=$id);
                DELETE FROM event_facts WHERE event_id=$id AND NOT EXISTS(SELECT 1 FROM events WHERE id=$id);
                DELETE FROM event_conflicts WHERE event_id=$id AND NOT EXISTS(SELECT 1 FROM events WHERE id=$id);
                """;
            command.Parameters.AddWithValue("$path", path);
            command.Parameters.Add("$id", SqliteType.Text);
            using var sources = SourceHeads(transaction);
            using var project = EventProjection(transaction);
            foreach (string id in supersededIds)
            {
                command.Parameters["$id"].Value = id; command.ExecuteNonQuery();
                ProjectEvent(id, null, sources, project);
            }
        }

        command.Parameters.Clear();
        command.CommandText = checkpoint is null ? "DELETE FROM history_checkpoints WHERE path=$path"
            : "INSERT INTO history_checkpoints VALUES($path,$projection) ON CONFLICT(path) DO UPDATE SET projection=excluded.projection";
        command.Parameters.AddWithValue("$path", path);
        if (checkpoint is not null) command.Parameters.AddWithValue("$projection", JsonSerializer.Serialize(checkpoint, StoreJsonContext.Default.HistoryCheckpoint));
        command.ExecuteNonQuery();
    }

    private static string HashUtf8(string value)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
        byte[]? rented = maxBytes > 2048 ? System.Buffers.ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        try
        {
            Span<byte> buf = rented is not null ? rented : stackalloc byte[maxBytes];
            int len = Encoding.UTF8.GetBytes(value, buf);
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(buf[..len], hash);
            return Convert.ToHexString(hash);
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void AddEventParameters(SqliteCommand command)
    {
        command.Parameters.Add("$id", SqliteType.Text);
        command.Parameters.Add("$thread", SqliteType.Text);
        command.Parameters.Add("$parent", SqliteType.Text);
        command.Parameters.Add("$agent", SqliteType.Text);
        command.Parameters.Add("$at", SqliteType.Integer);
        command.Parameters.Add("$model", SqliteType.Text);
        command.Parameters.Add("$project", SqliteType.Text);
        command.Parameters.Add("$input", SqliteType.Integer);
        command.Parameters.Add("$cached", SqliteType.Integer);
        command.Parameters.Add("$output", SqliteType.Integer);
        command.Parameters.Add("$reasoning", SqliteType.Integer);
        command.Parameters.Add("$evidence", SqliteType.Text);
    }

    private static void BindEvent(SqliteCommand command, UsageEntry entry)
    {
        var p = command.Parameters;
        p[0].Value = entry.Id;
        p[1].Value = entry.ThreadId;
        p[2].Value = (object?)entry.ParentId ?? DBNull.Value;
        p[3].Value = entry.Agent;
        p[4].Value = (object?)entry.At ?? DBNull.Value;
        p[5].Value = entry.Model;
        p[6].Value = entry.Project;
        p[7].Value = (object?)entry.Input ?? DBNull.Value;
        p[8].Value = (object?)entry.Cached ?? DBNull.Value;
        p[9].Value = (object?)entry.Output ?? DBNull.Value;
        p[10].Value = (object?)entry.Reasoning ?? DBNull.Value;
        p[11].Value = entry.Evidence;
    }

    private SqliteCommand SourceHeads(SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT o.body
            FROM file_events f
            LEFT JOIN source_heads h ON h.path=f.path AND h.event_id=f.event_id
            LEFT JOIN source_observations o ON o.path=h.path AND o.event_id=h.event_id AND o.revision=h.revision
            WHERE f.event_id=$id ORDER BY f.path COLLATE BINARY;
            """;
        command.Parameters.Add("$id", SqliteType.Text);
        command.Prepare();
        return command;
    }

    private SqliteCommand EventProjection(SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE events SET thread_id=$thread,parent_id=$parent,agent=$agent,at_ms=$at,model=$model,
              project=$project,input=$input,cached=$cached,output=$output,reasoning=$reasoning,evidence=$evidence
              WHERE id=$id AND $complete=1 AND
              (thread_id,parent_id,agent,at_ms,model,project,input,cached,output,reasoning,evidence)
                IS NOT ($thread,$parent,$agent,$at,$model,$project,$input,$cached,$output,$reasoning,$evidence);
            INSERT INTO event_facts(event_id,provider,chatgpt_account,agent_kind,response_id,cache_write_input,context_conflict,context_inherited,effort)
              SELECT $id,$provider,$account,$kind,$response,$write,$identityConflict,0,$effort WHERE $complete=1
              ON CONFLICT(event_id) DO UPDATE SET provider=excluded.provider,chatgpt_account=excluded.chatgpt_account,
                agent_kind=excluded.agent_kind,response_id=excluded.response_id,cache_write_input=excluded.cache_write_input,
                context_conflict=excluded.context_conflict,context_inherited=0,effort=excluded.effort
              WHERE (provider,chatgpt_account,agent_kind,response_id,cache_write_input,context_conflict,context_inherited,effort)
                IS NOT ($provider,$account,$kind,$response,$write,$identityConflict,0,$effort);
            INSERT INTO event_speed_turns(event_id,turn_id) SELECT $id,$turn WHERE $complete=1 AND $turn IS NOT NULL
              ON CONFLICT(event_id) DO UPDATE SET turn_id=excluded.turn_id WHERE turn_id<>excluded.turn_id;
            DELETE FROM event_conflicts WHERE event_id=$id AND $complete=1 AND $usageConflict=0;
            INSERT OR IGNORE INTO event_conflicts
              SELECT id,CAST(strftime('%s','now') AS INTEGER)*1000 FROM events WHERE id=$id AND
                ($usageConflict=1 OR ($complete=0 AND
                  (input,cached,output,reasoning,model) IS NOT ($input,$cached,$output,$reasoning,$model)));
            """;
        AddEventParameters(command);
        command.Parameters.Add("$provider", SqliteType.Text);
        command.Parameters.Add("$account", SqliteType.Integer);
        command.Parameters.Add("$kind", SqliteType.Text);
        command.Parameters.Add("$response", SqliteType.Text);
        command.Parameters.Add("$write", SqliteType.Integer);
        command.Parameters.Add("$identityConflict", SqliteType.Integer);
        command.Parameters.Add("$usageConflict", SqliteType.Integer);
        command.Parameters.Add("$complete", SqliteType.Integer);
        command.Parameters.Add("$effort", SqliteType.Text);
        command.Parameters.Add("$turn", SqliteType.Text);
        command.Prepare();
        return command;
    }

    private static (long?, long?, long?, long?) Quantities(UsageEntry e) => (e.Input, e.Cached, e.Output, e.Reasoning);

    private static void ProjectEvent(string id, UsageEntry? incoming, SqliteCommand sources, SqliteCommand project)
    {
        sources.Parameters[0].Value = id;
        UsageEntry? winner;
        bool complete = true, usageConflict = false, identityConflict = false;
        using (var reader = sources.ExecuteReader())
        {
            if (!reader.Read()) return;
            bool firstIsNull = reader.IsDBNull(0);
            string? firstBody = firstIsNull ? null : reader.GetString(0);
            bool hasMore = reader.Read();
            if (!hasMore && incoming is not null)
            {
                winner = incoming;
            }
            else
            {
                var heads = new List<UsageEntry>();
                if (firstIsNull) complete = false;
                else heads.Add(JsonSerializer.Deserialize(firstBody!, StoreJsonContext.Default.SourceObservation)!.ToEntry());
                while (hasMore)
                {
                    // A schema-2 source without a current head may no longer be available.
                    if (reader.IsDBNull(0)) complete = false;
                    else heads.Add(JsonSerializer.Deserialize(reader.GetString(0), StoreJsonContext.Default.SourceObservation)!.ToEntry());
                    hasMore = reader.Read();
                }
                if (heads.Count == 0) return;
                bool quantitiesDiffer = heads.Any(e => Quantities(e) != Quantities(heads[0]));
                // Revisions carry explicit evidence. Otherwise repeated equal counts use first completion;
                // conflicting counts use the newer candidate. SQL returns paths in stable order for ties.
                winner = heads.OrderByDescending(e => e.Evidence == UsageEntry.RevisedEvidence)
                    .ThenBy(e => e.At is null)
                    .ThenByDescending(e => quantitiesDiffer ? e.At : null)
                    .ThenBy(e => e.At).First();
                usageConflict = heads.Any(e => Quantities(e) != Quantities(winner) || e.Model != winner.Model);
                bool? account = heads.Select(e => e.Context.ChatGptAccount).FirstOrDefault(v => v.HasValue);
                identityConflict = heads.Any(e => e.Context.ChatGptAccount is bool value && value != account);
                var provider = winner.Context.Provider.Length > 0 ? winner.Context.Provider
                    : heads.Select(e => e.Context.Provider).FirstOrDefault(v => v.Length > 0) ?? "";
                string? turnId = null;
                foreach (var head in heads) turnId = Core.Measurements.MergeAccountingTurn(turnId, head.TurnId);
                winner = winner with { Context = winner.Context with { Provider = provider, ChatGptAccount = account }, TurnId = turnId };
            }
        }
        BindEvent(project, winner);
        project.Parameters["$provider"].Value = winner.Context.Provider;
        project.Parameters["$account"].Value = (object?)winner.Context.ChatGptAccount ?? DBNull.Value;
        project.Parameters["$kind"].Value = winner.Context.AgentKind;
        project.Parameters["$response"].Value = (object?)winner.ResponseId ?? DBNull.Value;
        project.Parameters["$write"].Value = (object?)winner.CacheWriteInput ?? DBNull.Value;
        project.Parameters["$identityConflict"].Value = identityConflict;
        project.Parameters["$usageConflict"].Value = usageConflict;
        project.Parameters["$complete"].Value = complete;
        project.Parameters["$effort"].Value = winner.Effort ?? "";
        project.Parameters["$turn"].Value = (object?)winner.TurnId ?? DBNull.Value;
        project.ExecuteNonQuery();
    }

    internal bool HasIndexedResponse(string path, string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = batchTransaction;
        command.CommandText = "SELECT 1 FROM file_events WHERE path=$path AND event_id=$id";
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$id", eventId);
        return command.ExecuteScalar() is not null;
    }

    public HistoryCheckpoint? Checkpoint(string path)
    {
        using var command = connection.CreateCommand();
        command.Transaction = batchTransaction;
        command.CommandText = "SELECT projection FROM history_checkpoints WHERE path=$path";
        command.Parameters.AddWithValue("$path", path);
        try { return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize(json, StoreJsonContext.Default.HistoryCheckpoint) : null; }
        catch (JsonException) { return null; } // A disposable cache must never prevent recovery from source.
    }

    public void UpdateFingerprints(Dictionary<string, string> values)
    {
        if (values.Count == 0) return;
        using var transaction = connection.BeginTransaction(); using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "UPDATE files SET fingerprint=$fingerprint WHERE path=$path";
        command.Parameters.Add("$fingerprint", SqliteType.Text); command.Parameters.Add("$path", SqliteType.Text); command.Prepare();
        foreach (var item in values) { command.Parameters[0].Value = item.Value; command.Parameters[1].Value = item.Key; command.ExecuteNonQuery(); }
        transaction.Commit();
    }

    public string? Metadata(string key)
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT value FROM metadata WHERE key=$key";
        command.Parameters.AddWithValue("$key", key); return command.ExecuteScalar() as string;
    }

    public void SetMetadata(string key, string value)
    {
        using var command = connection.CreateCommand(); command.CommandText = "INSERT INTO metadata VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        command.Parameters.AddWithValue("$key", key); command.Parameters.AddWithValue("$value", value); command.ExecuteNonQuery();
    }

    private UsageEntry[]? view;
    private RealtimeObservation[] pendingRealtime = [];
    private SourceReconciliation reconciliation = new(0, 0, 0, 0, 0);
    private long viewRevision = -1;

    public int CountAll() => Count("SELECT COUNT(*) FROM live_usage") == 0
        ? Count("SELECT COUNT(*) FROM events") : ReadSnapshot().Records.Length;

    public SourceReconciliation Reconciliation()
    {
        if (Count("SELECT COUNT(*) FROM live_usage") == 0) return new(0, 0, 0, 0, 0);
        EnsureView(); return reconciliation;
    }

    public RealtimeObservation[] ReadPendingRealtime() { EnsureView(); return pendingRealtime.ToArray(); }

    internal (UsageEntry[] Records, RealtimeObservation[] Pending, SourceReconciliation Sources, long Revision) ReadSnapshot()
    {
        EnsureView();
        return (view!, pendingRealtime, reconciliation, viewRevision);
    }

    public int RetainedSourceRecords => Count("SELECT COUNT(DISTINCT event_id) FROM source_gaps");
    public int ContextConflicts => Count("SELECT COUNT(*) FROM event_facts WHERE context_conflict=1");
    public int UsageConflicts => Count("SELECT COUNT(*) FROM event_conflicts c JOIN events e ON e.id=c.event_id");

    private int Count(string sql)
    { using var command = connection.CreateCommand(); command.CommandText = sql; return checked((int)(long)command.ExecuteScalar()!); }

    public UsageEntry[] ReadAll() { EnsureView(); return view!.ToArray(); }

    // A missing log row is never sent here. An explicit unknown or two different tiers for the
    // same turn permanently disables attribution, including when the debug log rotates.
    public int ApplySpeedEvidence(IEnumerable<TurnSpeedEvidence> evidence, CancellationToken token = default)
    {
        using var rows = evidence.GetEnumerator();
        if (!rows.MoveNext()) return 0;
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO turn_speed_evidence(thread_id,turn_id,requested_speed) VALUES($thread,$turn,$speed)
            ON CONFLICT(thread_id,turn_id) DO UPDATE SET requested_speed=0
              WHERE requested_speed<>0 AND requested_speed<>excluded.requested_speed;
            """;
        command.Parameters.Add("$thread", SqliteType.Text);
        command.Parameters.Add("$turn", SqliteType.Text);
        command.Parameters.Add("$speed", SqliteType.Integer);
        command.Prepare();
        int changed = 0;
        do
        {
            token.ThrowIfCancellationRequested();
            var row = rows.Current;
            if (string.IsNullOrWhiteSpace(row.ThreadId) || string.IsNullOrWhiteSpace(row.TurnId)) continue;
            command.Parameters[0].Value = row.ThreadId;
            command.Parameters[1].Value = row.TurnId;
            command.Parameters[2].Value = (int)row.Speed;
            changed += command.ExecuteNonQuery();
        } while (rows.MoveNext());
        if (changed > 0)
        {
            command.CommandText = "UPDATE metadata SET value=value+1 WHERE key='usage_revision'";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return changed;
    }

    private void EnsureView()
    {
        using var transaction = connection.BeginTransaction(deferred: true);
        long revision = ReadUsageRevision(transaction);
        if (view is not null && viewRevision == revision) { transaction.Commit(); return; }
        // Deduplicate high-repetition strings (model, agent, project, thread, evidence, provider) per load.
        var pool = new Dictionary<string, string>(256, StringComparer.Ordinal);
        string Intern(string value)
        {
            if (value.Length == 0) return "";
            if (pool.TryGetValue(value, out string? existing)) return existing;
            pool.Add(value, value);
            return value;
        }

        var logs = new List<UsageEntry>(1024);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            // Sequential table scan avoids 65k+ random index-to-table seeks; UsageReconciliation sorts deterministically in memory.
            command.CommandText = """
                SELECT e.id,e.thread_id,e.parent_id,e.agent,e.at_ms,e.model,e.project,e.input,e.cached,e.output,e.reasoning,e.evidence,
                  f.provider,f.chatgpt_account,f.agent_kind,f.response_id,f.cache_write_input,
                  COALESCE(f.context_conflict,0),COALESCE(f.context_inherited,0),CASE WHEN c.event_id IS NULL THEN 0 ELSE 1 END,
                  COALESCE(f.effort,''),NULLIF(b.turn_id,''),COALESCE(t.requested_speed,0)
                FROM events e LEFT JOIN event_facts f ON f.event_id=e.id LEFT JOIN event_conflicts c ON c.event_id=e.id
                LEFT JOIN event_speed_turns b ON b.event_id=e.id
                LEFT JOIN turn_speed_evidence t ON t.thread_id=e.thread_id AND t.turn_id=b.turn_id;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                bool conflict = reader.GetBoolean(17);
                string? parentId = reader.IsDBNull(2) ? null : Intern(reader.GetString(2));
                string provider = reader.IsDBNull(12) ? "" : Intern(reader.GetString(12));
                bool? account = conflict || reader.IsDBNull(13) ? null : reader.GetBoolean(13);
                string agentKind = reader.IsDBNull(14) ? "" : Intern(reader.GetString(14));
                string effort = reader.IsDBNull(20) ? "" : Intern(reader.GetString(20));
                logs.Add(new(
                    reader.GetString(0),
                    Intern(reader.GetString(1)),
                    parentId,
                    Intern(reader.GetString(3)),
                    reader.IsDBNull(4) ? null : reader.GetInt64(4),
                    Intern(reader.GetString(5)),
                    Intern(reader.GetString(6)),
                    reader.IsDBNull(7) ? null : reader.GetInt64(7),
                    reader.IsDBNull(8) ? null : reader.GetInt64(8),
                    reader.IsDBNull(9) ? null : reader.GetInt64(9),
                    reader.IsDBNull(10) ? null : reader.GetInt64(10),
                    Intern(reader.GetString(11)))
                {
                    Context = new(provider, account, agentKind),
                    ResponseId = reader.IsDBNull(15) ? null : reader.GetString(15),
                    CacheWriteInput = reader.IsDBNull(16) ? null : reader.GetInt64(16),
                    ContextConflict = conflict,
                    ContextInferred = reader.GetBoolean(18),
                    UsageConflict = reader.GetBoolean(19),
                    Effort = effort,
                    TurnId = reader.IsDBNull(21) ? null : Intern(reader.GetString(21)),
                    RequestedSpeed = (RequestedSpeed)reader.GetInt32(22)
                });
            }
        }

        var live = new List<UsageEntry>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT l.id,l.thread_id,l.at_ms,l.model,l.input,l.cached,l.output,l.reasoning,l.auth_mode,
                  COALESCE(p.project,''),f.response_id,f.cache_write_input
                FROM live_usage l
                LEFT JOIN live_projects p ON p.thread_id=l.thread_id LEFT JOIN live_facts f ON f.event_id=l.id;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                string model = Intern(reader.GetString(3)), auth = Intern(reader.GetString(8));
                live.Add(new(
                    reader.GetString(0),
                    Intern(reader.GetString(1)),
                    null,
                    model == "codex-auto-review" ? "自动审查" : "实时补采",
                    reader.GetInt64(2),
                    model,
                    Intern(reader.GetString(9)),
                    reader.IsDBNull(4) ? null : reader.GetInt64(4),
                    reader.IsDBNull(5) ? null : reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    reader.IsDBNull(7) ? null : reader.GetInt64(7),
                    "实时用量 · OTel")
                {
                    Source = UsageSource.Realtime,
                    PaymentChannel = auth switch { "chatgpt" => PaymentChannel.ChatGpt, "api" => PaymentChannel.ApiKey, _ => PaymentChannel.Unknown },
                    ContextConflict = auth == "conflict",
                    Context = new(
                        auth == "chatgpt" ? "chatgpt" : auth == "api" ? "openai" : "",
                        auth == "chatgpt" ? true : auth == "api" ? false : null,
                        model == "codex-auto-review" ? "guardian" : ""),
                    ResponseId = reader.IsDBNull(10) ? null : reader.GetString(10),
                    CacheWriteInput = reader.IsDBNull(11) ? null : reader.GetInt64(11)
                });
            }
        }
        transaction.Commit();
        var result = UsageReconciliation.Build(logs, live);
        view = result.Entries; pendingRealtime = result.Pending; reconciliation = result.Summary; viewRevision = revision;
    }

    public int AppendRealtime(IEnumerable<RealtimeUsage> entries)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "INSERT OR IGNORE INTO live_usage VALUES($id,$thread,$at,$model,$input,$cached,$output,$reasoning,$auth)";
        foreach (string key in new[] { "$id", "$thread", "$at", "$model", "$input", "$cached", "$output", "$reasoning", "$auth" }) command.Parameters.Add(new SqliteParameter(key, key is "$at" or "$input" or "$cached" or "$output" or "$reasoning" ? SqliteType.Integer : SqliteType.Text));
        command.Prepare(); int inserted = 0;
        // Retries use the same event ID. Keep stronger auth evidence, and keep disagreements unknown on replay.
        using var auth = connection.CreateCommand(); auth.Transaction = transaction;
        auth.CommandText = """
            UPDATE live_usage SET auth_mode=CASE WHEN auth_mode='unknown' THEN $auth ELSE 'conflict' END
            WHERE id=$id AND $auth IN ('api','chatgpt') AND auth_mode<>$auth AND auth_mode<>'conflict'
            """;
        auth.Parameters.Add("$id", SqliteType.Text); auth.Parameters.Add("$auth", SqliteType.Text); auth.Prepare();
        bool authChanged = false;
        using var project = connection.CreateCommand(); project.Transaction = transaction;
        project.CommandText = "INSERT INTO live_projects(thread_id,project,user_assigned) VALUES($thread,$project,0) ON CONFLICT(thread_id) DO UPDATE SET project=excluded.project WHERE live_projects.user_assigned=0";
        project.Parameters.Add("$thread", SqliteType.Text); project.Parameters.Add("$project", SqliteType.Text); project.Prepare();
        using var facts = connection.CreateCommand(); facts.Transaction = transaction;
        facts.CommandText = "INSERT INTO live_facts VALUES($id,$response,$write) ON CONFLICT(event_id) DO UPDATE SET response_id=COALESCE(excluded.response_id,live_facts.response_id),cache_write_input=COALESCE(excluded.cache_write_input,live_facts.cache_write_input)";
        facts.Parameters.Add("$id", SqliteType.Text); facts.Parameters.Add("$response", SqliteType.Text); facts.Parameters.Add("$write", SqliteType.Integer); facts.Prepare();
        using var legacy = connection.CreateCommand(); legacy.Transaction = transaction;
        legacy.CommandText = "SELECT event_id FROM live_facts WHERE event_id=$legacy AND response_id=$response";
        legacy.Parameters.Add("$legacy", SqliteType.Text); legacy.Parameters.Add("$response", SqliteType.Text); legacy.Prepare();
        foreach (var e in entries)
        {
            string id = e.Id;
            if (e.LegacyId is string oldId && e.ResponseId is string response)
            {
                legacy.Parameters[0].Value = oldId; legacy.Parameters[1].Value = response;
                if (legacy.ExecuteScalar() is string stored) id = stored;
            }
            object?[] values = [id, e.ThreadId, e.At, e.Model, e.Input, e.Cached, e.Output, e.Reasoning, e.AuthMode];
            for (int i = 0; i < values.Length; i++) command.Parameters[i].Value = values[i] ?? DBNull.Value;
            if (command.ExecuteNonQuery() == 1) inserted++;
            else
            {
                auth.Parameters[0].Value = id; auth.Parameters[1].Value = e.AuthMode;
                authChanged |= auth.ExecuteNonQuery() != 0;
            }
            facts.Parameters[0].Value = id; facts.Parameters[1].Value = (object?)e.ResponseId ?? DBNull.Value;
            facts.Parameters[2].Value = (object?)e.CacheWriteInput ?? DBNull.Value; facts.ExecuteNonQuery();
            if (e.Project.Length > 0) { project.Parameters[0].Value = e.ThreadId; project.Parameters[1].Value = e.Project; project.ExecuteNonQuery(); }
        }
        if (authChanged)
        {
            using var revision = connection.CreateCommand(); revision.Transaction = transaction;
            revision.CommandText = "UPDATE metadata SET value=value+1 WHERE key='usage_revision'";
            revision.ExecuteNonQuery();
        }
        transaction.Commit(); view = null; return inserted;
    }

    public void AssignRealtimeProject(string threadId, string project)
    {
        if (threadId.Length is 0 or > 160 || project.Length > 2048) throw new ArgumentException("Invalid realtime project metadata.");
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO live_projects VALUES($thread,$project,1) ON CONFLICT(thread_id) DO UPDATE SET project=excluded.project,user_assigned=1";
        command.Parameters.AddWithValue("$thread", threadId); command.Parameters.AddWithValue("$project", project); command.ExecuteNonQuery(); view = null;
    }

    public ParseDiagnostics[] Diagnostics()
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT diagnostics FROM files";
        using var reader = command.ExecuteReader(); var rows = new List<ParseDiagnostics>();
        while (reader.Read()) rows.Add(JsonSerializer.Deserialize(reader.GetString(0), StoreJsonContext.Default.ParseDiagnostics) ?? new());
        return rows.ToArray();
    }

    public void SaveReport(ScanReport report)
    {
        using var command = connection.CreateCommand(); command.CommandText = "INSERT INTO metadata VALUES('report',$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        command.Parameters.AddWithValue("$v", JsonSerializer.Serialize(report, StoreJsonContext.Default.ScanReport)); command.ExecuteNonQuery();
    }

    public ScanReport? LastReport()
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT value FROM metadata WHERE key='report'";
        return command.ExecuteScalar() is string text ? JsonSerializer.Deserialize(text, StoreJsonContext.Default.ScanReport) : null;
    }

    public void Dispose()
    {
        RollbackBatch();
        connection.Dispose();
    }
}
