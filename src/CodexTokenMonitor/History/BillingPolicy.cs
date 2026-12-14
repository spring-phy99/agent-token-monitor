namespace CodexTokenMonitor.History;

public enum ChargeKind { ModelEstimate, FreeReview, ReviewUnknown }

public static class BillingPolicy
{
    public const string Version = "2026-10-29.2";
    public const string Source = "https://help.openai.com/en/articles/12642688-using-credits-for-flexible-usage-in-chatgpt-personal-plans";
    // Conservative historical boundary: first full UTC day after the October 6 announcement.
    // The announcement time is not proof of the exact billing rollout time on that day.
    public static readonly long FreeReviewFrom = DateTimeOffset.Parse("2026-10-07T00:00:00Z").ToUnixTimeMilliseconds();
    public static bool IsReview(UsageEntry entry) => !entry.IsAntigravity
        && (entry.Model.Equals("codex-auto-review", StringComparison.OrdinalIgnoreCase)
            || entry.Context.AgentKind.Equals("guardian", StringComparison.OrdinalIgnoreCase));
    public static ChargeKind Classify(UsageEntry entry)
    {
        if (!IsReview(entry)) return ChargeKind.ModelEstimate;
        if (entry.ContextInferred || entry.ContextConflict) return ChargeKind.ReviewUnknown;
        bool officialProvider = entry.Context.Provider is "" or "openai" or "chatgpt" or "chatgpt_http";
        if (officialProvider && entry.Context.ChatGptAccount == true && entry.At >= FreeReviewFrom) return ChargeKind.FreeReview;
        // A role/alias is not a confirmed backend SKU, even on the API path.
        if (entry.Context.ChatGptAccount == false && entry.Context.Provider == "openai"
            && !entry.Model.Equals("codex-auto-review", StringComparison.OrdinalIgnoreCase)) return ChargeKind.ModelEstimate;
        return ChargeKind.ReviewUnknown;
    }
    public static string Status(UsageEntry entry) => Classify(entry) switch
    {
        ChargeKind.FreeReview => "免费审批（不占套餐额度）",
        ChargeKind.ReviewUnknown => "审批计费未知",
        _ => "模型费用估算（非账单）"
    };
    public static string Evidence(UsageEntry entry) => entry.ContextConflict ? "来源身份依据冲突；未认定免费或收费"
        : entry.ContextInferred ? "旧版会话级身份推断，等待原始记录复核；未认定免费或收费"
        : !IsReview(entry) ? "按日志模型与本地单价估算"
        : Classify(entry) == ChargeKind.FreeReview ? entry.Evidence.StartsWith("实时", StringComparison.Ordinal)
            ? "实时事件 ChatGPT 身份标记 + 免费政策日期；未保存账号 ID"
            : "创建会话的 ChatGPT 账号标记 + 免费政策日期；未保存账号 ID"
        : entry.Context.ChatGptAccount == true ? "早于免费政策保守边界或缺少完成时间；不追溯认定免费"
        : entry.Model.Equals("codex-auto-review", StringComparison.OrdinalIgnoreCase) && entry.Context.ChatGptAccount == false
            ? "API 身份已记录，但 auto-review 不是可确认的后端型号；仅可选择情景参考"
        : entry.Context.ChatGptAccount == false && entry.Context.Provider == "openai" ? entry.Evidence.StartsWith("实时", StringComparison.Ordinal)
            ? "实时事件 API 身份标记；按模型单价参考计价"
            : "会话明确无 ChatGPT 创建账号标记；OpenAI API 路径参考计价"
        : "缺少可确认的历史登录依据；未读取当前凭据推断历史";
}
