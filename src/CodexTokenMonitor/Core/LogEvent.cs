using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexTokenMonitor.Core;

public sealed record Usage(long? Input, long? Cached, long? Output, long? Reasoning)
{
    public long? CacheWriteInput { get; init; }
    public bool CacheValid => Input is > 0 && Cached is >= 0 && Cached <= Input;
    public static Usage? Parse(JsonElement value) => value.ValueKind == JsonValueKind.Object
        ? new(Number(value, "input_tokens"), Number(value, "cached_input_tokens"),
            Number(value, "output_tokens"), Number(value, "reasoning_output_tokens"))
            { CacheWriteInput = Number(value, "cache_write_input_tokens") } : null;
    private static long? Number(JsonElement value, string name) => value.TryGetProperty(name, out var n)
        && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out long result) && result >= 0 ? result : null;
}

// Only telemetry and a short local message preview survive JSON parsing. Tool bodies are discarded.
public sealed record LogEvent(double? At, string Kind, string Type, string? Id = null,
    string? Model = null, string? Role = null, string? CallId = null, string? TurnId = null,
    Usage? Usage = null, Usage? Total = null, double? StartedAt = null,
    string? MessageHash = null, string? Preview = null, string? Origin = null,
    string? Cwd = null, string? ThreadId = null, string? SessionId = null)
{
    public UsageContext Context { get; init; } = UsageContext.Unknown;
    public string? ParentId { get; init; }
    public string? ForkedFrom { get; init; }
    public double? CreatedAt { get; init; }
    public double? OriginalTaskStart { get; init; }
    public string? Effort { get; init; }
    public static JsonElement Field(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(key, out var item) ? item : default;
    public static string? Text(JsonElement value, string key) => Field(value, key) is var item
        && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    public static double? Timestamp(string? text)
    {
        // Local/unspecified timestamps cannot define an auditable interval.
        if (text is null || !(text.EndsWith('Z') || text.LastIndexOf('+') > 10 || text.LastIndexOf('-') > 10)) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at.ToUnixTimeMilliseconds() + (at.Ticks % TimeSpan.TicksPerMillisecond) / 10000d : null;
    }

    public static LogEvent? Parse(ReadOnlyMemory<byte> utf8)
    {
        using var doc = JsonDocument.Parse(utf8);
        return ParseElement(doc.RootElement);
    }
    private static readonly string[] InjectedPrefixes =
    [
        "<environment_context>", "<permissions instructions>", "<collaboration_mode>",
        "<user_instructions>", "# AGENTS.md instructions", "<turn_aborted>"
    ];

    public static LogEvent? ParseElement(JsonElement root, bool includeMessages = true)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        string kind = Text(root, "type") ?? "";
        var p = Field(root, "payload");
        if (p.ValueKind != JsonValueKind.Object) return null;
        string type = Text(p, "type") ?? "";
        if (kind is not ("session_meta" or "turn_context" or "token_usage_record" or "event_msg" or "response_item")) return null;
        if (kind == "event_msg" && type is not ("task_started" or "turn_started" or "task_complete" or "task_completed"
            or "turn_complete" or "turn_aborted" or "item_completed" or "token_count" or "user_message")) return null;
        if (kind == "response_item" && type is not ("message" or "function_call" or "custom_tool_call" or "function_call_output" or "custom_tool_call_output")) return null;
        string? text = null;
        string? role = Text(p, "role");
        if (includeMessages && type == "user_message") text = Text(p, "message");
        if (includeMessages && type == "message" && role == "user" && Field(p, "content") is var content && content.ValueKind == JsonValueKind.Array)
            text = string.Join('\n', content.EnumerateArray().Select(c => Text(c, "text")).Where(s => s is not null));
        text = text?.Trim();
        if (string.IsNullOrWhiteSpace(text) || IsInjected(text)) text = null;
        var info = Field(p, "info");
        var started = Field(p, "started_at_ms");
        double? ms = started.ValueKind == JsonValueKind.Number && started.TryGetDouble(out double number) && double.IsFinite(number) ? number : null;
        Usage? total = Usage.Parse(Field(info, "total_token_usage"));
        if (total is { Input: null, Cached: null, Output: null, Reasoning: null }) total = null;
        return new(Timestamp(Text(root, "timestamp")), kind, type,
            Text(p, kind == "session_meta" ? "id" : "response_id"), Text(p, "model"), role,
            Text(p, "call_id"), Text(p, "turn_id"),
            Usage.Parse(kind == "token_usage_record" ? Field(p, "usage") : Field(info, "last_token_usage")),
            total, ms,
            text is null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
            text is null ? null : text[..Math.Min(160, text.Length)].Replace('\r', ' ').Replace('\n', ' '),
            kind == "session_meta" ? Text(p, "originator") ?? Text(p, "source") : Text(Field(p, "item"), "type"),
            Text(p, "cwd"), Text(p, "thread_id"), Text(p, "session_id"))
            {
                Context = kind == "session_meta" ? UsageContext.FromSessionMeta(p) : UsageContext.Unknown,
                ParentId = Text(Field(Field(Field(p, "source"), "subagent"), "thread_spawn"), "parent_thread_id") ?? Text(p, "parent_thread_id"),
                ForkedFrom = Text(p, "forked_from_id"),
                CreatedAt = kind == "session_meta" ? Timestamp(Text(p, "timestamp")) ?? Timestamp(Text(root, "timestamp")) : null,
                OriginalTaskStart = TaskStart(p),
                Effort = kind == "turn_context" ? ParseEffort(p) : null
            };
    }
    private static string? ParseEffort(JsonElement p)
    {
        string raw = AntigravityPaths.NormalizeEffort(Text(p, "effort")
            ?? Text(Field(Field(p, "collaboration_mode"), "settings"), "reasoning_effort"));
        return raw.Length > 0 ? raw : null;
    }
    private static bool IsInjected(string text)
    {
        foreach (string prefix in InjectedPrefixes)
            if (text.StartsWith(prefix, StringComparison.Ordinal)) return true;
        return false;
    }

    private static double? TaskStart(JsonElement p)
    {
        var v = Field(p, "started_at");
        if (v.ValueKind == JsonValueKind.String) return Timestamp(v.GetString());
        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double seconds)
            && double.IsFinite(seconds) && seconds > 0 && seconds < 253402300800 ? seconds * 1000 : null;
    }
}
