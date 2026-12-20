using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

internal static class SpeedTierSummaryTests
{
    internal static void Run()
    {
        static void Check(bool value, string why)
        {
            if (!value) throw new InvalidOperationException("Fast 统计：" + why);
        }

        var fast = new UsageEntry("fast", "thread", null, "主会话", BillingPolicy.FreeReviewFrom,
            "gpt-6.2-astra", "project", 272_000, 200_000, 1_000, 400, "逐请求记录")
        { RequestedSpeed = RequestedSpeed.Fast, CacheWriteInput = 0 };
        var standard = fast with { RequestedSpeed = RequestedSpeed.Standard, Input = 30, Cached = 12, Output = 20 };
        var unknown = standard with { RequestedSpeed = RequestedSpeed.Unknown };
        var antigravity = fast with { Context = new(AntigravityDbReader.ProviderName) };
        var mixed = SpeedTierSummary.Build([fast, standard, unknown, antigravity], false);
        Check(mixed.Fast == new SpeedTierUsage(1, 273_000) && mixed.Standard == new SpeedTierUsage(1, 50)
            && mixed.Unknown == new SpeedTierUsage(1, 50) && mixed.TotalRequests == 3, "排除 Antigravity，推理与缓存子集不重复计入 Token");
        Check(mixed.PricedFast == 1 && mixed.PremiumUsd == .696m, "272000 输入走短上下文，缓存按读价，普通和未知请求均不加价");
        var detail = mixed.Describe();
        Check(mixed.EstimatedStandard == new SpeedTierUsage(2, 100) &&
            detail.Contains($"Fast {33.3m:0.#}% · 标准 {66.7m:0.#}%") && detail.Contains("已识别 2 / 3") &&
            detail.Contains("已识别为标准　1 次 / 50 Token") && detail.Contains("未识别，按标准估算　1 次 / 50 Token"),
            "以全部 Codex 请求为分母，将未识别用量按标准估算，同时能查到两者的次数和 Token");
        var longRequest = fast with { Input = 272_001 };
        var longResult = SpeedTierSummary.Build([longRequest], false);
        Check(longResult.PremiumUsd == 1.372016m, "超过门槛后对整笔输入、缓存读和输出分别应用长上下文单价");
        var sol = SpeedTierSummary.Build([fast with { Model = "GPT-6.2-SOL" }], false);
        Check(sol.PremiumUsd == .174m, "Sol 使用独立的官方价格，接受大小写差异");
        var astra63 = SpeedTierSummary.Build([fast with { Model = "gpt-6.3-astra" }], false);
        var astra63Long = SpeedTierSummary.Build([longRequest with { Model = "gpt-6.3-astra" }], false);
        Check(astra63.PremiumUsd == .696m && astra63Long.PremiumUsd == 1.372016m, "GPT-6.3 Astra 支持短上下文与长上下文 Fast 加价估算");

        var free = fast with { Model = "codex-auto-review", Context = new("chatgpt_http", true, "guardian") };
        var possibleReview = free with { Context = UsageContext.Unknown };
        var incomplete = SpeedTierSummary.Build([free, possibleReview, fast with { Model = "other" }, fast with { CacheWriteInput = 20 },
            fast with { CacheWriteInput = null }, fast with { UsageConflict = true }, fast with { Cached = null },
            fast with { Cached = 272_100 }], false);
        Check(incomplete.Fast.Requests == 8 && incomplete.FreeFast == 1 && incomplete.PricedFast == 1
            && incomplete.AssumedNoCacheWrite == 1 && incomplete.UnpricedModel == 1 && incomplete.UnpricedCacheWrite == 1
            && incomplete.UnpricedReview == 1 && incomplete.UnpricedUsage == 3 && incomplete.PremiumUsd == .696m,
            "单列免费审批、有条件的估算与四类未估原因");
        Check(incomplete.Describe().Contains("1 次缺少缓存写入字段") && incomplete.Describe().Contains("服务端实际档位可能不同"),
            "展示估算条件以及请求档位的证据边界");
        var assumedFree = SpeedTierSummary.Build([possibleReview], true);
        Check(assumedFree.FreeFast == 1 && assumedFree.PremiumUsd == 0, "遵循用户的审批免费设定");
        Check(SpeedTierSummary.Build([fast with { Model = "unsupported" }], false).Describe().Contains("加价　未估"),
            "所有 Fast 均缺价时显示未估");
        Check(SpeedTierSummary.Build([antigravity], false).Describe().Contains("没有 Codex 请求"),
            "仅查看 Antigravity 时给出真实空状态");
        var unmarked = SpeedTierSummary.Build([unknown], false);
        Check(unmarked.Describe().Contains("Fast 0% · 标准 100%") && unmarked.Standard.Requests == 0 &&
            unmarked.EstimatedStandard == unmarked.Unknown && unmarked.PremiumUsd == 0 && unmarked.PricedFast == 0,
            "全未识别时全部按标准估算，维持原始档位并且不加收 Fast 等值费用");
    }
}
