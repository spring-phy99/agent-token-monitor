using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CodexTokenMonitor.History;
using CodexTokenMonitor.Telemetry;

internal static class LiveCaptureTests
{
    internal static byte[] Packet(params object[] records) => JsonSerializer.SerializeToUtf8Bytes(new
    { resourceLogs = new[] { new { scopeLogs = new[] { new { logRecords = records } } } } });
    internal static object Record(string thread = "ephemeral", string nanos = "1793059200000000000", string model = "gpt-6.1-sol", string auth = "swic", long input = 1000, long cached = 800, long output = 100, string kind = "response.completed") => new
    {
        timeUnixNano = nanos, attributes = new object[]
        {
            new { key = "event.name", value = new { stringValue = "codex.sse_event" } },
            new { key = "event.kind", value = new { stringValue = kind } },
            new { key = "conversation.id", value = new { stringValue = thread } },
            new { key = "model", value = new { stringValue = model } },
            new { key = "auth_mode", value = new { stringValue = auth } },
            new { key = "input_token_count", value = new { stringValue = input.ToString(System.Globalization.CultureInfo.InvariantCulture) } },
            new { key = "cached_token_count", value = new { intValue = cached.ToString(System.Globalization.CultureInfo.InvariantCulture) } },
            new { key = "output_token_count", value = new { stringValue = output.ToString(System.Globalization.CultureInfo.InvariantCulture) } },
            new { key = "reasoning_token_count", value = new { intValue = "20" } },
            new { key = "user.email", value = new { stringValue = "private@example.invalid" } },
            new { key = "user.account_id", value = new { stringValue = "private-account-id" } }
        }, body = new { stringValue = "private prompt and tool output" }
    };
    public static void Run(string root, bool loopback = true)
    {
        string area = Path.Combine(root, "artifacts/tests/live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(area);
        try { RunAsync(area, loopback).GetAwaiter().GetResult(); }
        finally { Directory.Delete(area, recursive: true); }
    }
    private static async Task RunAsync(string area, bool loopback)
    {
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Live capture: " + why); }
        var parsed = OtelUsageParser.Parse(Packet(Record())); var usage = parsed.Single();
        Check(usage.Input == 1000 && usage.Cached == 800 && usage.Output == 100 && usage.Reasoning == 20 && usage.AuthMode == "chatgpt", "Official string/int OTLP attributes preserve all token subsets");
        Check(usage.At == DateTimeOffset.Parse("2026-10-27T00:00:00Z").ToUnixTimeMilliseconds(), "Nanoseconds convert to UTC milliseconds without local-time assumptions");
        Check(usage.Project == "", "Missing project remains unknown, never guessed from another active task");
        string stored = JsonSerializer.Serialize(parsed);
        Check(!stored.Contains("private") && !stored.Contains("prompt") && !stored.Contains("tool output"), "Prompt, tool output, account ID and email are discarded before storage");
        Check(OtelUsageParser.Parse(Packet(Record(kind: "response.output_text.delta"))).Length == 0, "Streaming deltas do not become extra usage requests");
        Check(OtelUsageParser.Parse(Packet(Record(input: -1))).Length == 0 && OtelUsageParser.Parse(Packet(Record(cached: 1001))).Length == 0, "Negative and inconsistent usage is rejected");
        Check(OtelUsageParser.Parse(Packet(Record(nanos: "0"))).Length == 0, "Unlocated records do not get invented timestamps or unstable identities");
        var observed = JsonSerializer.SerializeToNode(Record(nanos: "0"))!; observed["observedTimeUnixNano"] = "1793059200000000000";
        Check(OtelUsageParser.Parse(Packet(observed)).Single().At == usage.At, "A zero event time correctly falls back to the producer's observed nanosecond timestamp");
        var second = OtelUsageParser.Parse(Packet(Record(nanos: "1793059200000000001"))).Single();
        Check(second.Id != usage.Id && second.At == usage.At, "Equal quantities within one millisecond remain separate requests by full event timestamp");
        object WithResponse(string id, string auth = "swic")
        {
            var node = JsonSerializer.SerializeToNode(Record(auth: auth))!;
            node["attributes"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { key = "response.id", value = new { stringValue = id } }));
            return node;
        }
        var explicitIds = OtelUsageParser.Parse(Packet(WithResponse("one"), WithResponse("two")));
        Check(explicitIds.Select(e => e.Id).Distinct().Count() == 2, "Equal timestamp and quantities still preserve distinct response IDs");
        using (var different = new UsageStore(Path.Combine(area, "explicit-ids")))
        {
            var first = explicitIds[0];
            different.AppendRealtime([first with { Id = first.LegacyId!, LegacyId = null }]);
            Check(different.AppendRealtime(explicitIds) == 1 && different.ReadAll().Length == 2,
                "Legacy explicit-ID retries remain idempotent while a distinct response survives");
            Check(different.AppendRealtime(explicitIds) == 0, "New explicit-ID retries are idempotent");
        }
        string channelData = Path.Combine(area, "payment-channels");
        var api = OtelUsageParser.Parse(Packet(WithResponse("paid", "api_key"))).Single();
        var chat = explicitIds[0];
        var canonical = new UsageEntry(UsageEntry.Hash("response:" + api.ThreadId + ":" + api.ResponseId),
            api.ThreadId, null, "主会话", api.At, api.Model, "", api.Input, api.Cached, api.Output, api.Reasoning, "逐请求记录")
            { ResponseId = api.ResponseId, Context = new("openai", false) };
        using (var channels = new UsageStore(channelData))
        {
            channels.ReplaceFile("channel.jsonl", "fixture", new([canonical], new()));
            Check(channels.ReadAll().Single().PaymentChannel == PaymentChannel.Unknown,
                "A session with no ChatGPT creator is not proof it was charged to an API key");
            channels.AppendRealtime([api with { AuthMode = "unknown" }, chat]);
            Check(channels.ReadAll().Single(e => e.Id == chat.Id).PaymentChannel == PaymentChannel.ChatGpt,
                "ChatGPT login evidence identifies the account channel without assigning a wallet");
            long revision = channels.ReadUsageRevision();
            Check(channels.AppendRealtime([api]) == 0 && channels.ReadUsageRevision() > revision,
                "A retry with newly identified auth refreshes the view without recording another request");
            var fused = channels.ReadAll().Single(e => e.Id == canonical.Id);
            Check(fused.Source == UsageSource.Logs && fused.Total == 1100 && fused.PaymentChannel == PaymentChannel.ApiKey
                && channels.Reconciliation().Matched == 1 && channels.CountAll() == 2,
                "An exact response match adds only payment evidence to the canonical log");
        }
        using (var reopenedChannels = new UsageStore(channelData))
        {
            Check(reopenedChannels.ReadAll().Single(e => e.Id == canonical.Id).PaymentChannel == PaymentChannel.ApiKey,
                "Existing OTel evidence can also classify canonical requests after reopening the database");
            reopenedChannels.AppendRealtime([api with { AuthMode = "chatgpt" }, api]);
            Check(reopenedChannels.ReadAll().Single(e => e.Id == canonical.Id).PaymentChannel == PaymentChannel.Unknown,
                "Conflicting auth on the same telemetry ID remains unknown on subsequent retries");
        }
        var weak = canonical with { Id = "weak", Source = UsageSource.Realtime, ResponseId = null, PaymentChannel = PaymentChannel.ApiKey };
        Check(UsageReconciliation.Build([canonical], [weak]).Entries.Single().PaymentChannel == PaymentChannel.Unknown,
            "A match by time and token counts alone cannot attribute a payment channel");
        var exact = weak with { ResponseId = api.ResponseId };
        Check(UsageReconciliation.Build([canonical], [exact, exact with { Id = "second", PaymentChannel = PaymentChannel.ChatGpt }])
                .Entries.Single().PaymentChannel == PaymentChannel.Unknown
            && UsageReconciliation.Build([canonical], [exact with { Output = 125 }]).Entries.Single().PaymentChannel == PaymentChannel.Unknown,
            "Conflicting observations of one response or contradictory usage cannot classify it as API-paid");
        using (var store = new UsageStore(area))
        {
            Check(store.AppendRealtime(parsed) == 1 && store.AppendRealtime(parsed) == 0, "HTTP retries are idempotent");
            Check(store.AppendRealtime([second]) == 1 && store.ReadAll().Length == 2, "Two genuine equal-sized responses are not deduplicated by token equality");
            var rows = store.ReadAll(); Check(UsageTotals.Of(rows).Total == 2200 && rows.All(e => e.Evidence.StartsWith("实时", StringComparison.Ordinal)), "Temporary conversation tokens survive independently of a rollout file");
            Check(ApiPricing.Estimate(rows, new()).Usd == .00296m, "Realtime usage uses the shared fee estimator without extra reasoning/cache charges");
            store.AssignRealtimeProject("ephemeral", @"D:\chosen-project");
            Check(store.ReadAll().All(e => e.Project == @"D:\chosen-project"), "User assignment applies to every response of that exact thread");
            store.AppendRealtime([second with { Project = @"D:\later-automatic" }]);
            Check(store.ReadAll().All(e => e.Project == @"D:\chosen-project"), "Automatic metadata never overwrites user-assigned project attribution");
            var normal = new UsageEntry("normal", "ephemeral", null, "主会话", usage.At, usage.Model, @"D:\normal", 9000, 8000, 1000, 200, "逐请求记录");
            store.ReplaceFile("retained.jsonl", "fixture", new([normal], new()));
            Check(store.ReadAll().Single() == normal && store.ReadPendingRealtime().Length == 2, "Unidentified overlapping telemetry remains pending without being silently discarded or added");
            store.AppendRealtime([usage with { Id = "future", Input = 1700 }]);
            Check(store.ReadAll().Single() == normal && store.ReadPendingRealtime().Length == 3, "Late unidentified telemetry remains available for reconciliation");
            var closed = usage with { Id = "closed", ThreadId = "closed-side" }; store.AppendRealtime([closed]);
            Check(store.ReadAll().Length == 2 && store.ReadAll().Any(e => e.ThreadId == "closed-side"), "Closing or losing the side chat does not remove captured usage");
            var review = usage with { Id = "review", ThreadId = "guardian-live", Model = "codex-auto-review" }; store.AppendRealtime([review]);
            var free = ApiPricing.Estimate(store.ReadAll().Where(e => e.ThreadId == "guardian-live"), new());
            Check(free.FreeReviews == 1 && free.Usd == 0, "Actual realtime ChatGPT auth keeps approval checks free");
            Check(!JsonSerializer.Serialize(store.ReadAll()).Contains("private"), "The SQLite projection retains only allowed accounting metadata");
        }
        using (var reopened = new UsageStore(area)) Check(reopened.ReadAll().Length == 3, "Captured side usage survives collector restarts and source disappearance");
        if (!loopback)
        {
            Console.WriteLine($"PASS: {checks} telemetry data assertions (parser, stable IDs, storage, pricing and source reconciliation).");
            return;
        }
        string serverData = Path.Combine(area, "server");
        await using var server = new LocalUsageCollector(serverData, 0); int port = server.Port;
        Check(await LiveCapture.OnlineAsync(serverData, port), "Health check verifies both collector identity and data directory identity");
        Check(!await LiveCapture.OnlineAsync(Path.Combine(area, "other"), port), "Another database's listener cannot masquerade as this collector");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        async Task<HttpStatusCode> Send(byte[] body, bool authorized = true, string type = "application/json")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/v1/logs");
            if (authorized) request.Headers.Add(LiveCapture.Header, LiveCapture.Key(serverData));
            request.Content = new ByteArrayContent(body); request.Content.Headers.ContentType = new(type);
            using var response = await client.SendAsync(request); return response.StatusCode;
        }
        Check(await Send(Packet(Record()), false) == HttpStatusCode.Unauthorized, "Loopback receiver rejects unauthenticated submissions");
        Check(await Send(Packet(Record()), type: "application/x-protobuf") == HttpStatusCode.UnsupportedMediaType, "Only the explicitly configured JSON protocol is accepted");
        Check(await Send(Encoding.UTF8.GetBytes("{")) == HttpStatusCode.BadRequest, "Malformed batches are rejected rather than silently counted");
        Check(await Send(Packet(Record())) == HttpStatusCode.OK && await Send(Packet(Record())) == HttpStatusCode.OK, "Real HTTP pipeline accepts a retry safely");
        using (var store = new UsageStore(serverData)) Check(store.ReadAll().Single().Total == 1100, "Authenticated HTTP round-trip stores exactly one response");
        var status = LiveCapture.Status(serverData)!;
        Check(status.Inserted == 1 && status.Received == 2 && status.Ignored == 1 && status.LastUsageAt is not null, "Coverage status distinguishes accepted records from duplicate retries");
        Check(await Send(Packet(Record(kind: "other"))) == HttpStatusCode.OK && LiveCapture.Status(serverData)!.Inserted == 1, "Unrelated OTel events are discarded without retaining their bodies");
        await LiveCapture.StopAsync(serverData, port); await server.Completion;
        Check(!LiveCapture.Status(serverData)!.Running, "Collector stops cleanly and persists offline status");
        Console.WriteLine($"PASS: {checks} live-capture assertions (official OTLP schema, privacy, nanosecond IDs, source priority, fees, project attribution, restart persistence and HTTP lifecycle).");
    }
}
