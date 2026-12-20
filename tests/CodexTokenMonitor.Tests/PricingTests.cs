using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class PricingTests
{
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Pricing/display: " + why); }
        var settings = new HistorySettings();
        var known = new UsageEntry("one", "parent", null, "主会话", DateTimeOffset.Parse("2026-10-19T12:00:00Z").ToUnixTimeMilliseconds(), "gpt-6.1-sol", "demo", 1_000_000, 800_000, 100_000, 40_000, "native");
        var unknown = known with { Id = "unknown", ThreadId = "child", ParentId = "parent", Model = "private-unpriced" };
        var cost = ApiPricing.Estimate([known], settings);
        Check(cost.Usd == 1.48m && cost.Priced == 1 && cost.Unpriced == 0, "Separate cached-input price, do not add reasoning again");
        Check(ApiPricing.Estimate([known with { Reasoning = 99999 }], settings).Usd == cost.Usd, "Reasoning remains an output subset");
        Check(ApiPricing.Estimate([known with { Model = "gpt-6-astra" }, known], settings).Usd == 9.28m, "Mixed models are priced per request");
        var shortContext = known with { Input = 1000, Cached = 500, Output = 100, Reasoning = 20 };
        Check(ApiPricing.Estimate([shortContext with { Model = "gpt-6.3-astra" }], settings).Usd == .0082m
            && ApiPricing.Estimate([shortContext with { Model = "gpt-6.2-astra" }], settings).Usd == .0082m
            && ApiPricing.Estimate([shortContext with { Model = "gpt-6.2-sol" }], settings).Usd == .00205m, "GPT-6.3 and GPT-6.2 Standard short-context rates");
        Check(ApiPricing.Estimate([shortContext with { Model = "gemini-helium" }], settings).Usd == .0015375m
            && ApiPricing.Estimate([shortContext with { Model = "gemini-4-carbon" }], settings).Usd == .0041m, "Gemini Helium and Carbon paid-tier rates");
        Check(CodexTokenMonitor.Core.AntigravityPaths.NormalizeModelAndEffort("gemini-helium-tiered-high", "Gemini Helium (High)") == ("gemini-helium", "high")
            && CodexTokenMonitor.Core.AntigravityPaths.NormalizeModelAndEffort("gemini-4-helium-xhigh", null) == ("gemini-helium", "xhigh")
            && CodexTokenMonitor.Core.AntigravityPaths.NormalizeModelAndEffort("", "Gemini Helium (Medium)") == ("gemini-helium", "medium")
            && CodexTokenMonitor.Core.AntigravityPaths.NormalizeModelAndEffort("", "Gemini Carbon (High)") == ("gemini-4-carbon", "high")
            && CodexTokenMonitor.Core.AntigravityPaths.NormalizeModelAndEffort("", "Gemini Neon (High)") == ("gemini-4-neon", "high"),
            "Antigravity Helium, Carbon and short-label Gemini names normalize to priced base slugs");
        var partial = ApiPricing.Estimate([known, unknown], settings);
        Check(partial.Usd == 1.48m && partial.Unpriced == 1 && partial.UnpricedTokens == 1_100_000 && partial.Display.EndsWith("*"), "Partial coverage is explicit");
        Check(ApiPricing.Estimate([unknown], settings).Display == "未计价", "Unknown model is not zero cost");
        Check(ApiPricing.Estimate([known with { Cached = null }], settings).Unpriced == 1, "Missing cache split is not invented");
        Check(ApiPricing.Estimate([known with { Cached = 1_000_001 }], settings).Unpriced == 1, "Invalid cache split is not priced");
        Check(ApiPricing.Estimate([known with { Input = 0, Cached = 0, Output = 0 }], settings) == new CostSummary(0, 1, 0, 0), "Recorded zero usage is valid");
        Check(ApiPricing.Estimate([known with { Model = "gpt-6.1-sol-internal" }], settings).Unpriced == 1, "Never guess internal suffix aliases");
        settings.Prices.Add(new("private-unpriced", 1m, .5m, 2m));
        Check(ApiPricing.Estimate([unknown], settings).Usd == .8m, "Explicit local override for unknown model");
        settings.Prices.Add(new("gpt-6.1-sol", 0m, 0m, 0m));
        Check(ApiPricing.Estimate([known], settings).Usd == 0 && ApiPricing.Estimate([known], settings).Priced == 1, "A user-set zero rate remains priced");
        settings.Prices.Clear();
        var tiny = known with { Input = 1, Cached = 0, Output = 0 };
        Check(ApiPricing.Estimate(Enumerable.Repeat(tiny, 1000), settings).Usd == .002m, "Sum full precision before rounding for display");
        Check(ApiPricing.Estimate([tiny], settings).Display == "<$0.01", "Sub-cent estimates do not look free");
        var days = HistoryQuery.Daily([known, unknown], "2026-10-19", "2026-10-20", settings);
        Check(days[0].Cost == partial && days[1].Cost == CostSummary.Empty, "Daily costs and no-record calendar days");
        var tree = HistoryQuery.Sessions([known, unknown], [known, unknown], settings);
        Check(tree[0].OwnCost.Usd == 1.48m && tree[0].SubtreeCost.Unpriced == 1 && tree[1].OwnCost.Unpriced == 1, "Own and subtree costs retain distinct coverage");
        settings.CompactNumbers = false; settings.Prices.Add(new("example", 2m, .2m, 10m)); settings.Projects.Add(new("demo", "项目"));
        string directory = Path.Combine(root, "artifacts/tests/pricing-" + Guid.NewGuid().ToString("N")); settings.Save(directory);
        var saved = HistorySettings.Load(directory);
        Check(!saved.CompactNumbers && saved.Prices.Single().Input == 2m && saved.Projects.Single().Name == "项目", "Display and pricing preferences persist with existing settings");
        foreach (var (number, expected) in new (decimal, string)[] { (0, "0"), (9999, "9,999"), (10000, "1 万"), (4517482, "451.75 万"), (2132770997, "21.33 亿"), (-4517482, "-451.75 万"), (99999949, "9999.99 万"), (99999950, "1 亿"), (1000000000000, "10000 亿") })
            Check(UsageDisplay.Number(number) == expected, $"Compact number {number} => {expected}");
        Check(UsageDisplay.Number(4517482, false) == "4,517,482", "Exact mode retains every digit");
        Check(UsageDisplay.Tokens(3300) == "3,300" && UsageDisplay.Tokens(1) == "1" && UsageDisplay.Tokens(0) == "0", "Small token quantities retain readable integer values");
        var review = known with { Model = "codex-auto-review" };
        var reference = ApiPricing.Estimate([review], new() { UseReviewReference = true });
        Check(reference.Usd == 0 && reference.ApiEquivalentUsd == .176m && reference.ReferenceUsd == .176m && reference.ReferencePriced == 1 && reference.ReviewUnknown == 1 && reference.Unpriced == 1 && reference.Description.Contains("实际后端模型未知"), "Unknown historical authentication retains API reference separately, without pretending it was free or billed");
        var disabled = new HistorySettings { UseReviewReference = false };
        Check(ApiPricing.Estimate([review], disabled).Unpriced == 1, "Reference estimation can be disabled without treating its price as zero");
        disabled.Prices.Add(new("codex-auto-review", 2m, .2m, 12m));
        var apiReview = review with { Context = new("openai", false, "guardian") };
        Check(ApiPricing.Estimate([apiReview], disabled).Usd == 0 && ApiPricing.Estimate([apiReview], disabled).ReferenceUsd == 1.76m
            && ApiPricing.Estimate([apiReview], disabled).BackendUnknown == 1, "Explicit alias price remains a scenario: API authentication does not identify a backend SKU");
        Check(ApiPricing.Estimate([known with { Model = "gpt-5.6-terra" }], new()).Usd == 1.76m && ApiPricing.Estimate([known with { Model = "gpt-5.6-luna" }], new()).Usd == .176m, "Official Terra and Luna prices fill previously missing models");
        Check(ApiPricing.Estimate([unknown with { Input = 0, Cached = 0, Output = 0 }], new()).Unpriced == 0, "Known zero tokens need no model rate for their zero token cost");
        Check(reference.Plus(reference).ReferencePriced == 2 && reference.Plus(reference).ReferenceUsd == .352m, "Reference coverage survives aggregation");
        foreach (decimal maximum in new decimal[] { 0, 3300, 90000000, 284000000, 583000000 })
        {
            var (step, intervals) = UsageDisplay.AxisScale(maximum);
            Check(step * intervals >= maximum && intervals is >= 1 and <= 5 && Enumerable.Range(0, intervals + 1).All(i => !UsageDisplay.Axis(step * i, maximum).Contains('.')), "Chart scale uses an enclosing domain with integer tick labels");
        }
        Console.WriteLine($"PASS: {checks} pricing/display assertions (independent arithmetic, coverage, scope, persistence, unit boundaries).");
    }
}
