using System.Text;
using System.Text.Json;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor.Core;

public sealed record WorkBuddySessionData(
    string SessionId,
    string? ParentId,
    string Title,
    string ProjectPath,
    UsageEntry[] Entries,
    Sample[] Samples,
    string Stage,
    double? LastEvent,
    string? LatestModel,
    ParseDiagnostics Diagnostics,
    long BytesRead)
{
    internal QuotaObservation[] QuotaObservations { get; init; } = [];
    internal WorkBuddyCreditCharge[] CreditCharges { get; init; } = [];
}

// Strictly read-only parser for WorkBuddy local JSONL transcripts (~/.workbuddy/projects/**/*.jsonl).
public static class WorkBuddyLogReader
{
    public const string ProviderName = "workbuddy";
    private const string EvidenceLabel = "WorkBuddy 日志";

    public static WorkBuddySessionData ReadFile(string path, CancellationToken token = default)
    {
        string fileStem = Path.GetFileNameWithoutExtension(path);
        bool isSubagent = WorkBuddyPaths.TryParseSubagentParent(path, out string parentFromDir);
        string? parentId = isSubagent ? parentFromDir : null;
        string sessionId = fileStem;
        string title = "";
        string projectPath = "";
        string? latestModel = null;
        string stage = "idle";
        double? lastEvent = null;

        int malformed = 0;
        int invalidUsage = 0;
        int missingTimestamp = 0;

        // Deduplicate by messageId within the file (preserving insertion order; later entry wins if both message & model-usage appear).
        var orderedKeys = new List<string>();
        var entriesByKey = new Dictionary<string, UsageEntry>(StringComparer.Ordinal);
        var creditsByKey = new Dictionary<string, WorkBuddyCreditCharge>(StringComparer.Ordinal);
        var quotas = new List<QuotaObservation>();
        var samples = new List<Sample>();
        var sampleKeyIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        long bytesRead = 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        bytesRead = stream.Length;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);

        int lineNo = 0;
        while (reader.ReadLine() is string line)
        {
            token.ThrowIfCancellationRequested();
            lineNo++;
            if (line.Length == 0) continue;

            // Fast pre-check: skip huge tool-result/snapshot lines that cannot carry session metadata, titles, or usage.
            bool maybeTitle = line.Contains("\"ai-title\"", StringComparison.Ordinal);
            bool maybeUsage = line.Contains("\"rawUsage\"", StringComparison.Ordinal);
            bool maybeMeta = projectPath.Length == 0 || (!isSubagent && sessionId == fileStem);
            bool maybeStage = line.Contains("\"type\"", StringComparison.Ordinal) && line.Length <= 65536;
            if (!maybeTitle && !maybeUsage && !maybeMeta && !maybeStage) continue;

            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { malformed++; continue; }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;

                string? type = LogEvent.Text(root, "type");
                long? ts = ReadTimestampMs(root);
                if (ts is long tMs)
                {
                    double ms = tMs;
                    if (!lastEvent.HasValue || ms > lastEvent.Value) lastEvent = ms;
                }

                if (projectPath.Length == 0 && LogEvent.Text(root, "cwd") is { Length: > 0 } cwd)
                    projectPath = cwd.Trim().TrimEnd('\\', '/');

                if (!isSubagent && sessionId == fileStem && LogEvent.Text(root, "sessionId") is { Length: > 0 } sid)
                    sessionId = sid.Trim();

                if (type == "ai-title" && LogEvent.Text(root, "aiTitle") is { Length: > 0 } aiTitle)
                    title = aiTitle.Trim();

                // Track live stage for SpeedWindow / Single-session monitor.
                stage = type switch
                {
                    "reasoning" => "generating",
                    "function_call" => "tools",
                    "function_call_result" => "generating",
                    "message" when LogEvent.Text(root, "role") == "assistant" => "generating",
                    "acp-terminal-state" => "idle",
                    _ => stage
                };

                if (!maybeUsage) continue;
                if (!root.TryGetProperty("providerData", out var pd) || pd.ValueKind != JsonValueKind.Object) continue;
                if (!pd.TryGetProperty("rawUsage", out var ru) || ru.ValueKind != JsonValueKind.Object) continue;

                long? input = ReadLong(ru, "prompt_tokens") ?? ReadLong(ru, "input_tokens");
                long? output = ReadLong(ru, "completion_tokens") ?? ReadLong(ru, "output_tokens");
                if (input is null || output is null || input < 0 || output < 0)
                {
                    invalidUsage++;
                    continue;
                }

                long cached = MaxLong(
                    ReadNestedLong(ru, "prompt_tokens_details", "cached_tokens"),
                    ReadLong(ru, "prompt_cache_hit_tokens"),
                    ReadLong(ru, "cache_read_input_tokens"),
                    ReadLong(ru, "cached_tokens"));
                cached = Math.Clamp(cached, 0, input.Value);

                long cacheWrite = MaxLong(
                    ReadLong(ru, "cache_creation_input_tokens"),
                    ReadLong(ru, "prompt_cache_write_tokens"),
                    ReadNestedLong(ru, "prompt_tokens_details", "cache_creation_tokens"));

                long reasoning = MaxLong(
                    ReadNestedLong(ru, "completion_tokens_details", "reasoning_tokens"),
                    ReadLong(ru, "completion_thinking_tokens"),
                    ReadLong(ru, "reasoning_tokens"));
                reasoning = Math.Clamp(reasoning, 0, output.Value);

                if (ts is null) missingTimestamp++;

                string model = WorkBuddyPaths.NormalizeModel(
                    LogEvent.Text(pd, "model"),
                    LogEvent.Text(pd, "requestModelId"),
                    LogEvent.Text(pd, "requestModelName"));
                latestModel = model;

                string agentKind = LogEvent.Text(pd, "agent") ?? "";
                bool lineIsSub = isSubagent || (pd.TryGetProperty("isSubAgent", out var subProp) && subProp.ValueKind == JsonValueKind.True);
                string agentRole = lineIsSub ? "子智能体" : "主会话";
                string threadId = isSubagent
                    ? (LogEvent.Text(root, "sessionId") is { Length: > 0 } subSid && !string.Equals(subSid, parentId, StringComparison.OrdinalIgnoreCase) ? subSid.Trim() : fileStem)
                    : sessionId;

                string messageId = LogEvent.Text(pd, "messageId")
                    ?? LogEvent.Text(root, "id")
                    ?? $"line-{lineNo}";
                string dedupKey = threadId + ":" + messageId;
                string entryId = UsageEntry.Hash("workbuddy:" + dedupKey);
                string? turnId = LogEvent.Text(pd, "conversationRequestId");

                var entry = new UsageEntry(
                    entryId,
                    threadId,
                    parentId,
                    agentRole,
                    ts,
                    model,
                    projectPath,
                    input.Value,
                    cached,
                    output.Value,
                    reasoning,
                    EvidenceLabel)
                {
                    Context = new UsageContext(ProviderName, null, agentKind),
                    ResponseId = messageId,
                    TurnId = turnId,
                    CacheWriteInput = cacheWrite > 0 ? cacheWrite : null
                };

                if (!entriesByKey.ContainsKey(dedupKey))
                    orderedKeys.Add(dedupKey);
                entriesByKey[dedupKey] = entry;

                if (ts is long creditTs)
                {
                    double? creditVal = ReadDouble(ru, "credit");
                    if (creditVal is double c && double.IsFinite(c) && c > 0)
                    {
                        double? origCredit = ReadDouble(ru, "original_credit");
                        creditsByKey[dedupKey] = new WorkBuddyCreditCharge(entryId, creditTs, model, c,
                            origCredit is double oc && double.IsFinite(oc) && oc > 0 ? oc : null);
                    }
                    else
                    {
                        creditsByKey.Remove(dedupKey);
                    }

                    if (ru.TryGetProperty("quota", out var qProp) && qProp.ValueKind == JsonValueKind.Object)
                    {
                        string? qModel = LogEvent.Text(qProp, "model");
                        double? usedPct = ReadDouble(qProp, "percent");
                        if (!string.IsNullOrWhiteSpace(qModel) && usedPct is double pct && double.IsFinite(pct) && pct is >= 0 and <= 100)
                        {
                            double remainingPct = Math.Clamp(100.0 - pct, 0.0, 100.0);
                            DateTimeOffset? resetsAt = ReadUnixTimestamp(qProp, "reset_at");
                            quotas.Add(new QuotaObservation(
                                "WorkBuddy",
                                "local",
                                qModel.Trim().ToLowerInvariant(),
                                1440,
                                remainingPct,
                                DateTimeOffset.FromUnixTimeMilliseconds(creditTs),
                                resetsAt));
                        }
                    }
                }

                if (ts is long sampleTs)
                {
                    var usage = new Usage(input.Value, cached, output.Value, reasoning);
                    var sample = new Sample(sampleTs, messageId, turnId, model, usage, null, "request", ProviderName, projectPath)
                    {
                        Context = new UsageContext(ProviderName, null, agentKind)
                    };
                    if (sampleKeyIndex.TryGetValue(dedupKey, out int existingIdx))
                        samples[existingIdx] = sample;
                    else
                    {
                        sampleKeyIndex[dedupKey] = samples.Count;
                        samples.Add(sample);
                    }
                }
            }
        }

        // Backfill projectPath if cwd appeared after earlier entries (rare, defensive).
        var entries = new UsageEntry[orderedKeys.Count];
        for (int i = 0; i < orderedKeys.Count; i++)
        {
            var e = entriesByKey[orderedKeys[i]];
            entries[i] = e.Project.Length == 0 && projectPath.Length > 0 ? e with { Project = projectPath } : e;
        }

        var diag = new ParseDiagnostics(Malformed: malformed, InvalidUsage: invalidUsage, MissingTimestamp: missingTimestamp);
        var creditCharges = new List<WorkBuddyCreditCharge>(creditsByKey.Count);
        foreach (string key in orderedKeys)
            if (creditsByKey.TryGetValue(key, out var ch)) creditCharges.Add(ch);
        return new WorkBuddySessionData(sessionId, parentId, title, projectPath, entries, samples.ToArray(), stage, lastEvent, latestModel, diag, bytesRead)
        {
            QuotaObservations = quotas.ToArray(),
            CreditCharges = creditCharges.ToArray()
        };
    }

    public static Dictionary<string, string> ReadTitles(string workbuddyHome, CancellationToken token = default)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string projectsRoot = Path.Combine(workbuddyHome, "projects");
        if (!Directory.Exists(projectsRoot)) return result;
        var dirOpts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (string projDir in Directory.EnumerateDirectories(projectsRoot, "*", dirOpts))
            {
                token.ThrowIfCancellationRequested();
                foreach (string file in Directory.EnumerateFiles(projDir, "*.jsonl", dirOpts))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string? foundTitle = ReadTitleFromFile(file, token);
                        if (!string.IsNullOrEmpty(foundTitle))
                        {
                            string id = Path.GetFileNameWithoutExtension(file);
                            result[id] = foundTitle[..Math.Min(foundTitle.Length, 120)];
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }

    internal static string? ReadTitleFromFile(string path, CancellationToken token = default)
    {
        string? latest = null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 32768);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 32768);
        while (reader.ReadLine() is string line)
        {
            token.ThrowIfCancellationRequested();
            if (!line.Contains("\"ai-title\"", StringComparison.Ordinal)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (LogEvent.Text(doc.RootElement, "type") == "ai-title"
                    && LogEvent.Text(doc.RootElement, "aiTitle") is { Length: > 0 } t)
                    latest = t.Trim();
            }
            catch (JsonException) { }
        }
        return latest;
    }

    private static long? ReadTimestampMs(JsonElement root)
    {
        if (!root.TryGetProperty("timestamp", out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt64(out long ms)) return ms > 0 ? ms : null;
            if (prop.TryGetDouble(out double d) && double.IsFinite(d) && d > 0) return (long)Math.Round(d);
        }
        else if (prop.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(prop.GetString(), out var dto))
            return dto.ToUnixTimeMilliseconds();
        return null;
    }

    private static long? ReadLong(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt64(out long v)) return v;
            if (prop.TryGetDouble(out double d) && double.IsFinite(d)) return (long)Math.Round(d);
        }
        return null;
    }

    private static long? ReadNestedLong(JsonElement obj, string child, string name)
    {
        if (!obj.TryGetProperty(child, out var sub) || sub.ValueKind != JsonValueKind.Object) return null;
        return ReadLong(sub, name);
    }

    private static double? ReadDouble(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double d) && double.IsFinite(d)) return d;
        if (prop.ValueKind == JsonValueKind.String && double.TryParse(prop.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed))
            return parsed;
        return null;
    }

    private static DateTimeOffset? ReadUnixTimestamp(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        long raw;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long n)) raw = n;
        else if (prop.ValueKind == JsonValueKind.String && long.TryParse(prop.GetString()?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long s)) raw = s;
        else return null;
        if (raw <= 0) return null;
        try
        {
            return raw >= 1_000_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(raw)
                : DateTimeOffset.FromUnixTimeSeconds(raw);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static long MaxLong(params long?[] values)
    {
        long best = 0;
        foreach (long? v in values)
            if (v is long n && n > best) best = n;
        return best;
    }
}
