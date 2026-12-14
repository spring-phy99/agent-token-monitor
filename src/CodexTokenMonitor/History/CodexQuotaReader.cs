using System.Text.Json;
using CodexTokenMonitor.Core;

namespace CodexTokenMonitor.History;

internal static class CodexQuotaReader
{
    internal static QuotaObservation[] Read(JsonElement payload, long observedAtMs)
    {
        var limits = LogEvent.Field(payload, "rate_limits");
        if (limits.ValueKind != JsonValueKind.Object) return [];
        string? pool = LogEvent.Text(limits, "limit_id");
        if (string.IsNullOrWhiteSpace(pool)) pool = LogEvent.Text(limits, "limit_name");
        if (string.IsNullOrWhiteSpace(pool)) pool = "codex";
        var observedAt = DateTimeOffset.FromUnixTimeMilliseconds(observedAtMs);
        var primary = Window(LogEvent.Field(limits, "primary"), pool, observedAt);
        var secondary = Window(LogEvent.Field(limits, "secondary"), pool, observedAt);
        if (primary is null) return secondary is null ? [] : [secondary];
        return secondary is null || secondary == primary ? [primary] : [primary, secondary];
    }

    private static QuotaObservation? Window(JsonElement window, string pool, DateTimeOffset observedAt)
    {
        var duration = LogEvent.Field(window, "window_minutes");
        var percent = LogEvent.Field(window, "used_percent");
        if (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out int minutes) || minutes <= 0 ||
            percent.ValueKind != JsonValueKind.Number || !percent.TryGetDecimal(out decimal used) || used is < 0 or > 100)
            return null;

        var reset = LogEvent.Field(window, "resets_at");
        DateTimeOffset? resetsAt = reset.ValueKind == JsonValueKind.Number && reset.TryGetInt64(out long seconds)
            && seconds > 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        return new("Codex", "", pool, minutes, (double)(100 - used), observedAt, resetsAt);
    }
}
