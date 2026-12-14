using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

namespace CodexTokenMonitor.Core;

public sealed record AntigravitySummary(string ConversationId, string Title, string ProjectPath,
    string? ParentId, string AgentName, int NestingDepth, DateTime LastModifiedUtc);

public sealed record AntigravitySessionData(string ConversationId, Sample[] Samples, UsageEntry[] Entries,
    string Stage, double? LastEvent, string? LatestModel, string? ProjectPath, double? StageSince = null);

internal enum AntigravitySummariesStatus
{
    Loaded,
    FileMissing,
    Failed
}

internal sealed record AntigravitySummariesResult(
    AntigravitySummariesStatus Status,
    Dictionary<string, AntigravitySummary>? Summaries,
    string? FailureKind = null,
    string? FailureMessage = null,
    string? SourcePath = null)
{
    public bool Succeeded => Status != AntigravitySummariesStatus.Failed;
}

// Strictly read-only reader for Antigravity local SQLite stores (conversation_summaries.db and conversations/*.db).
public static class AntigravityDbReader
{
    public const string ProviderName = "antigravity";
    private const int PlannerResponseStepType = 15;
    private const int RunningStepStatus = 2;

    public static Dictionary<string, AntigravitySummary> ReadSummaries(string antigravityHome, CancellationToken token = default)
        => TryReadSummaries(antigravityHome, token) ?? new(StringComparer.OrdinalIgnoreCase);

    internal static Dictionary<string, AntigravitySummary>? TryReadSummaries(string antigravityHome, CancellationToken token)
        => ReadSummariesDetailed(antigravityHome, token).Summaries;

    internal static AntigravitySummariesResult ReadSummariesDetailed(string antigravityHome, CancellationToken token = default)
    {
        var result = new Dictionary<string, AntigravitySummary>(StringComparer.OrdinalIgnoreCase);
        string dbPath = Path.Combine(antigravityHome, "conversation_summaries.db");
        if (!File.Exists(dbPath)) return new(AntigravitySummariesStatus.FileMissing, result, SourcePath: dbPath);
        try
        {
            using var connection = OpenReadOnly(dbPath);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT conversation_id, title, workspace_uris, parent_conversation_id, agent_name, nesting_depth, last_modified_time
                    FROM conversation_summaries;
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    string id = reader.IsDBNull(0) ? "" : reader.GetString(0).Trim();
                    if (id.Length == 0) continue;
                    string title = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim();
                    string workspaceJson = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    string? parent = reader.IsDBNull(3) ? null : reader.GetString(3).Trim();
                    if (string.IsNullOrEmpty(parent)) parent = null;
                    string agentName = reader.IsDBNull(4) ? "" : reader.GetString(4).Trim();
                    int depth = reader.IsDBNull(5) ? 0 : reader.GetInt32(5);
                    DateTime modified = DateTime.MinValue;
                    if (!reader.IsDBNull(6) && DateTimeOffset.TryParse(reader.GetValue(6).ToString(), out var dto))
                        modified = dto.UtcDateTime;
                    string project = AntigravityPaths.DecodeWorkspaceUris(workspaceJson);
                    result[id] = new(id, title, project, parent, agentName, depth, modified);
                }
            }

            // Fill missing parent links from conversation_parents if present.
            try
            {
                using var parentCmd = connection.CreateCommand();
                parentCmd.CommandText = "SELECT conversation_id, parent_id FROM conversation_parents;";
                using var pReader = parentCmd.ExecuteReader();
                while (pReader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    string id = pReader.IsDBNull(0) ? "" : pReader.GetString(0).Trim();
                    string parent = pReader.IsDBNull(1) ? "" : pReader.GetString(1).Trim();
                    if (id.Length == 0 || parent.Length == 0) continue;
                    if (result.TryGetValue(id, out var existing) && existing.ParentId is null)
                        result[id] = existing with { ParentId = parent };
                }
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 1) { } // Older schemas omit this table.
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return new(AntigravitySummariesStatus.Failed, null, ex.GetType().Name, ex.Message, dbPath);
        }
        return new(AntigravitySummariesStatus.Loaded, result, SourcePath: dbPath);
    }

    public static (long Length, long WriteTicks) WalAwareStamp(string dbPath)
    {
        var db = new FileInfo(dbPath);
        long length = db.Exists ? db.Length : 0;
        long ticks = db.Exists ? db.LastWriteTimeUtc.Ticks : 0;
        var wal = new FileInfo(dbPath + "-wal");
        try
        {
            if (wal.Exists)
            {
                length += wal.Length;
                ticks = Math.Max(ticks, wal.LastWriteTimeUtc.Ticks);
            }
        }
        catch (FileNotFoundException) { } // SQLite can checkpoint and remove the WAL between reads.
        return (length, ticks);
    }

    public static AntigravitySessionData ReadConversation(string dbPath, AntigravitySummary? summary = null, CancellationToken token = default)
    {
        string conversationId = summary?.ConversationId ?? Path.GetFileNameWithoutExtension(dbPath);
        string project = summary?.ProjectPath ?? "";
        string? parentId = summary?.ParentId;
        string agentKind = summary?.AgentName ?? "";
        string agentRole = parentId is { Length: > 0 } ? "子智能体" : "主会话";
        var context = new UsageContext(ProviderName, null, agentKind);

        using var connection = OpenReadOnly(dbPath);
        using var snapshot = connection.BeginTransaction(deferred: true);
        var stepTimes = new Dictionary<int, (double? CreatedMs, double? FirstTokenMs, double? CompletedMs, string? ResponseId)>();
        var responseTimes = new Dictionary<string, (double? CreatedMs, double? FirstTokenMs, double? CompletedMs)>(StringComparer.Ordinal);
        double? lastEvent = null;
        double? stageSince = null;
        string stage = "idle";
        int latestStepIdx = -1;
        int latestStepType = 0;
        int latestStepStatus = 0;
        double? latestStepStartMs = null;

        using (var stepCmd = connection.CreateCommand())
        {
            stepCmd.Transaction = snapshot;
            stepCmd.CommandText = "SELECT idx, step_type, status, metadata FROM steps ORDER BY idx;";
            using var reader = stepCmd.ExecuteReader();
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                int idx = reader.GetInt32(0);
                int stepType = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                int status = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
                if (idx > latestStepIdx)
                {
                    latestStepIdx = idx;
                    latestStepType = stepType;
                    latestStepStatus = status;
                    latestStepStartMs = null;
                }
                if (reader.IsDBNull(3)) continue;
                if (reader.GetValue(3) is not byte[] { Length: > 0 } metaBytes) continue;
                var mf = ProtobufWire.Parse(metaBytes);
                double? createdMs = ProtobufWire.ReadTimestampMs(ProtobufWire.GetBytes(mf, 1));
                double? firstTokenMs = ProtobufWire.ReadTimestampMs(ProtobufWire.GetBytes(mf, 6));
                double? completedMs = ProtobufWire.ReadTimestampMs(ProtobufWire.GetBytes(mf, 7))
                    ?? ProtobufWire.ReadTimestampMs(ProtobufWire.GetBytes(mf, 8))
                    ?? ProtobufWire.ReadTimestampMs(ProtobufWire.GetBytes(mf, 32));
                if (idx == latestStepIdx)
                    latestStepStartMs = createdMs ?? firstTokenMs ?? completedMs;
                string? responseId = ProtobufWire.GetString(mf, 35);
                if (string.IsNullOrWhiteSpace(responseId))
                {
                    var uBytes = ProtobufWire.GetBytes(mf, 9);
                    if (uBytes is not null)
                        responseId = ProtobufWire.GetString(ProtobufWire.Parse(uBytes.Value), 7);
                }
                stepTimes[idx] = (createdMs, firstTokenMs, completedMs, responseId);
                if (!string.IsNullOrWhiteSpace(responseId) && (createdMs ?? firstTokenMs ?? completedMs) is not null)
                    responseTimes[responseId] = (createdMs, firstTokenMs, completedMs);
                double? stepAt = completedMs ?? firstTokenMs ?? createdMs;
                if (stepAt is double t) lastEvent = Math.Max(lastEvent ?? t, t);
            }
        }

        if (latestStepIdx >= 0 && latestStepStatus == RunningStepStatus)
        {
            stage = latestStepType == PlannerResponseStepType ? "generating" : "tools";
            stageSince = latestStepStartMs ?? lastEvent;
        }

        var responses = new Dictionary<string, (int Index, Sample Sample, UsageEntry Entry)>(StringComparer.Ordinal);
        string? latestModel = null;

        using (var genCmd = connection.CreateCommand())
        {
            genCmd.Transaction = snapshot;
            genCmd.CommandText = "SELECT idx, data FROM gen_metadata ORDER BY idx;";
            using var reader = genCmd.ExecuteReader();
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                int genIdx = reader.GetInt32(0);
                if (reader.IsDBNull(1)) continue;
                if (reader.GetValue(1) is not byte[] { Length: > 0 } data) continue;

                var top = ProtobufWire.Parse(data);
                var chatBytes = ProtobufWire.GetBytes(top, 1);
                if (chatBytes is null) continue;
                var chat = ProtobufWire.Parse(chatBytes.Value);

                var usageBytes = ProtobufWire.GetBytes(chat, 4);
                if (usageBytes is null) continue;
                var usageFields = ProtobufWire.Parse(usageBytes.Value);

                ulong? rawUncachedInput = ProtobufWire.GetVarint(usageFields, 2);
                ulong? rawOutput = ProtobufWire.GetVarint(usageFields, 3);
                if (rawUncachedInput is null && rawOutput is null) continue;

                long uncachedInput = unchecked((long)(rawUncachedInput ?? 0));
                long cacheRead = unchecked((long)(ProtobufWire.GetVarint(usageFields, 5) ?? 0));
                long output = unchecked((long)(rawOutput ?? 0));
                ulong? rawThinking = ProtobufWire.GetVarint(usageFields, 9);
                long? reasoning = rawThinking is ulong think ? unchecked((long)think) : null;
                if (uncachedInput < 0 || cacheRead < 0 || output < 0 || cacheRead > long.MaxValue - uncachedInput) continue;
                if (reasoning is long r && (r < 0 || r > output)) reasoning = null;

                // Antigravity stores input_tokens as uncached input and cache_read_tokens separately.
                // Normalize to CodexTokenMonitor's canonical contract: Input = total input, Cached = subset of Input.
                long totalInput = uncachedInput + cacheRead;

                string? responseId = ProtobufWire.GetString(usageFields, 7);
                if (string.IsNullOrWhiteSpace(responseId)) responseId = null;

                string? rawSlug = ProtobufWire.GetString(chat, 19);
                string? displayLabel = ProtobufWire.GetString(chat, 21);
                var (model, effort) = AntigravityPaths.NormalizeModelAndEffort(rawSlug, displayLabel);
                latestModel = model;

                double? ttftMs = ProtobufWire.ReadDurationMs(ProtobufWire.GetBytes(chat, 11));
                double? streamDurationMs = ProtobufWire.ReadDurationMs(ProtobufWire.GetBytes(chat, 12));

                double? createdMs = null, firstTokenMs = null, completedMs = null;
                if (responseId is not null && responseTimes.TryGetValue(responseId, out var byRid))
                {
                    (createdMs, firstTokenMs, completedMs) = byRid;
                }
                else
                {
                    var stepIndexBytes = ProtobufWire.GetBytes(top, 2);
                    if (stepIndexBytes is not null)
                    {
                        foreach (int stepIdx in ProtobufWire.ReadPackedVarints(stepIndexBytes.Value.Span))
                        {
                            if (stepTimes.TryGetValue(stepIdx, out var st) && (st.CompletedMs ?? st.CreatedMs) is not null)
                            {
                                (createdMs, firstTokenMs, completedMs) = (st.CreatedMs, st.FirstTokenMs, st.CompletedMs);
                                break;
                            }
                        }
                    }
                }

                if (ttftMs is null && firstTokenMs is double ft && createdMs is double cr && ft > cr)
                    ttftMs = ft - cr;
                if (streamDurationMs is null && completedMs is double co && firstTokenMs is double ft2 && co > ft2)
                    streamDurationMs = co - ft2;

                double? atMs = completedMs ?? firstTokenMs ?? createdMs;
                if (atMs is double t) lastEvent = Math.Max(lastEvent ?? t, t);

                var usage = new Usage(totalInput, cacheRead, output, reasoning);
                Sample sample = new(atMs, responseId, genIdx.ToString(), model, usage, streamDurationMs, "stream", ProviderName, project)
                {
                    Context = context,
                    Effort = effort.Length > 0 ? effort : null,
                    TtftMs = ttftMs
                };

                string identity = responseId is not null
                    ? "antigravity:" + conversationId + ":" + responseId
                    : "antigravity:" + conversationId + ":gen:" + genIdx;
                string id = UsageEntry.Hash(identity);
                UsageEntry entry = new(id, conversationId, parentId, agentRole,
                    atMs.HasValue ? (long)atMs.Value : null, model, project,
                    totalInput, cacheRead, output, reasoning, "Antigravity 本地记录")
                {
                    Context = context,
                    ResponseId = responseId,
                    Effort = effort
                };
                responses[id] = (genIdx, sample, entry);
            }
        }

        var ordered = responses.Values.OrderBy(r => r.Index).ToArray();
        return new(conversationId, ordered.Select(r => r.Sample).ToArray(), ordered.Select(r => r.Entry).ToArray(),
            stage, lastEvent, latestModel, project, stageSince);
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 3
        };
        var connection = new SqliteConnection(builder.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }
}
