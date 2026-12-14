using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

internal static class PolicyOptimizationTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string why) { checks++; if (!value) throw new InvalidOperationException(why); }
        var settings = new HistorySettings();
        var apiAlias = new UsageEntry("a", "thread", null, "自动审查", DateTimeOffset.Parse("2026-10-20Z").ToUnixTimeMilliseconds(),
            "codex-auto-review", "demo", 1_000_000, 0, 1_000_000, 10, "native") { Context = new("openai", false, "guardian") };
        var off = ApiPricing.Estimate([apiAlias], settings);
        Check(off.Usd == 0 && off.Unpriced == 1 && off.BackendUnknown == 1 && off.ApiEquivalentUnpriced == 1,
            "Default does not guess an alias backend or display unknown as priced zero");
        settings.UseReviewReference = true;
        var on = ApiPricing.Estimate([apiAlias], settings);
        Check(on.Usd == 0 && on.ReferenceUsd == 1.4m && on.ApiEquivalentUsd == 1.4m && on.Unpriced == 1,
            "Independent 1M input/output Luna scenario is $1.40, excluded from main amount");
        settings.Prices.Add(new("codex-auto-review", 2, 0, 10));
        Check(ApiPricing.Estimate([apiAlias], settings) is { Usd: 0, ReferenceUsd: 12m, BackendUnknown: 1 },
            "Custom arithmetic cannot establish backend identity");
        var free = apiAlias with { Context = new("chatgpt_http", true, "guardian") };
        var inferred = free with { ContextInferred = true };
        var conflict = free with { ContextConflict = true };
        Check(ApiPricing.Estimate([free], settings).FreeReviews == 1, "Explicit policy-qualified evidence remains classified separately");
        Check(ApiPricing.Estimate([inferred, conflict], settings) is { FreeReviews: 0, MissingIdentity: 2, Unpriced: 2 },
            "Legacy thread inference and conflicting sources cannot claim free eligibility");
        var early = free with { At = BillingPolicy.FreeReviewFrom - 1 };
        var missingIdentity = free with { Context = UsageContext.Unknown };
        var model = apiAlias with { Model = "gpt-6.1-terra", Agent = "主会话", Context = UsageContext.Unknown, Input = 1000, Cached = 500, Output = 100 };
        Check(ApiPricing.Estimate([model], settings).Usd == .001025m, "1/.05/5 per million with cache included in input; reasoning not added");
        var missingPrice = model with { Model = "unknown-backend" };
        var missingUsage = model with { Cached = null };
        var total = ApiPricing.Estimate([early, missingIdentity, apiAlias, missingPrice, missingUsage], settings);
        Check(total.Unpriced == 5 && total.HistoricalPolicyUnknown == 1 && total.MissingIdentity == 1 && total.BackendUnknown == 1
            && total.MissingPrice == 1 && total.MissingUsage == 1, "Every unpriced record receives an explicit exclusive reason");
        Check(total == new[] { early, missingIdentity, apiAlias, missingPrice, missingUsage }.Select(e => ApiPricing.Estimate([e], settings))
            .Aggregate(CostSummary.Empty, (sum, next) => sum.Plus(next)), "Grouped summaries preserve all quality counters");
        Check(ApiPricing.Estimate([model with { CacheWriteInput = 10 }], settings).ConditionalPricing == 1, "Observed cache writes disclose incomplete price conditions");
        Check(ApiPricing.Estimate([apiAlias with { At = DateTimeOffset.Parse("2026-01-01Z").ToUnixTimeMilliseconds() }], settings).ReferenceUsd == 12m,
            "Scenario is explicit current price, no invented historical switch");
        Console.WriteLine($"PASS: {checks} policy optimization assertions.");
    }
}
