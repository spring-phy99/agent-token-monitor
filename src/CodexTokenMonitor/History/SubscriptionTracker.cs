using System.Globalization;

namespace CodexTokenMonitor.History;

public sealed record SubscriptionCurrencyOption(string Code, string Symbol, string DisplayName, decimal DefaultFxPerUsd);

public static class SubscriptionCurrency
{
    public static readonly SubscriptionCurrencyOption[] Supported =
    [
        new("USD", "$", "USD ($)", 1m),
        new("JPY", "JP¥", "JPY (JP¥)", 150m),
        new("CNY", "¥", "CNY (¥)", 7.25m),
        new("HKD", "HK$", "HKD (HK$)", 7.80m),
        new("TWD", "NT$", "TWD (NT$)", 32.5m),
        new("EUR", "€", "EUR (€)", 0.92m),
        new("GBP", "£", "GBP (£)", 0.79m)
    ];

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "USD";
        string upper = code.Trim().ToUpperInvariant();
        return Supported.Any(c => c.Code == upper) ? upper : "USD";
    }

    public static bool IsUsd(string? code) => Normalize(code) == "USD";

    public static SubscriptionCurrencyOption Get(string? code)
    {
        string normalized = Normalize(code);
        return Supported.First(c => c.Code == normalized);
    }

    public static decimal ConvertToUsd(string? currency, decimal amount, decimal? fxPerUsd)
    {
        if (amount <= 0m) return 0m;
        if (IsUsd(currency)) return Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        decimal rate = fxPerUsd is > 0m ? fxPerUsd.Value : Get(currency).DefaultFxPerUsd;
        return Math.Round(amount / rate, 2, MidpointRounding.AwayFromZero);
    }

    public static string FormatAmount(string? currency, decimal amount)
    {
        var opt = Get(currency);
        return opt.Symbol + amount.ToString("#,##0.##", CultureInfo.InvariantCulture);
    }

    public static string? FormatOriginalPaid(SubscriptionPlan plan)
    {
        if (IsUsd(plan.PaidCurrency) || plan.PaidAmount is not > 0m) return null;
        return FormatAmount(plan.PaidCurrency, plan.PaidAmount.Value);
    }

    public static string? FormatOriginalPaidDetail(SubscriptionPlan plan)
    {
        if (IsUsd(plan.PaidCurrency) || plan.PaidAmount is not > 0m) return null;
        string code = Normalize(plan.PaidCurrency);
        string paid = FormatAmount(code, plan.PaidAmount.Value);
        decimal rate = plan.FxPerUsd is > 0m ? plan.FxPerUsd.Value : Get(code).DefaultFxPerUsd;
        return $"原币实付 {paid}（1 USD = {rate.ToString("0.####", CultureInfo.InvariantCulture)} {code}）";
    }
}

public sealed record SubscriptionPreset(
    string Category,
    string MenuTitle,
    string DetailText,
    string PlanName,
    decimal PaidAmount,
    string Currency,
    int CycleMonths,
    int? CycleDays,
    bool Recurring,
    string ToolScope,
    decimal? FxPerUsd = null)
{
    public decimal CostUsd => SubscriptionCurrency.ConvertToUsd(Currency, PaidAmount, FxPerUsd);
}

public static class SubscriptionPresets
{
    public static readonly SubscriptionPreset[] All =
    [
        // Google / Antigravity
        new("Google / Antigravity", "Google AI Pro · 日区黑五年卡", "JP¥14,500 · 单次 1 年", "Google pro 黑五年卡", 14500m, "JPY", 12, null, false, "Antigravity", 150m),
        new("Google / Antigravity", "Google AI Pro · 年付（官价）", "$199.99 · 每年循环", "Google pro 年付", 199.99m, "USD", 12, null, true, "Antigravity"),
        new("Google / Antigravity", "Google AI Pro · 月付", "$19.99 · 每月循环", "Google pro", 19.99m, "USD", 1, null, true, "Antigravity"),
        new("Google / Antigravity", "Google AI Pro · 日区年付", "JP¥29,000 · 每年循环", "Google pro 日区年付", 29000m, "JPY", 12, null, true, "Antigravity", 150m),
        new("Google / Antigravity", "Google AI Pro · 日区月付", "JP¥2,900 · 每月循环", "Google pro 日区月付", 2900m, "JPY", 1, null, true, "Antigravity", 150m),
        new("Google / Antigravity", "Google AI Ultra · 月付", "$249.99 · 每月循环", "Google ultra", 249.99m, "USD", 1, null, true, "Antigravity"),
        new("Google / Antigravity", "Google AI Ultra · 首 3 月半价", "$124.99 · 每月循环", "Google ultra 优惠", 124.99m, "USD", 1, null, true, "Antigravity"),

        // GPT / Codex
        new("GPT / Codex", "ChatGPT Plus · 月付", "$20 · 每月循环", "GPT plus", 20m, "USD", 1, null, true, "Codex"),
        new("GPT / Codex", "ChatGPT Pro · $100 月付", "$100 · 每月循环", "GPT pro", 100m, "USD", 1, null, true, "Codex"),
        new("GPT / Codex", "ChatGPT Pro · $200 月付", "$200 · 每月循环", "GPT pro", 200m, "USD", 1, null, true, "Codex"),
        new("GPT / Codex", "ChatGPT Business · 月付", "$30 · 每月循环", "GPT Business", 30m, "USD", 1, null, true, "Codex"),
        new("GPT / Codex", "ChatGPT Business · 年付", "$300 · 每年循环（月均 $25）", "GPT Business 年付", 300m, "USD", 12, null, true, "Codex")
    ];
}

public sealed record SubscriptionCycleReference(SubscriptionPlan Plan, SubscriptionCycleWindow Window, SubscriptionCyclePricing Pricing)
{
    public DateOnly EffectiveStart => Pricing.EffectiveStart;
    public DateOnly End => Window.End;
}

public sealed record SubscriptionCycleWindow(int Index, DateOnly Start, DateOnly End, bool IsCurrent, bool IsFuture, bool ClampedByEndDate = false)
{
    public int TotalDays => End.DayNumber - Start.DayNumber + 1;
    public string StartDay => Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string EndDay => End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string ShortRange => $"{Start:MM.dd}–{End:MM.dd}";
    public string FullRange => $"{Start:yyyy-MM-dd} — {End:yyyy-MM-dd}";
}

public sealed record SubscriptionCyclePricing(
    string DisplayName,
    decimal BaseCostUsd,
    decimal UpgradeExtraUsd,
    decimal EffectiveCostUsd,
    DateOnly EffectiveStart,
    bool HasUpgradeInCycle,
    int UpgradeRemainingDays,
    string? CostBreakdown);

public sealed record SubscriptionCycleEvaluation(
    SubscriptionPlan Plan,
    SubscriptionCycleWindow Window,
    UsageTotals Totals,
    CostSummary Cost,
    int ElapsedDays,
    int RemainingDays,
    SubscriptionCyclePricing? Pricing = null)
{
    public decimal UsageUsd => Cost.Usd;
    public decimal PlanCostUsd => Pricing is not null ? Math.Max(0m, Pricing.EffectiveCostUsd) : Math.Max(0m, Plan.CostUsd);
    public string EffectivePlanName => DisplayPlanName(Pricing?.DisplayName ?? Plan.Name, Plan.ToolScope);
    public DateOnly EffectiveStart => Pricing?.EffectiveStart ?? Window.Start;
    public int EffectiveTotalDays => Math.Max(1, Window.End.DayNumber - EffectiveStart.DayNumber + 1);
    public string? CostBreakdown => Pricing?.CostBreakdown;
    public decimal Multiplier => PlanCostUsd > 0m ? UsageUsd / PlanCostUsd : 0m;
    public decimal NetValueUsd => UsageUsd - PlanCostUsd;
    public decimal BreakEvenProgress => PlanCostUsd > 0m ? Math.Min(1m, UsageUsd / PlanCostUsd) : 0m;
    public bool HasBrokenEven => PlanCostUsd > 0m && UsageUsd >= PlanCostUsd;
    public decimal? ProjectedUsd => Window.IsCurrent && ElapsedDays > 0 && ElapsedDays < EffectiveTotalDays
        ? UsageUsd / ElapsedDays * EffectiveTotalDays
        : null;
    public decimal? ProjectedMultiplier => ProjectedUsd is decimal p && PlanCostUsd > 0m ? p / PlanCostUsd : null;

    public string FormatMultiplier() => PlanCostUsd <= 0m ? "—" : FormatMultiple(Multiplier);

    public static string FormatMultiple(decimal value)
    {
        if (value < 0m) value = 0m;
        if (value >= 100m) return value.ToString("0", CultureInfo.InvariantCulture) + "×";
        if (value >= 10m) return value.ToString("0.0", CultureInfo.InvariantCulture) + "×";
        return value.ToString("0.00", CultureInfo.InvariantCulture) + "×";
    }

    internal static string DisplayPlanName(string name, string? scope)
    {
        return (name.Trim().ToUpperInvariant(), scope) switch
        {
            ("CHATGPT PLUS" or "GPT PLUS", _) or ("PLUS", "Codex") => "GPT plus",
            ("CHATGPT PRO" or "GPT PRO", _) or ("PRO", "Codex") => "GPT pro",
            ("GOOGLE AI PRO" or "GOOGLE PRO", _) or ("AI PRO", "Antigravity") => "Google pro",
            ("GOOGLE AI ULTRA" or "GOOGLE ULTRA", _) or ("AI ULTRA", "Antigravity") => "Google ultra",
            _ => name
        };
    }

    public string BadgeText()
    {
        string label = Pricing?.HasUpgradeInCycle == true ? DisplayPlanName(Plan.Name, Plan.ToolScope) : EffectivePlanName;
        return $"{label} {FormatMultiplier()}";
    }

    public decimal? MonthlyEquivalentUsd
    {
        get
        {
            if (PlanCostUsd <= 0m) return null;
            if (Plan.CycleDays is int days)
                return days >= 60 ? Math.Round(PlanCostUsd * 30m / days, 2, MidpointRounding.AwayFromZero) : null;
            return Plan.CycleMonths >= 2 ? Math.Round(PlanCostUsd / Plan.CycleMonths, 2, MidpointRounding.AwayFromZero) : null;
        }
    }

    public string TooltipLine(bool isViewingThisCycle)
    {
        string scopeText = SubscriptionTracker.ToolScopeLabel(Plan.ToolScope);
        string rangeLabel = EffectiveStart > Window.Start
            ? $"{EffectiveStart:MM.dd}–{Window.End:MM.dd}"
            : Window.ShortRange;
        string prefix = !Window.IsCurrent && !Window.IsFuture
            ? $"{EffectivePlanName} 历史周期 ({rangeLabel})"
            : isViewingThisCycle ? "本周期回本" : $"{EffectivePlanName} 本周期 ({rangeLabel})";
        string basePart = $"{prefix}：${UsageUsd:N2} / ${PlanCostUsd:0.##} = {FormatMultiplier()}（{scopeText}）";
        if (SubscriptionCurrency.FormatOriginalPaidDetail(Plan) is string fxDetail)
            basePart += $"\n{fxDetail}";
        if (!string.IsNullOrEmpty(CostBreakdown))
            basePart += $"\n{CostBreakdown}";
        if (ProjectedUsd is decimal proj && ProjectedMultiplier is decimal projMul)
            basePart += $"\n按已过 {ElapsedDays}/{EffectiveTotalDays} 天节奏，整期预计 ${proj:N2}（{FormatMultiple(projMul)}）";
        return basePart;
    }

    public string CompactTooltipLine()
    {
        string proj = ProjectedMultiplier is decimal projMul ? $"，预计 {FormatMultiple(projMul)}" : "";
        string fx = SubscriptionCurrency.FormatOriginalPaid(Plan) is string orig ? $" · {orig}" : "";
        return $"{EffectivePlanName}：{FormatMultiplier()}（${UsageUsd:N2} / ${PlanCostUsd:0.##}{fx}{proj}）";
    }
}

public static class SubscriptionTracker
{
    public static string NormalizeScope(string? scope) => (scope ?? "Codex") switch
    {
        "Antigravity" => "Antigravity",
        "WorkBuddy" => "WorkBuddy",
        "All" => "All",
        _ => "Codex"
    };

    public static void SetActivePlan(HistorySettings settings, SubscriptionPlan plan)
    {
        string scope = NormalizeScope(plan.ToolScope);
        settings.ActiveSubscriptionByScope ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        settings.ActiveSubscriptionByScope[scope] = plan.Id;
        settings.ActiveSubscriptionId = plan.Id;
    }

    public static bool TryGetEndDate(SubscriptionPlan plan, out DateOnly endDate)
    {
        if (!TryParseDate(plan.EndDate, out endDate)) return false;
        if (TryParseDate(plan.StartDate, out var startDate) && endDate < startDate) return false;
        return true;
    }

    public static bool TryGetEffectiveEndDate(SubscriptionPlan plan, out DateOnly endDate)
    {
        bool hasExplicit = TryGetEndDate(plan, out var explicitEnd);
        if (!plan.Recurring && TryParseDate(plan.StartDate, out _))
        {
            var (_, naturalEnd) = BoundsForIndex(plan, 0);
            endDate = hasExplicit && explicitEnd < naturalEnd ? explicitEnd : naturalEnd;
            return true;
        }
        endDate = explicitEnd;
        return hasExplicit;
    }

    public static bool IsEndedOn(SubscriptionPlan plan, DateOnly today) =>
        TryGetEffectiveEndDate(plan, out var endDate) && today > endDate;

    public static SubscriptionPlan? ActivePlan(HistorySettings settings, string? toolScope = null, DateOnly? asOf = null)
    {
        if (settings.Subscriptions.Count == 0) return null;
        IEnumerable<SubscriptionPlan> candidates = asOf is DateOnly day
            ? settings.Subscriptions.Where(s => TryParseDate(s.StartDate, out var start) && start <= day && !IsEndedOn(s, day))
            : settings.Subscriptions;

        if (!string.IsNullOrWhiteSpace(toolScope))
        {
            string normalized = NormalizeScope(toolScope);
            var scoped = candidates.Where(s => NormalizeScope(s.ToolScope) == normalized).ToArray();
            if (scoped.Length == 0) return null;
            if (settings.ActiveSubscriptionByScope is not null
                && settings.ActiveSubscriptionByScope.TryGetValue(normalized, out string? scopedId)
                && !string.IsNullOrWhiteSpace(scopedId))
            {
                var matched = scoped.FirstOrDefault(s => s.Id.Equals(scopedId, StringComparison.OrdinalIgnoreCase));
                if (matched is not null) return matched;
            }
            if (!string.IsNullOrWhiteSpace(settings.ActiveSubscriptionId))
            {
                var matched = scoped.FirstOrDefault(s => s.Id.Equals(settings.ActiveSubscriptionId, StringComparison.OrdinalIgnoreCase));
                if (matched is not null) return matched;
            }
            return scoped[0];
        }

        var pool = candidates.ToArray();
        if (pool.Length == 0) return null;
        if (!string.IsNullOrWhiteSpace(settings.ActiveSubscriptionId))
        {
            var matched = pool.FirstOrDefault(s =>
                s.Id.Equals(settings.ActiveSubscriptionId, StringComparison.OrdinalIgnoreCase));
            if (matched is not null) return matched;
        }
        return pool[0];
    }

    public static SubscriptionPlan[] ActivePlansForView(HistorySettings settings, string? toolFilter, DateOnly? asOf = null)
    {
        if (settings.Subscriptions.Count == 0) return [];
        if (!string.IsNullOrWhiteSpace(toolFilter))
        {
            if (!settings.IsToolIncluded(toolFilter)) return [];
            var scoped = ActivePlan(settings, toolFilter, asOf);
            return scoped is not null ? [scoped] : [];
        }
        var allScope = ActivePlan(settings, "All", asOf);
        if (allScope is not null) return [allScope];
        var list = new List<SubscriptionPlan>(3);
        if (settings.IncludeCodex && ActivePlan(settings, "Codex", asOf) is { } codex) list.Add(codex);
        if (settings.IncludeAntigravity && ActivePlan(settings, "Antigravity", asOf) is { } ag) list.Add(ag);
        if (settings.IncludeWorkBuddy && ActivePlan(settings, "WorkBuddy", asOf) is { } wb) list.Add(wb);
        return list.ToArray();
    }

    public static string ToolScopeLabel(string? scope) => NormalizeScope(scope) switch
    {
        "Antigravity" => "仅 Antigravity",
        "WorkBuddy" => "仅 WorkBuddy",
        "All" => "全部工具",
        _ => "仅 Codex"
    };

    public static string CycleSummaryLabel(SubscriptionPlan plan) => (plan.Recurring, plan.CycleDays, Math.Max(1, plan.CycleMonths)) switch
    {
        (true, null, 1) => "每月循环",
        (true, null, 3) => "每季循环",
        (true, null, 12) => "每年循环",
        (true, int d and > 0, _) => $"每 {d} 天循环",
        (false, null, 1) => "单次 1 个月",
        (false, null, 3) => "单次 3 个月",
        (false, null, 12) => "单次 1 年",
        (false, int d and > 0, _) => $"单次 {d} 天",
        (true, _, int m) => $"每 {m} 个月循环",
        (false, _, int m) => $"单次 {m} 个月"
    };

    public static bool TryParseDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static (DateOnly Start, DateOnly End) BoundsForIndex(SubscriptionPlan plan, int cycleIndex)
    {
        if (!TryParseDate(plan.StartDate, out var anchor)) anchor = DateOnly.FromDateTime(DateTime.Today);
        int idx = Math.Max(0, cycleIndex);
        if (plan.CycleDays is int days and > 0)
        {
            var s = anchor.AddDays(idx * days);
            return (s, s.AddDays(days - 1));
        }
        int months = Math.Max(1, plan.CycleMonths);
        var start = anchor.AddMonths(idx * months);
        var nextStart = anchor.AddMonths((idx + 1) * months);
        var end = nextStart.AddDays(-1);
        if (end < start) end = start;
        return (start, end);
    }

    private static SubscriptionCycleWindow WindowForIndex(SubscriptionPlan plan, int index, DateOnly today, DateOnly? planEnd)
    {
        var (start, naturalEnd) = BoundsForIndex(plan, index);
        bool clamped = planEnd.HasValue && planEnd.Value < naturalEnd;
        var end = clamped ? planEnd!.Value : naturalEnd;
        if (end < start) end = start;
        return new(index, start, end, IsCurrent: today >= start && today <= end, IsFuture: today < start, ClampedByEndDate: clamped);
    }

    public static SubscriptionCycleWindow CurrentCycle(SubscriptionPlan plan, DateOnly today)
    {
        if (!TryParseDate(plan.StartDate, out var anchor)) anchor = today;
        DateOnly? planEnd = TryGetEndDate(plan, out var parsedEnd) ? parsedEnd : null;
        DateOnly effectiveToday = planEnd is DateOnly pe && today > pe ? pe : today;
        if (!plan.Recurring || effectiveToday < anchor)
            return WindowForIndex(plan, 0, today, planEnd);

        int index;
        if (plan.CycleDays is int days and > 0)
        {
            index = (effectiveToday.DayNumber - anchor.DayNumber) / days;
        }
        else
        {
            int months = Math.Max(1, plan.CycleMonths);
            int totalMonths = (effectiveToday.Year - anchor.Year) * 12 + (effectiveToday.Month - anchor.Month);
            index = Math.Max(0, totalMonths / months);
            while (BoundsForIndex(plan, index).Start > effectiveToday && index > 0) index--;
            while (BoundsForIndex(plan, index).End < effectiveToday && index < 2400) index++;
        }
        return WindowForIndex(plan, index, today, planEnd);
    }

    public static DateOnly DisplayEndDate(SubscriptionCycleWindow window, DateOnly effectiveStart, DateOnly today) =>
        window.IsCurrent && window.End > today && today >= effectiveStart ? today : window.End;

    public static SubscriptionCycleReference? LatestCompletedCycle(HistorySettings settings, string? toolFilter, DateOnly today)
    {
        if (settings.Subscriptions.Count == 0) return null;
        string? normalizedFilter = string.IsNullOrWhiteSpace(toolFilter) ? null : NormalizeScope(toolFilter);
        string? preferredId = null;
        if (normalizedFilter is not null
            && settings.ActiveSubscriptionByScope is not null
            && settings.ActiveSubscriptionByScope.TryGetValue(normalizedFilter, out string? scopedId)
            && !string.IsNullOrWhiteSpace(scopedId))
        {
            preferredId = scopedId;
        }
        else if (!string.IsNullOrWhiteSpace(settings.ActiveSubscriptionId))
        {
            preferredId = settings.ActiveSubscriptionId;
        }

        SubscriptionCycleReference? best = null;
        bool bestPreferred = false;
        foreach (var plan in settings.Subscriptions)
        {
            if (normalizedFilter is not null && NormalizeScope(plan.ToolScope) != normalizedFilter) continue;
            bool isPreferred = preferredId is not null && plan.Id.Equals(preferredId, StringComparison.OrdinalIgnoreCase);
            foreach (var w in ListCycles(plan, today))
            {
                if (w.IsCurrent || w.IsFuture || w.End >= today) continue;
                var candidate = new SubscriptionCycleReference(plan, w, ResolveCyclePricing(plan, w));
                if (best is null
                    || candidate.End > best.End
                    || (candidate.End == best.End && isPreferred && !bestPreferred))
                {
                    best = candidate;
                    bestPreferred = isPreferred;
                }
                break; // ListCycles is newest-first; the first completed cycle is this plan's latest completed one.
            }
        }
        return best;
    }

    public static SubscriptionCycleWindow[] ListCycles(SubscriptionPlan plan, DateOnly today, int maxCycles = 24)
    {
        DateOnly? planEnd = TryGetEndDate(plan, out var parsedEnd) ? parsedEnd : null;
        var current = CurrentCycle(plan, today);
        if (!plan.Recurring) return [current];
        int count = Math.Min(Math.Max(1, maxCycles), current.Index + 1);
        var list = new SubscriptionCycleWindow[count];
        for (int i = 0; i < count; i++)
        {
            int idx = current.Index - i;
            list[i] = WindowForIndex(plan, idx, today, planEnd);
        }
        return list;
    }

    public static bool MatchesToolScope(UsageEntry entry, string? toolScope) => NormalizeScope(toolScope) switch
    {
        "Antigravity" => entry.IsAntigravity,
        "WorkBuddy" => entry.IsWorkBuddy,
        "All" => true,
        _ => entry.IsCodex
    };

    public static SubscriptionCyclePricing ResolveCyclePricing(SubscriptionPlan plan, SubscriptionCycleWindow window)
    {
        decimal baseCost = Math.Max(0m, plan.CostUsd);
        // Early termination never rewrites the actual paid cost of a cycle; only adds an informative note.
        string? terminationNote = window.ClampedByEndDate ? $"提前终止至 {window.End:yyyy-MM-dd}（实付金额不折减）" : null;
        var up = plan.Upgrade;
        if (up is null || !TryParseDate(up.UpgradeDate, out var upgradeDate))
            return new(plan.Name, baseCost, 0m, baseCost, window.Start, false, 0, terminationNote);

        string targetName = string.IsNullOrWhiteSpace(up.TargetName) ? plan.Name : up.TargetName.Trim();
        decimal targetUsd = Math.Max(0m, up.TargetMonthlyUsd);
        TimeOnly renewalTime = default, upgradeTime = default;
        int billingDay = upgradeDate.DayNumber;
        if (up.ProrationMode == "TimedDifference")
        {
            if (!TimeOnly.TryParseExact(up.CycleStartTime, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out renewalTime)
                || !TimeOnly.TryParseExact(up.UpgradeTime, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out upgradeTime))
                return new(plan.Name, baseCost, 0m, baseCost, window.Start, false, 0, "时段估算待补全周期起始时刻与升级时刻");
            // Before the renewal hour, the calendar renewal date still belongs to the preceding paid period.
            if (upgradeTime < renewalTime) billingDay--;
            if (TryParseDate(plan.StartDate, out var firstDay) && billingDay < firstDay.DayNumber)
                return new(plan.Name, baseCost, 0m, baseCost, window.Start, false, 0, "升级时间早于方案首次生效时间");
        }

        // Upgrade happened before this cycle: subsequent recurring cycles adopt the upgraded tier if enabled.
        if (billingDay < window.Start.DayNumber)
        {
            if (up.ApplyToFollowingCycles)
            {
                string note = $"已升级为 {targetName}（整期 ${targetUsd:0.##}）" + (terminationNote is not null ? " · " + terminationNote : "");
                return new(targetName, targetUsd, 0m, targetUsd, window.Start, false, 0, note);
            }
            return new(plan.Name, baseCost, 0m, baseCost, window.Start, false, 0, terminationNote);
        }

        // Upgrade happens after this cycle: historical cycle keeps original pricing.
        if (billingDay > window.End.DayNumber)
            return new(plan.Name, baseCost, 0m, baseCost, window.Start, false, 0, terminationNote);

        // Upgrade falls inside [window.Start, window.End]: compute exact prorated remaining days
        // against the natural paid cycle bounds so early termination never alters paid upgrade cost.
        var (naturalStart, naturalEnd) = BoundsForIndex(plan, window.Index);
        int totalDays = Math.Max(1, naturalEnd.DayNumber - naturalStart.DayNumber + 1);
        int remDays = Math.Clamp(naturalEnd.DayNumber - upgradeDate.DayNumber + 1, 1, totalDays);
        string fromName = SubscriptionCycleEvaluation.DisplayPlanName(plan.Name, plan.ToolScope);
        string toName = SubscriptionCycleEvaluation.DisplayPlanName(targetName, plan.ToolScope);
        string combinedName = fromName.Equals(toName, StringComparison.OrdinalIgnoreCase) ? toName : $"{fromName} → {toName}";

        decimal extraUsd;
        decimal effectiveUsd;
        DateOnly effectiveStart = window.Start;
        string breakdown;
        switch (up.ProrationMode)
        {
            case "TimedDifference":
                int newDays = plan.CycleDays is > 0 ? plan.CycleDays.Value
                    : upgradeDate.AddMonths(Math.Max(1, plan.CycleMonths)).DayNumber - upgradeDate.DayNumber;
                long calendarTicks = (naturalEnd.DayNumber + 1L - upgradeDate.DayNumber) * TimeSpan.TicksPerDay;
                long remainingTicks = Math.Clamp(calendarTicks + renewalTime.Ticks - upgradeTime.Ticks, 0L, totalDays * TimeSpan.TicksPerDay);
                decimal rateNumerator = Math.Max(0m, targetUsd * totalDays - baseCost * newDays);
                decimal charge = remainingTicks * rateNumerator / ((decimal)TimeSpan.TicksPerDay * totalDays * newDays);
                extraUsd = Math.Round(charge, 2, MidpointRounding.AwayFromZero);
                effectiveUsd = baseCost + extraUsd;
                breakdown = $"剩余 {remainingTicks / (decimal)TimeSpan.TicksPerHour:0.###} 小时 · 新价按 {newDays} 天、原价按 {totalDays} 天 · 补差估算 ${extraUsd:0.00}";
                break;
            case "Difference":
                extraUsd = Math.Round(Math.Max(0m, targetUsd - baseCost) * remDays / totalDays, 2, MidpointRounding.AwayFromZero);
                effectiveUsd = baseCost + extraUsd;
                breakdown = $"原 ${baseCost:0.##} + 剩 {remDays}/{totalDays} 天差价折算 ${extraUsd:0.##}";
                break;
            case "StandaloneProrated":
                extraUsd = Math.Round(targetUsd * remDays / totalDays, 2, MidpointRounding.AwayFromZero);
                effectiveUsd = extraUsd;
                effectiveStart = upgradeDate;
                breakdown = $"仅计升级后剩 {remDays}/{totalDays} 天折算 ${extraUsd:0.##}（{remDays}/{totalDays} × ${targetUsd:0.##}）";
                break;
            case "Custom":
                extraUsd = Math.Max(0m, up.CustomPaidUsd ?? 0m);
                effectiveUsd = baseCost + extraUsd;
                breakdown = $"原 ${baseCost:0.##} + 升级补款 ${extraUsd:0.##}";
                break;
            default: // "FullTarget": user's 5/30 * 100 formula added on top of base plan
                extraUsd = Math.Round(targetUsd * remDays / totalDays, 2, MidpointRounding.AwayFromZero);
                effectiveUsd = baseCost + extraUsd;
                breakdown = $"原 ${baseCost:0.##} + 剩 {remDays}/{totalDays} 天升级折算 ${extraUsd:0.##}（{remDays}/{totalDays} × ${targetUsd:0.##}）";
                break;
        }
        if (terminationNote is not null) breakdown += " · " + terminationNote;

        return new(combinedName, baseCost, extraUsd, effectiveUsd, effectiveStart, true, remDays, breakdown);
    }

    public static SubscriptionCycleEvaluation Evaluate(
        SubscriptionPlan plan,
        SubscriptionCycleWindow window,
        IEnumerable<UsageEntry> entries,
        HistorySettings settings,
        DateOnly today)
    {
        var pricing = ResolveCyclePricing(plan, window);
        int startNum = pricing.EffectiveStart.DayNumber;
        int endNum = window.End.DayNumber;
        bool merge = settings.UseHistoricalDateMerge;

        var totalsAcc = new TotalsAccumulator();
        var priceLookup = new ApiPricing.PriceLookup(settings);
        var costAcc = new ApiPricing.CostAccumulator();

        foreach (var entry in entries)
        {
            if (entry.PaymentChannel == PaymentChannel.ApiKey || entry.At is not long rawAt) continue;
            if (!MatchesToolScope(entry, plan.ToolScope)) continue;
            int dayNum = UsageCalendar.StatisticsDayNumber(rawAt, merge);
            if (dayNum < startNum || dayNum > endNum) continue;
            totalsAcc.Add(entry);
            costAcc.Add(entry, priceLookup);
        }

        return CompleteEvaluation(plan, window, pricing, today, totalsAcc.Build(), costAcc.Build());
    }

    private static SubscriptionCycleEvaluation CompleteEvaluation(SubscriptionPlan plan, SubscriptionCycleWindow window,
        SubscriptionCyclePricing pricing, DateOnly today, UsageTotals totals, CostSummary cost)
    {
        int startNum = pricing.EffectiveStart.DayNumber;
        int totalSpan = Math.Max(1, window.End.DayNumber - startNum + 1);
        int elapsed = today < pricing.EffectiveStart ? 0
            : today > window.End ? totalSpan
            : today.DayNumber - startNum + 1;
        int remaining = Math.Max(0, totalSpan - elapsed);

        return new(plan, window, totals, cost, elapsed, remaining, pricing);
    }

    // The dialog edits several billing windows against the same history and price snapshot.
    internal sealed class DailyUsageIndex
    {
        private sealed class Accumulator
        {
            public TotalsAccumulator Totals;
            public ApiPricing.CostAccumulator Cost;
        }

        private readonly Dictionary<(int Day, bool Antigravity), (UsageTotals Totals, CostSummary Cost)> days;

        internal DailyUsageIndex(IEnumerable<UsageEntry> entries, HistorySettings settings)
        {
            var groups = new Dictionary<(int, bool), Accumulator>();
            var prices = new ApiPricing.PriceLookup(settings);
            foreach (var entry in entries)
            {
                if (entry.PaymentChannel == PaymentChannel.ApiKey || entry.At is not long at) continue;
                var key = (UsageCalendar.StatisticsDayNumber(at, settings.UseHistoricalDateMerge), entry.IsAntigravity);
                if (!groups.TryGetValue(key, out var bucket)) groups[key] = bucket = new();
                bucket.Totals.Add(entry);
                bucket.Cost.Add(entry, prices);
            }
            days = groups.ToDictionary(p => p.Key, p => (p.Value.Totals.Build(), p.Value.Cost.Build()));
        }

        internal SubscriptionCycleEvaluation Evaluate(SubscriptionPlan plan, SubscriptionCycleWindow window, DateOnly today)
        {
            var pricing = ResolveCyclePricing(plan, window);
            var totals = UsageTotals.Empty;
            var cost = CostSummary.Empty;
            string scope = NormalizeScope(plan.ToolScope);
            if (scope != "Antigravity") AddRange(false);
            if (scope != "Codex") AddRange(true);
            return CompleteEvaluation(plan, window, pricing, today, totals, cost);

            void AddRange(bool antigravity)
            {
                for (int day = pricing.EffectiveStart.DayNumber; day <= window.End.DayNumber; day++)
                {
                    if (!days.TryGetValue((day, antigravity), out var bucket)) continue;
                    totals = totals.Plus(bucket.Totals);
                    cost = cost.Plus(bucket.Cost);
                }
            }
        }
    }

    public static SubscriptionCycleEvaluation? EvaluateActiveCurrent(
        IEnumerable<UsageEntry> entries,
        HistorySettings settings,
        DateOnly today,
        string? toolScope = null)
    {
        var plan = ActivePlan(settings, toolScope, asOf: today);
        if (plan is null) return null;
        return Evaluate(plan, CurrentCycle(plan, today), entries, settings, today);
    }

    public static SubscriptionCycleEvaluation[] EvaluateCurrentForView(
        IEnumerable<UsageEntry> entries,
        HistorySettings settings,
        DateOnly today,
        string? toolFilter)
    {
        var plans = ActivePlansForView(settings, toolFilter, asOf: today);
        if (plans.Length == 0) return [];
        var result = new SubscriptionCycleEvaluation[plans.Length];
        for (int i = 0; i < plans.Length; i++)
            result[i] = Evaluate(plans[i], CurrentCycle(plans[i], today), entries, settings, today);
        return result;
    }
}
