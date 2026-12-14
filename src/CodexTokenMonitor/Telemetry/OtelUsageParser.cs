using System.Globalization;
using System.Text.Json;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor.Telemetry;

public static class OtelUsageParser
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    { "event.name", "event.kind", "conversation.id", "model", "slug", "auth_mode", "cwd", "project.cwd",
      "input_token_count", "output_token_count", "cached_token_count", "reasoning_token_count",
      "response.id", "response_id", "cache_write_input_tokens" };
    public static RealtimeUsage[] Parse(ReadOnlyMemory<byte> payload)
    {
        using var json = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
        var result = new List<RealtimeUsage>();
        foreach (var resource in Items(json.RootElement, "resourceLogs"))
        foreach (var scope in Items(resource, "scopeLogs"))
        foreach (var record in Items(scope, "logRecords"))
        {
            if (result.Count >= 10_000) throw new InvalidDataException("Too many usage records.");
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var attribute in Items(record, "attributes"))
            {
                string? key = Text(attribute, "key");
                if (key is null || !Allowed.Contains(key) || !attribute.TryGetProperty("value", out var value)) continue;
                foreach (string kind in new[] { "stringValue", "intValue" })
                    if (value.TryGetProperty(kind, out var item) && item.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                        fields[key] = item.ValueKind == JsonValueKind.String ? item.GetString()! : item.GetRawText();
            }
            if (fields.GetValueOrDefault("event.name") != "codex.sse_event" || fields.GetValueOrDefault("event.kind") != "response.completed") continue;
            string thread = fields.GetValueOrDefault("conversation.id", ""), model = fields.GetValueOrDefault("model", fields.GetValueOrDefault("slug", "未知模型"));
            if (thread.Length is 0 or > 160 || model.Length is 0 or > 200) continue;
            ulong.TryParse(Text(record, "timeUnixNano"), NumberStyles.None, CultureInfo.InvariantCulture, out ulong nanos);
            if (nanos == 0) ulong.TryParse(Text(record, "observedTimeUnixNano"), NumberStyles.None, CultureInfo.InvariantCulture, out nanos);
            if (nanos < 1_000_000 || nanos / 1_000_000 > 253402300799999) continue;
            long? Number(string name) => long.TryParse(fields.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out long n) && n >= 0 ? n : null;
            var input = Number("input_token_count"); var output = Number("output_token_count");
            var cached = Number("cached_token_count"); var reasoning = Number("reasoning_token_count");
            if (input is null || output is null || cached > input || reasoning > output) continue;
            string auth = fields.GetValueOrDefault("auth_mode")?.Trim().ToLowerInvariant() switch
            { "swic" or "chatgpt" => "chatgpt", "api" or "apikey" or "api_key" => "api", _ => "unknown" };
            string project = fields.GetValueOrDefault("cwd", fields.GetValueOrDefault("project.cwd", ""));
            if (project.Length > 2048) project = "";
            // OTLP retries preserve timestamps. Equal token quantities at distinct timestamps are separate requests.
            string identity = string.Join(':', "otel", thread, nanos.ToString(CultureInfo.InvariantCulture), model, input, cached, output, reasoning);
            string? responseId = fields.GetValueOrDefault("response.id") ?? fields.GetValueOrDefault("response_id");
            if (responseId is { Length: 0 or > 256 }) responseId = null;
            string legacyId = UsageEntry.Hash(identity);
            string id = responseId is null ? legacyId : UsageEntry.Hash("otel-response:" + legacyId + ":" + responseId);
            result.Add(new(id, thread, (long)(nanos / 1_000_000), model, input.Value, cached, output.Value, reasoning, auth, project)
                { ResponseId = responseId, CacheWriteInput = Number("cache_write_input_tokens"), LegacyId = responseId is null ? null : legacyId });
        }
        return result.ToArray();
    }
    private static IEnumerable<JsonElement> Items(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
    private static string? Text(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item)
        && item.ValueKind is JsonValueKind.String or JsonValueKind.Number ? item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText() : null;
}
