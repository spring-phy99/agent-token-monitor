using System.Globalization;
using System.Text.RegularExpressions;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal static class Presentation
{
    public static Font NumberFont(float size) => new("Microsoft YaHei UI", size, FontStyle.Regular);
    public static Font BoldNumberFont(float size) => new("Microsoft YaHei UI", size, FontStyle.Bold);
    public static Font TextFont(float size = 9) => new("Microsoft YaHei UI", size, FontStyle.Regular);
    public static Font BoldTextFont(float size = 9) => new("Microsoft YaHei UI", size, FontStyle.Bold);
    public static string ShortTip(string? value, int lines = 3, int width = 48)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var all = value.Replace("\r", "").Split('\n').Where(s => s.Length > 0).ToArray();
        return string.Join("\n", all.Take(lines).Select((line, index) =>
        {
            var elements = StringInfo.ParseCombiningCharacters(line);
            bool omitted = elements.Length > width || index == lines - 1 && all.Length > lines;
            return (elements.Length > width ? line[..elements[width]] : line) + (omitted ? "…" : "");
        }));
    }
    public static string CostTip(CostSummary cost) => ShortTip($"{cost.Display} · 费用估算，非账单\n已计价 {cost.Priced:N0} 次 · 未计价 {cost.Unpriced:N0} 次\n"
        + (cost.FreeReviews > 0 ? $"免费审批 {cost.FreeReviews:N0} 次 · API 参考 ${cost.ApiEquivalentUsd:N2}" : cost.ReviewUnknown > 0 ? $"审批计费未知 {cost.ReviewUnknown:N0} 次 · 未认定免费"
            : cost.ReferencePriced > 0 ? $"含参考估算 {cost.ReferencePriced:N0} 次；详情见单价设置" : "使用本地单价；详情见单价设置"));
    public static string CacheTip(UsageTotals total) => total.CacheRequests == total.Requests ? "" : $"缓存字段 {total.CacheRequests:N0}/{total.Requests:N0} 次";
}

internal static class ModelOrder
{
    public static IEnumerable<string> Names(IEnumerable<UsageEntry> entries, bool splitByEffort = false)
    {
        var latest = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            string key = splitByEffort ? e.ModelWithEffort : e.Model;
            long at = e.At ?? long.MinValue;
            if (!latest.TryGetValue(key, out long current) || at > current)
                latest[key] = at;
        }
        return SortNames(latest.Select(kv => (kv.Key, kv.Value)));
    }

    internal static string[] SortNames(IEnumerable<(string Name, long MaxAt)> items) => items
        .Select(item => (item.Name, item.MaxAt, Model: SplitEffort(item.Name)))
        .GroupBy(item => item.Model.BaseModel, StringComparer.OrdinalIgnoreCase)
        .OrderBy(group => Kind(group.Key))
        .ThenByDescending(group => Version(group.Key))
        .ThenBy(group => VariantOrder(group.Key))
        .ThenByDescending(group => group.Max(item => item.MaxAt))
        .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
        .SelectMany(group => group.OrderByDescending(item => EffortRank(item.Model.Effort))
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .Select(item => item.Name))
        .ToArray();

    private static int Kind(string baseName)
    {
        if (baseName == "未知模型") return 5;
        if (baseName == "codex-auto-review") return 4;
        if (baseName.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase)) return 0;
        if (baseName.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)) return 1;
        if (baseName.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)) return 2;
        return 3;
    }

    private static int VariantOrder(string baseName)
    {
        if (baseName.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
            return baseName[(baseName.LastIndexOf('-') + 1)..].ToLowerInvariant() switch
            {
                "astra" => 0, "sol" => 1, "terra" => 2, "luna" => 3, _ => 4
            };
        if (baseName.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
            return baseName[(baseName.LastIndexOf('-') + 1)..].ToLowerInvariant() switch
            {
                "carbon" => 0, "neon" => 1, "helium" => 2, "hydrogen" => 3, _ => 4
            };
        return 0;
    }

    internal static (string BaseModel, string Effort) SplitEffort(string name)
    {
        if (string.IsNullOrEmpty(name)) return ("未知模型", "");
        int idx = name.LastIndexOf(" (", StringComparison.Ordinal);
        return idx > 0 && name.EndsWith(')') ? (name[..idx], name[(idx + 2)..^1].Trim().ToLowerInvariant()) : (name, "");
    }

    private static int EffortRank(string effort) => effort switch
    {
        "ultra" => 8, "max" => 7, "xhigh" => 6, "high" => 5, "medium" => 4,
        "low" => 3, "minimal" => 2, "none" => 1, _ => 0
    };

    private static System.Version Version(string baseName)
    {
        if (baseName.Equals("gemini-helium", StringComparison.OrdinalIgnoreCase)) return new(4, 0, 0);
        var match = Regex.Match(baseName, @"^(?:gpt-|gemini-|claude-[a-z]+-)(\d+)(?:[.\-](\d+))?(?:[.\-](\d+))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return new(0, 0, 0);
        int Number(int group) => int.TryParse(match.Groups[group].Value, out int n) ? n : 0;
        return new(Number(1), Number(2), Number(3));
    }
}
