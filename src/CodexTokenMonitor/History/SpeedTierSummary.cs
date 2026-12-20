using System.Globalization;

namespace CodexTokenMonitor.History;

internal readonly record struct SpeedTierUsage(int Requests, decimal Tokens)
{
    internal SpeedTierUsage Add(UsageEntry entry) => new(Requests + 1, Tokens + entry.Total);
}

internal sealed class SpeedTierSummary
{
    // The model pages linked by these built-in prices specify Fast = 2 × Standard.
    private static readonly Dictionary<string, ModelPrice> FastPrices = ApiPricing.Defaults
        .Where(p => p.Model is "gpt-6.3-astra" or "gpt-6.2-astra" or "gpt-6.2-sol")
        .ToDictionary(p => p.Model, StringComparer.OrdinalIgnoreCase);

    internal SpeedTierUsage Fast { get; private set; }
    internal SpeedTierUsage Standard { get; private set; }
    internal SpeedTierUsage Unknown { get; private set; }
    internal int TotalRequests => Fast.Requests + Standard.Requests + Unknown.Requests;
    internal SpeedTierUsage EstimatedStandard => new(Standard.Requests + Unknown.Requests, Standard.Tokens + Unknown.Tokens);
    internal string FastRequestShare => Share(Fast.Requests, TotalRequests);
    internal string StandardRequestShare => Share(EstimatedStandard.Requests, TotalRequests);
    internal int PricedFast { get; private set; }
    internal int AssumedNoCacheWrite { get; private set; }
    internal int FreeFast { get; private set; }
    internal int UnpricedModel { get; private set; }
    internal int UnpricedReview { get; private set; }
    internal int UnpricedCacheWrite { get; private set; }
    internal int UnpricedUsage { get; private set; }
    internal decimal PremiumUsd { get; private set; }

    internal static SpeedTierSummary Build(IEnumerable<UsageEntry> selected, bool treatAllReviewFree)
    {
        var summary = new SpeedTierSummary();
        foreach (var entry in selected)
        {
            if (entry.IsAntigravity) continue;
            switch (entry.RequestedSpeed)
            {
                case RequestedSpeed.Fast:
                    summary.Fast = summary.Fast.Add(entry);
                    summary.PriceFast(entry, treatAllReviewFree);
                    break;
                case RequestedSpeed.Standard:
                    summary.Standard = summary.Standard.Add(entry);
                    break;
                default:
                    summary.Unknown = summary.Unknown.Add(entry);
                    break;
            }
        }
        return summary;
    }

    private void PriceFast(UsageEntry entry, bool treatAllReviewFree)
    {
        var kind = BillingPolicy.Classify(entry);
        if (kind == ChargeKind.FreeReview || (kind == ChargeKind.ReviewUnknown && treatAllReviewFree))
        {
            FreeFast++;
            return;
        }
        if (kind == ChargeKind.ReviewUnknown) { UnpricedReview++; return; }
        if (!FastPrices.TryGetValue(entry.Model, out var price)) { UnpricedModel++; return; }
        if (entry.UsageConflict || entry.Input is not long input || entry.Cached is not long cached ||
            entry.Output is not long output || input < 0 || cached < 0 || cached > input || output < 0 || entry.CacheWriteInput < 0)
        {
            UnpricedUsage++;
            return;
        }
        // A known write needs its retention to be priced. Older logs may omit the field entirely.
        if (entry.CacheWriteInput > 0) { UnpricedCacheWrite++; return; }
        if (entry.CacheWriteInput is null) AssumedNoCacheWrite++;

        bool longContext = input > 272_000;
        decimal inputUsd = (input - cached) * price.Input + cached * price.Cached;
        decimal outputUsd = output * price.Output;
        decimal standardUsd = (inputUsd * (longContext ? 2m : 1m) + outputUsd * (longContext ? 1.5m : 1m)) / 1_000_000m;
        // Fast − Standard equals one Standard charge at the same context length.
        PremiumUsd += standardUsd;
        PricedFast++;
    }

    internal string Describe()
    {
        if (TotalRequests == 0) return "当前筛选范围内没有 Codex 请求。";
        int identified = Fast.Requests + Standard.Requests;
        var standard = EstimatedStandard;
        string text = $"占全部 Codex 请求　Fast {FastRequestShare} · 标准 {StandardRequestShare}"
            + $"\nFast　{Fast.Requests:N0} 次 / {Fast.Tokens:N0} Token"
            + $"\n标准合计　{standard.Requests:N0} 次 / {standard.Tokens:N0} Token"
            + $"\n　已识别为标准　{Standard.Requests:N0} 次 / {Standard.Tokens:N0} Token"
            + $"\n　未识别，按标准估算　{Unknown.Requests:N0} 次 / {Unknown.Tokens:N0} Token"
            + $"\n本地记录已识别 {identified:N0} / {TotalRequests:N0} 次 Codex 请求。服务端实际档位可能不同。";
        if (Fast.Requests == 0) return text;

        string usd = PremiumUsd.ToString("0.00######", CultureInfo.InvariantCulture);
        text += "\nFast 相比普通的 API 等值加价　" + (PricedFast + FreeFast == 0 ? "未估" : $"USD {usd}")
            + $"（已估 {PricedFast:N0} 次，按免费审批处理 {FreeFast:N0} 次）。";
        if (AssumedNoCacheWrite > 0)
            text += $"\n其中 {AssumedNoCacheWrite:N0} 次缺少缓存写入字段，按无单列缓存写入费估算。";
        if (PricedFast + FreeFast < Fast.Requests)
            text += $"\n未估 {Fast.Requests - PricedFast - FreeFast:N0} 次：无对应 Fast 价 {UnpricedModel:N0}，缓存写入条件不明 {UnpricedCacheWrite:N0}，用量缺失或冲突 {UnpricedUsage:N0}，审批计费未知 {UnpricedReview:N0}。";
        return text + "\n按 GPT-6.3 Astra / GPT-6.2 Astra & Sol 官方 API 价估算，相同用量与上下文长度下 Fast 的价格为普通的 2 倍。套餐实际扣额以账号用量为准。";
    }

    private static string Share(decimal part, decimal whole) =>
        whole == 0 ? "—" : (part * 100 / whole).ToString("0.#", CultureInfo.CurrentCulture) + "%";
}
