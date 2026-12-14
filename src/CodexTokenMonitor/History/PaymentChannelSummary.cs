using System.Globalization;
using System.Text;

namespace CodexTokenMonitor.History;

internal static class PaymentChannelSummary
{
    internal static string Label(PaymentChannel channel) => channel switch
    {
        PaymentChannel.ChatGpt => "ChatGPT 登录",
        PaymentChannel.ApiKey => "API Key",
        _ => "渠道未知"
    };

    internal static string Describe(UsageEntry[] selected, HistorySettings settings)
    {
        var channels = selected.Where(e => !e.IsAntigravity).ToLookup(e => e.PaymentChannel);
        if (channels.Count == 0) return "当前筛选范围内没有 Codex 请求。";

        var text = new StringBuilder();
        foreach (var channel in new[] { PaymentChannel.ChatGpt, PaymentChannel.ApiKey, PaymentChannel.Unknown })
        {
            var entries = channels[channel];
            var totals = UsageTotals.Of(entries);
            var cost = ApiPricing.Estimate(entries, settings);
            text.Append($"{Label(channel)}　{totals.Requests:N0} 次 / {totals.Total:N0} Token");
            if (totals.Requests > cost.ApiEquivalentUnpriced)
                text.Append(" · 基础 API 等值 $" + cost.ApiEquivalentUsd.ToString("#,##0.00####", CultureInfo.InvariantCulture));
            if (cost.ApiEquivalentUnpriced > 0) text.Append($" · {cost.ApiEquivalentUnpriced:N0} 次未计价");
            text.AppendLine();
        }
        text.Append("会员回本已排除确认的 API Key 请求。渠道未知的历史用量仍按原口径纳入。");
        return text.ToString();
    }
}
