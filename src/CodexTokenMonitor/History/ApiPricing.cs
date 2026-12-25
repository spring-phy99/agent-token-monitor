using System.Globalization;

namespace CodexTokenMonitor.History;

public sealed record ModelPrice(string Model, decimal Input, decimal Cached, decimal Output, string Source = "用户设置", bool Reference = false)
{
    public bool Valid => Input >= 0 && Cached >= 0 && Output >= 0;
}

public sealed record CostSummary(decimal Usd, int Priced, int Unpriced, decimal UnpricedTokens)
{
    public int ReferencePriced { get; init; }
    public decimal ReferenceUsd { get; init; }
    public int FreeReviews { get; init; }
    public decimal FreeReviewTokens { get; init; }
    public int ReviewUnknown { get; init; }
    public decimal ApiEquivalentUsd { get; init; }
    public int ApiEquivalentUnpriced { get; init; }
    public int ReviewRequests { get; init; }
    public decimal ReviewTokens { get; init; }
    public int MissingIdentity { get; init; }
    public int HistoricalPolicyUnknown { get; init; }
    public int BackendUnknown { get; init; }
    public int MissingPrice { get; init; }
    public int MissingUsage { get; init; }
    public int ConditionalPricing { get; init; }
    public static readonly CostSummary Empty = new(0, 0, 0, 0);
    public CostSummary Plus(CostSummary other) => new(Usd + other.Usd, Priced + other.Priced,
        Unpriced + other.Unpriced, UnpricedTokens + other.UnpricedTokens)
        { ReferencePriced = ReferencePriced + other.ReferencePriced, ReferenceUsd = ReferenceUsd + other.ReferenceUsd,
          FreeReviews = FreeReviews + other.FreeReviews, FreeReviewTokens = FreeReviewTokens + other.FreeReviewTokens,
          ReviewUnknown = ReviewUnknown + other.ReviewUnknown, ApiEquivalentUsd = ApiEquivalentUsd + other.ApiEquivalentUsd,
          ApiEquivalentUnpriced = ApiEquivalentUnpriced + other.ApiEquivalentUnpriced,
          ReviewRequests = ReviewRequests + other.ReviewRequests, ReviewTokens = ReviewTokens + other.ReviewTokens,
          MissingIdentity = MissingIdentity + other.MissingIdentity, HistoricalPolicyUnknown = HistoricalPolicyUnknown + other.HistoricalPolicyUnknown,
          BackendUnknown = BackendUnknown + other.BackendUnknown, MissingPrice = MissingPrice + other.MissingPrice,
          MissingUsage = MissingUsage + other.MissingUsage, ConditionalPricing = ConditionalPricing + other.ConditionalPricing };
    public string Display => Priced == 0 && Unpriced > 0 ? ReviewUnknown == Unpriced ? "计费未知" : "未计价"
        : (Usd is > 0 and < .01m ? "<$0.01" : "$" + Usd.ToString("N2", CultureInfo.InvariantCulture))
          + (FreeReviews > 0 && FreeReviews == Priced && Unpriced == 0 ? " · 免费" : Unpriced > 0 ? " *" : "");
    public string Description => $"已计价 {Priced:N0} 次；未计价 {Unpriced:N0} 次、{UsageDisplay.Tokens(UnpricedTokens)} Token。\n已计价部分 USD {Usd.ToString("0.########", CultureInfo.InvariantCulture)}。\n"
        + $"自动审批 {ReviewRequests:N0} 次 / {UsageDisplay.Tokens(ReviewTokens)} Token；其中免费审批 {FreeReviews:N0} 次 / {UsageDisplay.Tokens(FreeReviewTokens)} Token，费用为 0、不占套餐额度；审批计费未知 {ReviewUnknown:N0} 次。\n"
        + $"全部处理量的 API 等价参考 USD {ApiEquivalentUsd:0.########}（未覆盖 {ApiEquivalentUnpriced:N0} 次），与上方费用分开，不计作实际账单。\n"
        + (ReferencePriced > 0 ? $"情景参考 {ReferencePriced:N0} 次 / USD {ReferenceUsd:0.########}；auto-review 默认假设 GPT-5.6 Luna，实际后端模型未知；不表示历史型号切换。用户价也仅为参考，不能确定身份或免费资格。\n" : "")
        + $"未计价原因：身份依据不足 {MissingIdentity:N0}；历史政策/完成时间未知 {HistoricalPolicyUnknown:N0}；后端型号未知 {BackendUnknown:N0}；缺有效单价 {MissingPrice:N0}；缺有效用量 {MissingUsage:N0}。\n"
        + $"需要额外计价条件的记录 {ConditionalPricing:N0} 次（长输入或缓存写入）；当前仍是基础价情景。\n"
        + $"规则版本 {BillingPolicy.Version}；2026-10-07 UTC 是本地保守边界，并非官方已证实的生效时刻；更早记录保持未知。依据：{BillingPolicy.Source}\n"
        + $"{ApiPricing.EstimateBasis}\n{ApiPricing.UnmodeledAdjustments}\n未计价可能因为缺少本地单价或用量字段；不代表费用为零。";
}

public static class ApiPricing
{
    public const string VerifiedOn = "2026-12-20";
    public const string EstimateBasis = "按当前 Standard 短上下文基础价重新估算，用户单价优先；排除按本地政策识别的免费审批。情景参考单列；均非实付账单、历史成交价或订阅配额。";
    public const string UnmodeledAdjustments = "Fast 与普通请求都按实际 Token 统计。主看板费用估算未计入速度档位、API 长上下文、缓存写入时长、地区或工具附加费。可在统计详情查看 Fast 的 API 等值加价。";
    public static IReadOnlyList<ModelPrice> Defaults { get; } = Array.AsReadOnly(new ModelPrice[]
    {
        new("gpt-6.3-astra", 8m, .4m, 40m, "https://developers.openai.com/api/docs/models/gpt-6.3-astra"),
        new("gpt-6.2-astra", 8m, .4m, 40m, "https://developers.openai.com/api/docs/models/gpt-6.2-astra"),
        new("gpt-6.2-sol", 2m, .1m, 10m, "https://developers.openai.com/api/docs/models/gpt-6.2-sol"),
        new("gpt-6-astra", 10m, 1m, 50m, "https://developers.openai.com/api/docs/pricing"),
        new("gpt-6.1-sol", 2m, .1m, 10m, "https://developers.openai.com/api/docs/pricing"),
        new("gpt-6.1-terra", 1m, .05m, 5m, "https://developers.openai.com/api/docs/pricing"),
        new("gpt-6-sol", 2m, .2m, 10m, "https://developers.openai.com/api/docs/models/gpt-6-sol"),
        new("gpt-6-luna", .1m, .01m, .5m, "https://developers.openai.com/api/docs/pricing"),
        new("gpt-5.6-sol", 4m, .4m, 20m, "https://developers.openai.com/api/docs/pricing"),
        new("gpt-5.6-terra", 2m, .2m, 12m, "https://developers.openai.com/api/docs/models/gpt-5.6-terra"),
        new("gpt-5.6-luna", .2m, .02m, 1.2m, "https://developers.openai.com/api/docs/models/gpt-5.6-luna"),
        new("codex-auto-review", .2m, .02m, 1.2m, "可选情景：假设使用 gpt-5.6-luna；不是实际或历史后端型号。", Reference: true),
        new("gpt-5.5", 5m, .5m, 30m, "https://developers.openai.com/api/docs/models/gpt-5.5"),
        new("gpt-5.4", 2.5m, .25m, 15m, "https://developers.openai.com/api/docs/models/gpt-5.4"),
        new("gpt-5.3-codex", 1.75m, .175m, 14m, "https://developers.openai.com/api/docs/models/gpt-5.3-codex"),
        new("gpt-5", 1.25m, .125m, 10m, "https://developers.openai.com/api/docs/models/gpt-5"),
        new("gemini-4-carbon", 4m, .2m, 20m, "https://ai.google.dev/gemini-api/docs/pricing"),
        new("gemini-4-neon", 3m, .15m, 15m, "https://ai.google.dev/gemini-api/docs/pricing"),
        new("gemini-helium", 1.5m, .075m, 7.5m, "https://ai.google.dev/gemini-api/docs/pricing"),
        new("gemini-4-hydrogen", 1.5m, .075m, 7.5m, "https://ai.google.dev/gemini-api/docs/pricing"),
        new("claude-opus-5-5", 4m, .2m, 20m, "https://docs.anthropic.com/en/docs/about-claude/pricing"),
        new("claude-sonnet-5-5", 2m, .1m, 10m, "https://docs.anthropic.com/en/docs/about-claude/pricing"),

        // WorkBuddy / third-party models (public official USD API reference rates)
        new("deepseek-v4.1-flash", .15m, .003m, .60m, "https://api-docs.deepseek.com/quick_start/pricing"),
        new("glm-5.3-flash", .15m, .03m, .50m, "https://docs.z.ai/guides/overview/pricing"),
        new("hy4-preview", .83m, .04m, 2.50m, "https://cloud.tencent.com/document/product/1729/97731"),
        new("hy4", .83m, .04m, 2.50m, "https://cloud.tencent.com/document/product/1729/97731"),
        new("hy4-free", .83m, .04m, 2.50m, "https://cloud.tencent.com/document/product/1729/97731"),
        new("hy4-flash-free", .07m, .07m, .28m, "https://cloud.tencent.com/document/product/1729/97731"),
        new("hy4.1-flash-free", .07m, .07m, .28m, "https://cloud.tencent.com/document/product/1729/97731"),
        new("step-5-preview", 1m, .10m, 2.70m, "https://platform.stepfun.com/docs/pricing/details"),
        new("minimax-m4", .80m, .05m, 3.10m, "https://platform.minimax.io/docs/pricing/pay-as-you-go"),
        new("kimi-k3.2-flash", .30m, .006m, 1.20m, "https://platform.moonshot.ai/docs/pricing/chat")
    });

    public static ModelPrice? Find(string model, HistorySettings settings)
    {
        foreach (var price in settings.Prices) if (price.Model.Equals(model, StringComparison.OrdinalIgnoreCase))
            return model.Equals("codex-auto-review", StringComparison.OrdinalIgnoreCase) ? price with { Reference = true } : price;
        foreach (var price in Defaults) if (price.Model.Equals(model, StringComparison.OrdinalIgnoreCase)) return price.Reference && !settings.UseReviewReference ? null : price;
        return null;
    }

    public static string ReferenceModel(UsageEntry entry, HistorySettings settings)
    {
        if (settings.Prices.Any(p => p.Model.Equals(entry.Model, StringComparison.OrdinalIgnoreCase))) return "用户指定：" + entry.Model;
        if (!entry.Model.Equals("codex-auto-review", StringComparison.OrdinalIgnoreCase)) return entry.Model;
        return settings.UseReviewReference ? "假设 gpt-5.6-luna（非实际型号）" : "未启用情景参考";
    }
    internal sealed class PriceLookup(HistorySettings settings)
    {
        private readonly Dictionary<string, ModelPrice?> cache = new(StringComparer.OrdinalIgnoreCase);
        internal bool TreatAllReviewFree => settings.TreatAllReviewFree;

        internal ModelPrice? Get(string model)
        {
            if (cache.TryGetValue(model, out var price)) return price;
            price = Find(model, settings);
            cache.Add(model, price);
            return price;
        }
    }

    internal struct CostAccumulator
    {
        private decimal usd, unpricedTokens, referenceUsd, equivalent, freeTokens, reviewTokens;
        private int priced, unpriced, referencePriced, free, reviewUnknown, equivalentUnpriced, reviews;
        private int missingIdentity, historicalPolicyUnknown, backendUnknown, missingPrice, missingUsage, conditional;

        internal void Add(UsageEntry entry, PriceLookup prices)
        {
            var kind = BillingPolicy.Classify(entry);
            if (kind == ChargeKind.ReviewUnknown && prices.TreatAllReviewFree) kind = ChargeKind.FreeReview;
            if (BillingPolicy.IsReview(entry)) { reviews++; reviewTokens += entry.Total; }
            var price = prices.Get(entry.Model);
            if (entry.Input > 272_000 || entry.CacheWriteInput > 0) conditional++;
            decimal? amount = null;
            if (!entry.UsageConflict && entry.Input is long input && entry.Cached is long cached
                && entry.Output is long output && input >= 0 && cached >= 0 && cached <= input && output >= 0)
            {
                if (input == 0 && output == 0) amount = 0;
                else if (price is { Valid: true })
                    amount = ((decimal)(input - cached) * price.Input + (decimal)cached * price.Cached + (decimal)output * price.Output) / 1_000_000m;
            }
            if (amount.HasValue)
            {
                equivalent += amount.Value;
                if (price?.Reference == true) { referencePriced++; referenceUsd += amount.Value; }
            }
            else equivalentUnpriced++;
            if (kind == ChargeKind.FreeReview) { free++; freeTokens += entry.Total; priced++; return; }
            if (kind == ChargeKind.ReviewUnknown)
            {
                reviewUnknown++; unpriced++; unpricedTokens += entry.Total;
                if (entry.ContextInferred || entry.ContextConflict || entry.Context.ChatGptAccount is null || entry.Context.Provider is not ("" or "openai" or "chatgpt" or "chatgpt_http")) missingIdentity++;
                else if (entry.Context.ChatGptAccount == true) historicalPolicyUnknown++;
                else backendUnknown++;
                return;
            }
            if (price?.Reference == true) { backendUnknown++; unpriced++; unpricedTokens += entry.Total; return; }
            if (!amount.HasValue)
            {
                unpriced++; unpricedTokens += entry.Total;
                if (entry.UsageConflict || entry.Input is null || entry.Cached is null || entry.Output is null || entry.Cached > entry.Input
                    || entry.Input < 0 || entry.Cached < 0 || entry.Output < 0) missingUsage++;
                else missingPrice++;
                return;
            }
            usd += amount.Value; priced++;
        }

        internal readonly CostSummary Build() => priced == 0 && unpriced == 0
            ? CostSummary.Empty
            : new(usd, priced, unpriced, unpricedTokens)
            {
                ReferencePriced = referencePriced, ReferenceUsd = referenceUsd,
                FreeReviews = free, FreeReviewTokens = freeTokens, ReviewUnknown = reviewUnknown,
                ApiEquivalentUsd = equivalent, ApiEquivalentUnpriced = equivalentUnpriced, ReviewRequests = reviews, ReviewTokens = reviewTokens,
                MissingIdentity = missingIdentity, HistoricalPolicyUnknown = historicalPolicyUnknown, BackendUnknown = backendUnknown,
                MissingPrice = missingPrice, MissingUsage = missingUsage, ConditionalPricing = conditional
            };
    }

    public static CostSummary Estimate(IEnumerable<UsageEntry> entries, HistorySettings settings)
    {
        var prices = new PriceLookup(settings);
        var acc = new CostAccumulator();
        foreach (var entry in entries) acc.Add(entry, prices);
        return acc.Build();
    }
}
