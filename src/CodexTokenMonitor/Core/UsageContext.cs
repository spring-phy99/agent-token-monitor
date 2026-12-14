using System.Text.Json;

namespace CodexTokenMonitor.Core;

// Accounting provenance only. Never retain account identifiers or credentials.
public sealed record UsageContext(string Provider = "", bool? ChatGptAccount = null, string AgentKind = "")
{
    public static readonly UsageContext Unknown = new();
    public static UsageContext FromSessionMeta(JsonElement payload)
    {
        bool? chatGpt = null;
        if (payload.TryGetProperty("creator_account_id", out var account))
            chatGpt = account.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(account.GetString()) ? true
                : account.ValueKind == JsonValueKind.Null ? false : null;
        var sub = LogEvent.Field(LogEvent.Field(payload, "source"), "subagent");
        string kind = LogEvent.Text(sub, "other") ?? (LogEvent.Field(sub, "thread_spawn").ValueKind == JsonValueKind.Object ? "thread_spawn" : "");
        return new(LogEvent.Text(payload, "model_provider") ?? "", chatGpt, kind);
    }
}
