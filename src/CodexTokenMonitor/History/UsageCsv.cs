using System.Globalization;

namespace CodexTokenMonitor.History;

public static class UsageCsv
{
    public static void Details(TextWriter writer, IEnumerable<UsageEntry> entries, HistorySettings settings)
    {
        writer.WriteLine("北京时间,项目,工作目录,日志模型,会话ID,父会话ID,类别,输入,缓存输入,输出,推理,总Token,记录来源,费用估算USD,已计价请求,未计价请求,单价核对日期,其中参考映射请求,其中API参考映射USD,统计日期,计费状态,计费依据,模型提供方,ChatGPT身份标记,代理类型,参考计价模型,API等价参考USD,免费审批请求,免费审批Token,审批计费未知请求,计费规则版本,计费规则来源,响应ID,缓存写入输入,身份推断,身份冲突,用量冲突,工具,推理档位");
        foreach (var e in entries)
        {
            var c = ApiPricing.Estimate([e], settings);
            Row(writer, e.At is long at ? DateTimeOffset.FromUnixTimeMilliseconds(at).ToOffset(TimeSpan.FromHours(8)).ToString("o") : "",
                settings.ProjectName(e.Project), e.Project, e.Model, e.ThreadId, e.ParentId, e.Agent, e.Input, e.Cached, e.Output,
                e.Reasoning, e.Total, e.Evidence, c.Unpriced == 0 ? c.Usd : null, c.Priced, c.Unpriced, ApiPricing.VerifiedOn,
                c.ReferencePriced, c.ReferenceUsd, UsageCalendar.StatisticsDay(e.At, settings), BillingPolicy.Status(e), BillingPolicy.Evidence(e),
                e.Context.Provider, e.Context.ChatGptAccount is bool account ? account ? "有" : "无" : "未知", e.Context.AgentKind,
                ApiPricing.ReferenceModel(e, settings), c.ApiEquivalentUnpriced == 0 ? c.ApiEquivalentUsd : null,
                c.FreeReviews, c.FreeReviewTokens, c.ReviewUnknown, BillingPolicy.Version, BillingPolicy.Source,
                e.ResponseId, e.CacheWriteInput, e.ContextInferred, e.ContextConflict, e.UsageConflict, e.ToolName, e.Effort);
        }
    }
    public static void Daily(TextWriter writer, IEnumerable<DailyUsage> days)
    {
        writer.WriteLine("日期,请求次数,输入,缓存输入,输出,推理,总Token,记录状态,已计价部分费用估算USD,已计价请求,未计价请求,未计价Token,单价核对日期,其中参考映射请求,其中API参考映射USD,缓存命中率%,缓存有效请求,缓存有效输入,全部处理量API等价参考USD,API参考未计价请求,免费审批请求,免费审批Token,审批计费未知请求,全部审批请求,全部审批Token,计费规则版本,计费规则来源");
        foreach (var d in days)
        {
            var t = d.Totals; var c = d.Cost;
            Row(writer, d.Day, t.Requests, t.Input, t.Cached, t.Output, t.Reasoning, t.Total,
                d.MergedRequests > 0 ? "已合并 " + string.Join("、", d.MergedFromDays) : t.Requests == 0 ? "无本地记录" : "已记录",
                c.Priced == 0 && c.Unpriced > 0 ? null : c.Usd, c.Priced, c.Unpriced, c.UnpricedTokens, ApiPricing.VerifiedOn,
                c.ReferencePriced, c.ReferenceUsd, t.CachePercent, t.CacheRequests, t.CacheEligibleInput, c.ApiEquivalentUsd,
                c.ApiEquivalentUnpriced, c.FreeReviews, c.FreeReviewTokens, c.ReviewUnknown, c.ReviewRequests, c.ReviewTokens,
                BillingPolicy.Version, BillingPolicy.Source);
        }
    }
    private static void Row(TextWriter writer, params object?[] values) => writer.WriteLine(string.Join(',', values.Select(Csv)));
    private static string Csv(object? value)
    {
        string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
        return '"' + text.Replace("\"", "\"\"") + '"';
    }
}
