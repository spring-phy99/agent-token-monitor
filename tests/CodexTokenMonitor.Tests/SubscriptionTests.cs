using System.Diagnostics;
using CodexTokenMonitor;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

internal static class SubscriptionTests
{
    private static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool ok, string why) { checks++; if (!ok) throw new InvalidOperationException("Subscription: " + why); }
        void Pump(Func<bool> done, int timeoutMs = 15000)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.ElapsedMilliseconds < timeoutMs) { Application.DoEvents(); Thread.Sleep(4); }
            Application.DoEvents();
        }

        // 1. Billing cycle bounds: mid-month natural month + recurring rollover
        var plus = new SubscriptionPlan("plus-1", "ChatGPT Plus", 20m, "2026-10-14", 1, null, true, "Codex");
        var octCycle = SubscriptionTracker.CurrentCycle(plus, new DateOnly(2026, 10, 20));
        Check(octCycle.Index == 0 && octCycle.Start == new DateOnly(2026, 10, 14) && octCycle.End == new DateOnly(2026, 11, 13) && octCycle.IsCurrent,
            "Mid-month natural cycle spans start to next-month minus 1 day");
        var novCycle = SubscriptionTracker.CurrentCycle(plus, new DateOnly(2026, 11, 30));
        Check(novCycle.Index == 1 && novCycle.Start == new DateOnly(2026, 11, 14) && novCycle.End == new DateOnly(2026, 12, 13) && novCycle.IsCurrent,
            "Recurring cycle advances cleanly into the cycle containing today");
        var history = SubscriptionTracker.ListCycles(plus, new DateOnly(2026, 11, 30));
        Check(history.Length == 2 && history[0].Index == 1 && history[1].Index == 0,
            "Historical cycle listing orders newest cycle first back to start date");

        // 2. Month-end anchor & leap/non-leap clamping (Jan 31 -> Feb 28 -> Mar 30)
        var monthEnd = new SubscriptionPlan("me", "MonthEnd", 20m, "2026-01-31", 1, null, true, "Codex");
        var (m0s, m0e) = SubscriptionTracker.BoundsForIndex(monthEnd, 0);
        var (m1s, m1e) = SubscriptionTracker.BoundsForIndex(monthEnd, 1);
        Check(m0s == new DateOnly(2026, 1, 31) && m0e == new DateOnly(2026, 2, 27) && m1s == new DateOnly(2026, 2, 28) && m1e == new DateOnly(2026, 3, 30),
            "Month-end subscription anchor stays contiguous without gaps or overlaps");

        // 3. Fixed 30-day cycle + non-recurring single cycle + future start
        var fixed30 = new SubscriptionPlan("d30", "30天套餐", 20m, "2026-10-01", 1, 30, true, "Codex");
        var fCycle = SubscriptionTracker.CurrentCycle(fixed30, new DateOnly(2026, 11, 5));
        Check(fCycle.Index == 1 && fCycle.Start == new DateOnly(2026, 10, 31) && fCycle.End == new DateOnly(2026, 11, 29) && fCycle.TotalDays == 30,
            "Fixed 30-day recurring cycle counts exact 30-day windows");
        var single = new SubscriptionPlan("once", "单月体验", 20m, "2026-10-01", 1, null, false, "Codex");
        var sCycle = SubscriptionTracker.CurrentCycle(single, new DateOnly(2026, 11, 30));
        Check(sCycle.Index == 0 && !sCycle.IsCurrent && !sCycle.IsFuture && SubscriptionTracker.ListCycles(single, new DateOnly(2026, 11, 30)).Length == 1,
            "Non-recurring subscription keeps its single original window");
        var future = new SubscriptionPlan("fut", "未来计划", 20m, "2026-12-10", 1, null, true, "Codex");
        var futCycle = SubscriptionTracker.CurrentCycle(future, new DateOnly(2026, 11, 30));
        Check(futCycle.IsFuture && !futCycle.IsCurrent, "Future start date is flagged as not yet started");

        // 4. ROI valuation, multiplier, tool scope isolation & full-cycle projection
        long At(int y, int m, int d) => new DateTimeOffset(y, m, d, 12, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        var codexInCycle = new UsageEntry("c1", "t1", null, "主会话", At(2026, 11, 20), "gpt-6.1-sol", @"D:\demo", 10_000_000, 0, 2_000_000, 0, "synthetic");
        var codexPrevCycle = new UsageEntry("c0", "t0", null, "主会话", At(2026, 11, 5), "gpt-6.1-sol", @"D:\demo", 5_000_000, 0, 1_000_000, 0, "synthetic");
        var agInCycle = new UsageEntry("a1", "ta1", null, "主会话", At(2026, 11, 22), "gemini-4-neon", @"D:\demo", 10_000_000, 0, 1_000_000, 0, "synthetic")
        {
            Context = UsageContext.Unknown with { Provider = AntigravityDbReader.ProviderName }
        };
        var settings = new HistorySettings { UseHistoricalDateMerge = false, Subscriptions = [plus], ActiveSubscriptionId = plus.Id };
        // gpt-6.1-sol default rate: $2/1M input + $10/1M output => 10M*$2 + 2M*$10 = $20 + $20 = $40 => 2.00x of $20!
        var evalCodex = SubscriptionTracker.EvaluateActiveCurrent([codexInCycle, codexPrevCycle, agInCycle], settings, new DateOnly(2026, 11, 28));
        Check(evalCodex is not null && evalCodex.UsageUsd == 40m && evalCodex.Multiplier == 2m && evalCodex.HasBrokenEven && evalCodex.NetValueUsd == 20m,
            $"Codex-scoped Plus plan computes exact $40 / $20 = 2.00x excluding previous cycle and Antigravity (got usd={evalCodex?.UsageUsd}, mul={evalCodex?.Multiplier})");
        Check(evalCodex!.ElapsedDays == 15 && evalCodex.RemainingDays == 15 && evalCodex.ProjectedUsd == 80m && evalCodex.ProjectedMultiplier == 4m,
            $"Halfway through 30-day cycle projects exact 2x pace ($80 / 4.00x; got elapsed={evalCodex.ElapsedDays}, proj={evalCodex.ProjectedUsd})");
        Check(evalCodex.FormatMultiplier() == "2.00×" && evalCodex.BadgeText() == "GPT plus 2.00×",
            "The legacy Plus preset displays its provider and a two-decimal multiplier");
        var personal = SubscriptionTracker.Evaluate(plus with { Name = "Google 研究组个人订阅方案" }, novCycle,
            [codexInCycle], settings, new DateOnly(2026, 11, 28));
        Check(personal.BadgeText() == "Google 研究组个人订阅方案 2.00×",
            "A custom name retains its prefix and all characters in the badge");

        var allScope = plus with { ToolScope = "All" };
        var evalAll = SubscriptionTracker.Evaluate(allScope, novCycle, [codexInCycle, agInCycle], settings, new DateOnly(2026, 11, 28));
        Check(evalAll.UsageUsd > evalCodex.UsageUsd, "All-tools scope includes both Codex and Antigravity usage");

        var keyRequest = codexInCycle with { Id = "key", PaymentChannel = PaymentChannel.ApiKey };
        var accountRequest = codexInCycle with { Id = "account", PaymentChannel = PaymentChannel.ChatGpt };
        UsageEntry[] channels = [keyRequest, accountRequest, codexInCycle, agInCycle];
        var channelDay = new DateOnly(2026, 11, 28);
        var channelCycle = SubscriptionTracker.Evaluate(plus, novCycle, channels, settings, channelDay);
        Check(channelCycle.Totals.Total == 24_000_000 && channelCycle.UsageUsd == 80m
            && channelCycle.Multiplier == 4m && channelCycle.ProjectedMultiplier == 8m,
            "Codex actual and projected ROI include the account and unknown requests and exclude the confirmed API key");
        Check(SubscriptionTracker.Evaluate(allScope, novCycle, channels, settings, channelDay).UsageUsd == 125m,
            "All-tools ROI retains Antigravity usage and excludes only the confirmed API key");
        Check(UsageTotals.Of(channels).Total == 47_000_000 && ApiPricing.Estimate(channels, settings).Usd == 165m,
            "The full token and API totals retain every payment channel");

        // 4b. Mid-cycle prorated upgrade (user's exact 5/30 * $100 = $16.67 scenario)
        var upgradeBase = new SubscriptionPlan("up-1", "ChatGPT Plus", 20m, "2026-11-05", 1, null, true, "Codex",
            new SubscriptionUpgrade("2026-11-30", "ChatGPT Pro", 100m, "FullTarget", null, true));
        var upWindow = SubscriptionTracker.CurrentCycle(upgradeBase, new DateOnly(2026, 11, 30));
        Check(upWindow.Start == new DateOnly(2026, 11, 5) && upWindow.End == new DateOnly(2026, 12, 4) && upWindow.TotalDays == 30,
            "Nov 5 -> Dec 4 is an exact 30-day cycle");
        var fullTargetPricing = SubscriptionTracker.ResolveCyclePricing(upgradeBase, upWindow);
        Check(fullTargetPricing.HasUpgradeInCycle && fullTargetPricing.UpgradeRemainingDays == 5
            && fullTargetPricing.UpgradeExtraUsd == 16.67m && fullTargetPricing.EffectiveCostUsd == 36.67m,
            $"FullTarget prorates 5/30 * $100 = $16.67 on top of $20 = $36.67 (got extra={fullTargetPricing.UpgradeExtraUsd}, eff={fullTargetPricing.EffectiveCostUsd})");
        var upgradeEvaluation = SubscriptionTracker.Evaluate(upgradeBase, upWindow, [codexInCycle], settings, new(2026, 11, 30));
        Check(upgradeEvaluation.BadgeText() == "GPT plus 1.09×"
            && upgradeEvaluation.CompactTooltipLine().Contains("GPT plus → GPT pro")
            && upgradeEvaluation.PlanCostUsd == 36.67m,
            "A mixed cycle keeps the base badge name, the actual upgrade cost and both tiers in the details");
        var diffPricing = SubscriptionTracker.ResolveCyclePricing(
            upgradeBase with { Upgrade = upgradeBase.Upgrade! with { ProrationMode = "Difference" } }, upWindow);
        Check(diffPricing.UpgradeExtraUsd == 13.33m && diffPricing.EffectiveCostUsd == 33.33m,
            $"Difference prorates 5/30 * ($100-$20) = $13.33 + $20 = $33.33 (got {diffPricing.EffectiveCostUsd})");
        var standalonePlan = upgradeBase with { Upgrade = upgradeBase.Upgrade! with { ProrationMode = "StandaloneProrated" } };
        var timedPlan = new SubscriptionPlan("timed", "旧方案", 30m, "2027-04-04", Upgrade:
            new("2027-05-02", "新方案", 31000m, "TimedDifference", CycleStartTime: "09:00:01", UpgradeTime: "20:59:59"));
        var timedWindow = SubscriptionTracker.CurrentCycle(timedPlan, new(2027, 5, 2));
        Check(SubscriptionTracker.ResolveCyclePricing(timedPlan, timedWindow).UpgradeExtraUsd == 1498.52m,
            "Sub-day estimate uses the independent 30-day and 31-day rates and preserves seconds until final rounding");
        var renewalMorning = timedPlan with { Upgrade = timedPlan.Upgrade! with { UpgradeDate = "2027-05-04", UpgradeTime = "08:00:01" } };
        var beforeOpening = timedPlan with { Upgrade = timedPlan.Upgrade! with { UpgradeDate = timedPlan.StartDate, UpgradeTime = "08:59:59" } };
        Check(SubscriptionTracker.ResolveCyclePricing(beforeOpening, timedWindow).EffectiveCostUsd == timedPlan.CostUsd,
            "An upgrade before the original purchase cannot replace the original plan's price");
        Check(SubscriptionTracker.ResolveCyclePricing(renewalMorning, timedWindow).UpgradeExtraUsd == 41.63m
            && SubscriptionTracker.ResolveCyclePricing(renewalMorning, SubscriptionTracker.CurrentCycle(renewalMorning, new(2027, 5, 5))).EffectiveCostUsd == 31000m,
            "An upgrade one hour before the renewal instant is charged to the previous period only");
        var fixedTimed = timedPlan with { CycleDays = 30, Upgrade = timedPlan.Upgrade! with { TargetMonthlyUsd = 120m } };
        Check(SubscriptionTracker.ResolveCyclePricing(fixedTimed, timedWindow).UpgradeExtraUsd == 4.50m,
            "Fixed-length plans use the same fixed duration for both rates");
        var standalonePricing = SubscriptionTracker.ResolveCyclePricing(standalonePlan, upWindow);
        Check(standalonePricing.EffectiveCostUsd == 16.67m && standalonePricing.EffectiveStart == new DateOnly(2026, 11, 30),
            "StandaloneProrated charges only $16.67 and starts usage evaluation on upgrade date");
        var nextWindow = SubscriptionTracker.CurrentCycle(upgradeBase, new DateOnly(2026, 12, 10));
        var nextPricing = SubscriptionTracker.ResolveCyclePricing(upgradeBase, nextWindow);
        Check(!nextPricing.HasUpgradeInCycle && nextPricing.EffectiveCostUsd == 100m && nextPricing.DisplayName == "ChatGPT Pro",
            $"Subsequent recurring cycle carries forward upgraded Pro $100 (got {nextPricing.DisplayName} ${nextPricing.EffectiveCostUsd})");
        Check(SubscriptionTracker.Evaluate(upgradeBase, nextWindow, [], settings, new(2026, 12, 10)).BadgeText() == "GPT pro 0.00×",
            "An entire cycle billed to the upgraded tier shows its own name");

        // The dialog can recalculate every displayed cycle after a draft edit without revisiting any raw request.
        var mergedPlan = plus with { StartDate = "2026-04-01", ToolScope = "All" };
        UsageEntry[] mixedUsage = [codexInCycle, codexPrevCycle, agInCycle, keyRequest, accountRequest,
            codexInCycle with { Id = "after-upgrade", At = At(2026, 12, 1) },
            codexInCycle with { Id = "unknown", Model = "no-price" },
            codexInCycle with { Id = "free", Model = "codex-auto-review", Context = UsageContext.Unknown with { ChatGptAccount = true } },
            agInCycle with { Id = "merge", At = At(2025, 11, 3) },
            agInCycle with { Id = "undated", At = null }];
        int reads = 0;
        IEnumerable<UsageEntry> ObservedHistory()
        {
            foreach (var e in mixedUsage) { reads++; yield return e; }
        }
        var indexSettings = settings.Clone(); indexSettings.UseHistoricalDateMerge = true;
        var index = new SubscriptionTracker.DailyUsageIndex(ObservedHistory(), indexSettings);
        var previewDay = new DateOnly(2026, 12, 2);
        foreach (var previewPlan in new[] { plus, plus with { ToolScope = "Antigravity" }, allScope, standalonePlan, mergedPlan })
        {
            foreach (var window in SubscriptionTracker.ListCycles(previewPlan, previewDay))
            {
                var expected = SubscriptionTracker.Evaluate(previewPlan, window, mixedUsage, indexSettings, previewDay);
                Check(index.Evaluate(previewPlan, window, previewDay) == expected,
                    $"Indexed draft totals, pricing and coverage match raw requests for {previewPlan.ToolScope} on {window.StartDay}");
            }
        }
        var currentUsage = index.Evaluate(allScope, novCycle, previewDay);
        Check(reads == mixedUsage.Length && currentUsage.Cost.FreeReviews == 1 && currentUsage.Cost.Unpriced == 1,
            "Repeated dialog previews enumerate history only once and retain free/unknown billing coverage");

        // 4c. Dual-provider isolation (GPT/Codex + Google/Antigravity simultaneously)
        var agPlan = new SubscriptionPlan("ag-1", "Google AI Pro", 19.99m, "2026-11-01", 1, null, true, "Antigravity");
        var dualSettings = new HistorySettings { UseHistoricalDateMerge = false, Subscriptions = [plus, agPlan] };
        SubscriptionTracker.SetActivePlan(dualSettings, plus);
        SubscriptionTracker.SetActivePlan(dualSettings, agPlan);
        var codexViewEvals = SubscriptionTracker.EvaluateCurrentForView([codexInCycle, agInCycle], dualSettings, new DateOnly(2026, 11, 28), "Codex");
        var agViewEvals = SubscriptionTracker.EvaluateCurrentForView([codexInCycle, agInCycle], dualSettings, new DateOnly(2026, 11, 28), "Antigravity");
        var allViewEvals = SubscriptionTracker.EvaluateCurrentForView([codexInCycle, agInCycle], dualSettings, new DateOnly(2026, 11, 28), null);
        Check(codexViewEvals.Length == 1 && codexViewEvals[0].Plan.Id == plus.Id, "Codex view shows only GPT/Codex subscription");
        Check(agViewEvals.Length == 1 && agViewEvals[0].Plan.Id == agPlan.Id, "Antigravity view shows only Google/Antigravity subscription");
        Check(allViewEvals.Length == 2 && allViewEvals[0].Plan.Id == plus.Id && allViewEvals[1].Plan.Id == agPlan.Id,
            "All-tools view shows both active GPT and Google subscriptions");

        // 4d. Subscription EndDate: legacy compatibility, cancel auto-renew, early termination & automatic fallback
        var legacyJsonPlan = System.Text.Json.JsonSerializer.Deserialize<SubscriptionPlan>(
            "{\"Id\":\"leg\",\"Name\":\"ChatGPT Plus\",\"CostUsd\":20,\"StartDate\":\"2026-10-14\",\"CycleMonths\":1,\"Recurring\":true,\"ToolScope\":\"Codex\"}")!;
        Check(legacyJsonPlan.EndDate is null && !SubscriptionTracker.IsEndedOn(legacyJsonPlan, new DateOnly(2026, 12, 1)),
            "Legacy JSON without EndDate remains active and recurring");

        // Cancel auto-renew at end of cycle 0 (Nov 13): retains cycle 0 history, stops rolling in Dec
        var canceledAtEnd = plus with { EndDate = "2026-11-13" };
        Check(SubscriptionTracker.IsEndedOn(canceledAtEnd, new DateOnly(2026, 11, 14)) && !SubscriptionTracker.IsEndedOn(canceledAtEnd, new DateOnly(2026, 11, 13)),
            "EndDate is inclusive as the last valid day");
        var canceledCycles = SubscriptionTracker.ListCycles(canceledAtEnd, new DateOnly(2026, 12, 20));
        Check(canceledCycles.Length == 1 && canceledCycles[0].Start == new DateOnly(2026, 10, 14) && canceledCycles[0].End == new DateOnly(2026, 11, 13)
            && !canceledCycles[0].IsCurrent && !canceledCycles[0].ClampedByEndDate,
            "Canceled plan preserves paid cycle history and never rolls into post-EndDate months");

        // Early termination mid-cycle (Oct 25 inside Oct 14..Nov 13): clamps window End, keeps full $20 paid cost
        var earlyStopped = plus with { EndDate = "2026-10-25" };
        var earlyCycle = SubscriptionTracker.CurrentCycle(earlyStopped, new DateOnly(2026, 11, 30));
        var earlyPricing = SubscriptionTracker.ResolveCyclePricing(earlyStopped, earlyCycle);
        Check(earlyCycle.Start == new DateOnly(2026, 10, 14) && earlyCycle.End == new DateOnly(2026, 10, 25) && earlyCycle.ClampedByEndDate && !earlyCycle.IsCurrent,
            "Early termination clamps final cycle End to EndDate");
        Check(earlyPricing.EffectiveCostUsd == 20m,
            $"Early termination does not rewrite paid cost (got {earlyPricing.EffectiveCostUsd})");

        // Month-end anchor with EndDate stops after 2nd cycle (Jan 31 -> Feb 27, Feb 28 -> Mar 30)
        var monthEndStopped = monthEnd with { EndDate = "2026-03-30" };
        var meCycles = SubscriptionTracker.ListCycles(monthEndStopped, new DateOnly(2026, 6, 15));
        Check(meCycles.Length == 2 && meCycles[0].Start == new DateOnly(2026, 2, 28) && meCycles[0].End == new DateOnly(2026, 3, 30)
            && meCycles[1].Start == new DateOnly(2026, 1, 31) && meCycles[1].End == new DateOnly(2026, 2, 27),
            "Month-end plan with EndDate keeps exact 2 contiguous cycles and stops rolling");

        // Expired plan exits active view and falls back to replacement plan in same scope
        var activePro = new SubscriptionPlan("pro-2", "ChatGPT Pro", 200m, "2026-11-14", 1, null, true, "Codex");
        var handoffSettings = new HistorySettings { Subscriptions = [canceledAtEnd, activePro] };
        SubscriptionTracker.SetActivePlan(handoffSettings, canceledAtEnd);
        var resolvedNov = SubscriptionTracker.ActivePlan(handoffSettings, "Codex", asOf: new DateOnly(2026, 11, 20));
        Check(resolvedNov?.Id == activePro.Id, "Expired active plan falls back automatically to non-expired plan in same scope");
        SubscriptionTracker.SetActivePlan(handoffSettings, activePro);
        Check(SubscriptionTracker.ActivePlan(handoffSettings, "Codex", new DateOnly(2026, 11, 13)) == canceledAtEnd
            && SubscriptionTracker.ActivePlan(handoffSettings, "Codex", new DateOnly(2026, 11, 14)) == activePro,
            "A preferred replacement takes over on its inclusive start date, preserving the final paid day of the previous plan");
        var plannedAll = future with { ToolScope = "All" };
        var scheduledSettings = new HistorySettings { Subscriptions = [plannedAll, plus] };
        var beforeStart = new DateOnly(2026, 12, 9);
        Check(SubscriptionTracker.ActivePlansForView(scheduledSettings, null, beforeStart).SequenceEqual([plus])
            && SubscriptionTracker.ActivePlansForView(scheduledSettings, null, beforeStart.AddDays(1)).SequenceEqual([plannedAll]),
            "A future all-tools plan does not mask the active per-tool plan until its start date");
        var onlyExpiredSettings = new HistorySettings { Subscriptions = [canceledAtEnd], ActiveSubscriptionId = canceledAtEnd.Id };
        Check(SubscriptionTracker.ActivePlansForView(onlyExpiredSettings, "Codex", asOf: new DateOnly(2026, 11, 20)).Length == 0,
            "When all plans in scope have ended, scope exits active '会员本周期'");

        // 4d-2. One-time 30-day plan natural expiry without explicit EndDate (day 30 valid, day 31 exits & falls back)
        var once30 = new SubscriptionPlan("once-30", "单次 30 天", 20m, "2026-10-01", 1, 30, false, "Codex");
        var day30 = new DateOnly(2026, 10, 30);
        var day31 = new DateOnly(2026, 10, 31);
        var once30Settings = new HistorySettings { Subscriptions = [once30], ActiveSubscriptionId = once30.Id };
        SubscriptionTracker.SetActivePlan(once30Settings, once30);
        Check(!SubscriptionTracker.IsEndedOn(once30, day30) && SubscriptionTracker.IsEndedOn(once30, day31),
            "One-time 30-day plan without EndDate is valid on day 30 (2026-10-30) and ended on day 31 (2026-10-31)");
        Check(SubscriptionTracker.ActivePlan(once30Settings, "Codex", asOf: day30)?.Id == once30.Id
            && SubscriptionTracker.ActivePlansForView(once30Settings, "Codex", asOf: day30).Length == 1,
            "One-time 30-day plan stays active on day 30");
        Check(SubscriptionTracker.ActivePlan(once30Settings, "Codex", asOf: day31) is null
            && SubscriptionTracker.ActivePlansForView(once30Settings, "Codex", asOf: day31).Length == 0
            && SubscriptionTracker.EvaluateCurrentForView([codexPrevCycle], once30Settings, day31, "Codex").Length == 0,
            "One-time 30-day plan exits active current view on day 31");
        var fallbackPlan = new SubscriptionPlan("codex-fallback", "ChatGPT Pro", 100m, "2026-10-20", 1, null, true, "Codex");
        var once30FallbackSettings = new HistorySettings { Subscriptions = [once30, fallbackPlan] };
        SubscriptionTracker.SetActivePlan(once30FallbackSettings, once30);
        Check(SubscriptionTracker.ActivePlan(once30FallbackSettings, "Codex", asOf: day30)?.Id == once30.Id
            && SubscriptionTracker.ActivePlan(once30FallbackSettings, "Codex", asOf: day31)?.Id == fallbackPlan.Id,
            "Naturally expired one-time plan falls back to another valid plan in the same scope on day 31");

        // 4e. Session tree sorting: subtree Token & subtree Cost (unpriced at end, partial keeps *)
        var rootLowOwn = new UsageEntry("root-low", "root-low", null, "主会话", At(2026, 11, 20), "gpt-6.1-sol", @"D:\demo", 100_000, 0, 10_000, 0, "synthetic");
        var childHuge = new UsageEntry("child-huge", "child-huge", "root-low", "子智能体", At(2026, 11, 20), "gpt-6.1-sol", @"D:\demo", 5_000_000, 0, 1_000_000, 0, "synthetic");
        var rootMidSolo = new UsageEntry("root-mid", "root-mid", null, "主会话", At(2026, 11, 20), "gpt-6-astra", @"D:\demo", 2_000_000, 0, 500_000, 0, "synthetic");
        var rootUnpriced = new UsageEntry("root-unpriced", "root-unpriced", null, "主会话", At(2026, 11, 20), "custom-unknown-model", @"D:\demo", 9_000_000, 0, 2_000_000, 0, "synthetic");
        var rootPartial = new UsageEntry("root-partial-1", "root-partial", null, "主会话", At(2026, 11, 20), "gpt-6.1-sol", @"D:\demo", 1_000_000, 0, 100_000, 0, "synthetic");
        var rootPartialUnp = new UsageEntry("root-partial-2", "root-partial", null, "主会话", At(2026, 11, 20), "custom-unknown-model", @"D:\demo", 500_000, 0, 50_000, 0, "synthetic");
        UsageEntry[] sessionSample = [rootLowOwn, childHuge, rootMidSolo, rootUnpriced, rootPartial, rootPartialUnp];
        var byTokens = HistoryQuery.Sessions(sessionSample, sessionSample, settings, SessionSortOrder.SubtreeTokens);
        // Subtree tokens: root-unpriced (11M) > root-low (6.11M incl child) > root-mid (2.5M) > root-partial (1.65M)
        Check(byTokens[0].Id == "root-unpriced" && byTokens[1].Id == "root-low" && byTokens[2].Id == "child-huge" && byTokens[3].Id == "root-mid",
            $"SubtreeTokens ranks parent with large subagent above standalone session and keeps child attached (got {string.Join(",", byTokens.Select(s => s.Id))})");
        var byCost = HistoryQuery.SortSessionTree(byTokens, SessionSortOrder.SubtreeCost);
        // Subtree USD: root-mid (2M*$10 + 0.5M*$50 = $45) > root-low ($20.30) > root-partial ($3*, partial priced) > root-unpriced (completely unpriced -> LAST!)
        Check(byCost[0].Id == "root-mid" && byCost[1].Id == "root-low" && byCost[2].Id == "child-huge" && byCost[3].Id == "root-partial" && byCost[3].SubtreeCost.Display.EndsWith('*') && byCost[^1].Id == "root-unpriced",
            $"SubtreeCost ranks by subtree USD, keeps child under parent, preserves * on partial cost, and puts completely unpriced last (got {string.Join(",", byCost.Select(s => s.Id))})");

        // 5. Persistence round-trip + GUI SubscriptionDialog + Dashboard integration
        string area = Path.Combine(root, "artifacts/tests/subscription-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home");
        Directory.CreateDirectory(Path.Combine(home, "sessions"));
        try
        {
            settings.Save(area);
            var reloaded = HistorySettings.Load(area);
            Check(reloaded.Subscriptions.Count == 1 && reloaded.Subscriptions[0].CostUsd == 20m && reloaded.ActiveSubscriptionId == plus.Id,
                "HistorySettings persists and reloads subscription plans cleanly");
            var fullSettings = new HistorySettings
            {
                Projects = [new ProjectRule(@"D:\demo", "演示项目")],
                DailyTime = "09:30",
                CompactNumbers = false,
                DarkMode = true,
                UseReviewReference = true,
                TreatAllReviewFree = true,
                UseHistoricalDateMerge = false,
                LiveCaptureEnabled = true,
                LiveCapturePort = 51234,
                IncludeAntigravity = false,
                SplitModelByEffort = true,
                Prices = [new ModelPrice("custom-model", 1.5m, 0.2m, 6m)],
                Subscriptions = [plus, agPlan],
                ActiveSubscriptionId = plus.Id,
                ActiveSubscriptionByScope = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Codex"] = plus.Id,
                    ["Antigravity"] = agPlan.Id
                }
            };
            var copied = fullSettings.Clone();
            Check(copied.DailyTime == "09:30" && !copied.CompactNumbers && copied.DarkMode && copied.UseReviewReference
                && copied.TreatAllReviewFree && !copied.UseHistoricalDateMerge && copied.LiveCaptureEnabled
                && copied.LiveCapturePort == 51234 && !copied.IncludeAntigravity && copied.SplitModelByEffort
                && copied.Projects.Count == 1 && copied.Prices.Count == 1 && copied.Subscriptions.Count == 2
                && copied.ActiveSubscriptionId == plus.Id
                && copied.ActiveSubscriptionByScope["codex"] == plus.Id
                && copied.ActiveSubscriptionByScope["antigravity"] == agPlan.Id,
                "HistorySettings.Clone preserves every configuration field and case-insensitive scope lookup");
            copied.Projects.Clear();
            copied.Prices.Clear();
            copied.Subscriptions.Clear();
            copied.ActiveSubscriptionByScope["Codex"] = "mutated";
            copied.ActiveSubscriptionByScope.Remove("Antigravity");
            Check(fullSettings.Projects.Count == 1 && fullSettings.Prices.Count == 1 && fullSettings.Subscriptions.Count == 2
                && fullSettings.ActiveSubscriptionByScope["Codex"] == plus.Id
                && fullSettings.ActiveSubscriptionByScope["Antigravity"] == agPlan.Id,
                "HistorySettings.Clone isolates Projects, Prices, Subscriptions and ActiveSubscriptionByScope from mutations");

            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var sync = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(sync);

            // 4f. Annual one-time & multi-currency (Black Friday Gemini Pro 1-year JP¥14,500)
            var bfPreset = SubscriptionPresets.All.Single(p => p.PlanName == "Google pro 黑五年卡");
            Check(bfPreset.Currency == "JPY" && bfPreset.PaidAmount == 14500m && bfPreset.CycleMonths == 12 && !bfPreset.Recurring && bfPreset.ToolScope == "Antigravity",
                "Black Friday Gemini Pro annual JPY preset is configured with exact 14,500 JPY / 12-month one-time Antigravity scope");
            Check(SubscriptionCurrency.ConvertToUsd("JPY", 14500m, 150m) == 96.67m
                && SubscriptionCurrency.ConvertToUsd("JPY", 14500m, 154m) == 94.16m
                && SubscriptionCurrency.FormatAmount("JPY", 14500m) == "JP¥14,500",
                "JPY to USD conversion and JP¥ formatting are exact");
            var bfPlan = new SubscriptionPlan("bf-jpy", bfPreset.PlanName, SubscriptionCurrency.ConvertToUsd("JPY", 14500m, 150m),
                "2026-11-26", 12, null, false, "Antigravity", PaidCurrency: "JPY", PaidAmount: 14500m, FxPerUsd: 150m);
            var bfCycle = SubscriptionTracker.CurrentCycle(bfPlan, new DateOnly(2026, 12, 8));
            Check(bfCycle.Start == new DateOnly(2026, 11, 26) && bfCycle.End == new DateOnly(2027, 11, 25) && bfCycle.TotalDays == 365 && bfCycle.IsCurrent,
                $"Annual 12-month cycle spans exact 365 days (got {bfCycle.Start}..{bfCycle.End}, days={bfCycle.TotalDays})");
            Check(!SubscriptionTracker.IsEndedOn(bfPlan, new DateOnly(2027, 11, 25)) && SubscriptionTracker.IsEndedOn(bfPlan, new DateOnly(2027, 11, 26)),
                "One-time 1-year plan stays active on final day and expires the next day");
            var bfEval = SubscriptionTracker.Evaluate(bfPlan, bfCycle, [agInCycle], settings, new DateOnly(2026, 12, 8));
            Check(bfEval.PlanCostUsd == 96.67m && bfEval.MonthlyEquivalentUsd == 8.06m
                && bfEval.CompactTooltipLine().Contains("JP¥14,500")
                && bfEval.TooltipLine(false).Contains("1 USD = 150 JPY"),
                $"Annual JPY evaluation computes monthly average ($8.06) and surfaces original JP¥14,500 in tooltips (got monthly={bfEval.MonthlyEquivalentUsd})");
            Check(SubscriptionTracker.DisplayEndDate(bfCycle, bfEval.EffectiveStart, new DateOnly(2026, 12, 8)) == new DateOnly(2026, 12, 8),
                "Active annual billing cycle clamps dashboard display right bound to today rather than next year");
            var prevEndedGpt = new SubscriptionPlan("prev-gpt", "ChatGPT Plus", 20m, "2026-11-05", 1, null, false, "Codex");
            var mixedPrevSettings = new HistorySettings { Subscriptions = [bfPlan, prevEndedGpt] };
            var latestCodexPrev = SubscriptionTracker.LatestCompletedCycle(mixedPrevSettings, "Codex", new DateOnly(2026, 12, 8));
            Check(latestCodexPrev is not null && latestCodexPrev.Plan.Id == prevEndedGpt.Id
                && latestCodexPrev.EffectiveStart == new DateOnly(2026, 11, 5)
                && latestCodexPrev.End == new DateOnly(2026, 12, 4),
                "LatestCompletedCycle finds the user's ended previous GPT cycle (2026-11-05..2026-12-04) in Codex view");
            Check(SubscriptionTracker.LatestCompletedCycle(mixedPrevSettings, "Antigravity", new DateOnly(2026, 12, 8)) is null,
                "Antigravity view with only an active cycle has no completed previous cycle yet");

            // SubscriptionDialog live preview, preset, multi-currency, save & jump
            var freshSettings = new HistorySettings();
            using (var dialog = new SubscriptionDialog([codexInCycle, codexPrevCycle, agInCycle], freshSettings, new DateOnly(2026, 11, 28)))
            {
                dialog.Show(); Application.DoEvents();
                var parts = Children(dialog).ToArray();
                var viewTabs = parts.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会员视图切换");
                Check(viewTabs.SelectedIndex == 1, "Empty settings opens SubscriptionDialog directly on the configuration tab");
                dialog.ApplyPreset(SubscriptionPresets.All.Single(p => p.PlanName == "GPT plus"));
                var startPicker = parts.OfType<DateTimePicker>().Single();
                startPicker.Value = new DateTime(2026, 10, 14);
                parts.OfType<Button>().Single(b => b.Text == "保存方案").PerformClick();
                Application.DoEvents();
                Check(dialog.Changed && freshSettings.Subscriptions.Count == 1
                    && freshSettings.Subscriptions[0] is { Name: "GPT plus", CostUsd: 20m },
                    "SubscriptionDialog saves preset plan cleanly");
                viewTabs.SelectedIndex = 0; Application.DoEvents();
                var grid = parts.OfType<DataGridView>().Single();
                Check(grid.Rows.Count == 2 && grid.Rows[0].Cells[5].Value?.ToString() == "2.00×",
                    $"Dialog historical cycle grid displays 2 cycles with 2.00x ROI (rows={grid.Rows.Count}, cell={grid.Rows[0].Cells[5].Value})");
                Check(grid.Height >= 150 && grid.Visible, $"Historical cycle grid gets generous space on cycles tab (height={grid.Height})");
                var jumpBtn = parts.OfType<Button>().Single(b => b.Text == "在主看板查看此周期");
                var closeBtn = parts.OfType<Button>().Single(b => b.Text == "关闭");
                Check(jumpBtn.Parent!.ClientRectangle.Contains(jumpBtn.Bounds) && closeBtn.Parent!.ClientRectangle.Contains(closeBtn.Bounds),
                    $"Footer buttons are not clipped (jump={jumpBtn.Bounds} in {jumpBtn.Parent.ClientRectangle}, close={closeBtn.Bounds})");
                Check(grid.Columns[0].Width >= grid.Columns[0].GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCells, true)
                    && grid.Columns[1].Width >= grid.Columns[1].GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCells, true),
                    "Billing range and status columns fit their complete displayed values");
                viewTabs.SelectedIndex = 1; Application.DoEvents();
                var upCheck = parts.OfType<CheckBox>().Single(c => c.AccessibleName == "启用周期内中途升级");
                upCheck.Checked = true; Application.DoEvents();
                var method = parts.OfType<ComboBox>().Single(c => c.AccessibleName == "升级折算方式");
                var dateText = parts.OfType<TextBox>().Single(t => t.AccessibleName == "升级生效日期");
                Check(Equals(method.SelectedItem, "原费 + 收据补款") && TextRenderer.MeasureText(dateText.Text, dateText.Font).Width <= dateText.ClientSize.Width,
                    "New upgrades open in receipt mode and their full date fits the editable text area");
                Check(jumpBtn.Parent!.ClientRectangle.Contains(jumpBtn.Bounds),
                    "Expanded upgrade controls keep footer intact");
                upCheck.Checked = false; Application.DoEvents();

                // Apply Black Friday JPY annual preset in dialog, customize rate, and verify persistence
                dialog.ApplyPreset(bfPreset);
                startPicker.Value = new DateTime(2026, 11, 26);
                var fxBox = parts.OfType<TextBox>().Single(t => t.AccessibleName == "参考汇率");
                Check(fxBox.Visible && fxBox.Text == "150", "Selecting JPY preset exposes editable FX rate box initialized to 150");
                fxBox.Text = "154";
                parts.OfType<Button>().Single(b => b.Text == "保存方案").PerformClick();
                Application.DoEvents();
                var savedBf = freshSettings.Subscriptions.Single(s => s.ToolScope == "Antigravity");
                Check(savedBf is { PaidCurrency: "JPY", PaidAmount: 14500m, FxPerUsd: 154m, CostUsd: 94.16m, CycleMonths: 12, Recurring: false },
                    $"Dialog saves JPY annual plan with custom FX rate accurately (got {savedBf})");

                // Switch back to Codex saved plan and test jump
                var planPicker = parts.OfType<ComboBox>().Single(c => c.AccessibleName == "已保存的会员方案");
                planPicker.SelectedIndex = 0; Application.DoEvents();
                jumpBtn.PerformClick();
                Application.DoEvents();
                Check(dialog.JumpRequest is { Start: { Year: 2026, Month: 11, Day: 14 }, End: { Year: 2026, Month: 11, Day: 28 }, ToolScope: "Codex", IsActiveCurrent: true },
                    "Clicking jump button for an active cycle clamps right bound to today");
            }

            var modeSettings = new HistorySettings { Subscriptions = [upgradeBase], ActiveSubscriptionId = upgradeBase.Id };
            using (var modeDialog = new SubscriptionDialog([], modeSettings, new(2026, 11, 30)))
            {
                modeDialog.Show(); Application.DoEvents();
                var parts = Children(modeDialog).ToArray();
                parts.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会员视图切换").SelectedIndex = 1;
                Application.DoEvents();
                var picker = parts.OfType<ComboBox>().Single(c => c.AccessibleName == "升级折算方式");
                var startTime = parts.OfType<TextBox>().Single(t => t.AccessibleName == "周期起始时刻（北京时间）");
                var upTime = parts.OfType<TextBox>().Single(t => t.AccessibleName == "升级时刻（北京时间）");
                var save = parts.OfType<Button>().Single(b => b.Text == "保存方案");
                Check(Equals(picker.SelectedItem, "原费 + 按日新价") && !startTime.Visible && !upTime.Visible,
                    "An existing FullTarget upgrade keeps its original method and hides clock fields");
                var monthly = parts.OfType<TextBox>().Single(t => t.AccessibleName == "升级目标月价美元");
                picker.SelectedItem = "原费 + 收据补款";
                parts.OfType<TextBox>().Single(t => t.AccessibleName == "手动补付美元").Text = "3.45";
                monthly.Clear(); save.PerformClick();
                Check(!modeDialog.Changed && modeSettings.Subscriptions[0].Upgrade!.ProrationMode == "FullTarget",
                    "Receipt input cannot silently zero a later renewal when its monthly price is missing");
                monthly.Text = "100";
                picker.SelectedItem = "按时段补差（估算）";
                startTime.Text = "07:14:38"; upTime.Text = "17:12"; save.PerformClick();
                Check(startTime.Visible && upTime.Visible && modeSettings.Subscriptions[0].Upgrade!.ProrationMode == "FullTarget",
                    "Timed mode displays both clocks and cannot save a partial timestamp");
                upTime.Text = "17:12:43"; save.PerformClick();
                Check(modeSettings.Subscriptions[0].Upgrade is { ProrationMode: "TimedDifference", CycleStartTime: "07:14:38", UpgradeTime: "17:12:43" },
                    "Timed mode saves the two distinct Beijing clock values with seconds");
            }
            using (var reopened = new SubscriptionDialog([], modeSettings, new(2026, 11, 30)))
            {
                reopened.Show(); Application.DoEvents();
                var parts = Children(reopened).ToArray();
                parts.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会员视图切换").SelectedIndex = 1;
                Application.DoEvents();
                Check(parts.OfType<ComboBox>().Any(c => c.AccessibleName == "升级折算方式" && Equals(c.SelectedItem, "按时段补差（估算）"))
                    && parts.OfType<TextBox>().Any(c => c.Visible && c.Text == "07:14:38")
                    && parts.OfType<TextBox>().Any(c => c.Visible && c.Text == "17:12:43"),
                    "Reopening a timed upgrade restores its mode and both editable timestamps");
            }

            // SubscriptionDialog EndDate UI save + ended historical jump returns IsActiveCurrent == false
            var endSettings = new HistorySettings { Subscriptions = [plus], ActiveSubscriptionId = plus.Id };
            using (var endDlg = new SubscriptionDialog([codexInCycle, codexPrevCycle], endSettings, new DateOnly(2026, 11, 28)))
            {
                endDlg.Show(); Application.DoEvents();
                var p = Children(endDlg).ToArray();
                p.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会员视图切换").SelectedIndex = 1;
                Application.DoEvents();
                p.OfType<CheckBox>().Single(c => c.AccessibleName == "设置订阅结束日期").Checked = true;
                p.OfType<TextBox>().Single(t => t.AccessibleName == "订阅结束日期").Text = "2026-11-13";
                p.OfType<Button>().Single(b => b.Text == "保存方案").PerformClick();
                Application.DoEvents();
                var grid = p.OfType<DataGridView>().Single();
                Check(endSettings.Subscriptions[0].EndDate == "2026-11-13" && grid.Rows.Count == 1,
                    $"Setting EndDate in dialog saves and stops rolling cycles (endDate={endSettings.Subscriptions[0].EndDate}, rows={grid.Rows.Count})");
                p.OfType<Button>().Single(b => b.Text == "在主看板查看此周期").PerformClick();
                Application.DoEvents();
                Check(endDlg.JumpRequest is { Start: { Year: 2026, Month: 10, Day: 14 }, End: { Year: 2026, Month: 11, Day: 13 }, IsActiveCurrent: false },
                    "Jumping from an ended plan targets historical custom range rather than active current cycle");
            }

            // Dashboard integration: per-provider KPI badges & dynamic "会员本周期" range preset
            dualSettings.Save(area);
            using (var store = new UsageStore(area))
                store.ReplaceFile("fixture.jsonl", "synthetic", new([codexInCycle, codexPrevCycle, agInCycle], new()));
            var fakeClock = new FixedTimeProvider(new DateTimeOffset(2026, 11, 28, 15, 0, 0, TimeSpan.FromHours(8)));
            using var dashboard = new UsageDashboard(home, area, clock: fakeClock);
            dashboard.Show();
            Pump(() => dashboard.LoadedHistory);
            var controls = Children(dashboard).ToArray();
            var range = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
            Check(range.Items.Contains("会员本周期"), "Configured subscription adds '会员本周期' preset to date range selector");
            var metrics = controls.OfType<MetricsStrip>().Single();
            var toolPicker = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "工具筛选");
            Check(metrics.SubscriptionBadgeText!.Contains("GPT plus 2.00×") && metrics.SubscriptionBadgeText.Contains("Google pro "),
                $"All-tools view shows both GPT and Google badges (got '{metrics.SubscriptionBadgeText}')");
            toolPicker.SelectedIndex = 1; // Codex only
            Pump(() => dashboard.PendingPresentation.IsCompleted && dashboard.PendingTrend.IsCompleted);
            Check(metrics.SubscriptionBadgeText == "GPT plus 2.00×",
                $"Codex view shows only GPT subscription badge (got '{metrics.SubscriptionBadgeText}')");
            range.SelectedItem = "会员本周期";
            Pump(() => dashboard.PendingPresentation.IsCompleted && dashboard.PendingTrend.IsCompleted);
            var firstPicker = controls.OfType<DateTimePicker>().Single(p => p.AccessibleName == "起始日期");
            var lastPicker = controls.OfType<DateTimePicker>().Single(p => p.AccessibleName == "结束日期");
            Check(firstPicker.Value.Date == new DateTime(2026, 11, 14) && lastPicker.Value.Date == new DateTime(2026, 11, 28),
                "Selecting '会员本周期' in Codex view spans cycle start through today");
            toolPicker.SelectedIndex = 2; // Antigravity only
            Pump(() => dashboard.PendingPresentation.IsCompleted && dashboard.PendingTrend.IsCompleted);
            Check(metrics.SubscriptionBadgeText!.StartsWith("Google pro ") && !metrics.SubscriptionBadgeText.Contains("GPT plus"),
                $"Antigravity view shows only Google subscription badge (got '{metrics.SubscriptionBadgeText}')");
            Check(firstPicker.Value.Date == new DateTime(2026, 11, 1) && lastPicker.Value.Date == new DateTime(2026, 11, 28),
                "Switching to Antigravity while on '会员本周期' spans Google cycle start through today");

            // Entry-point simplification checks:
            // 1) 单会话监控 moved under 更多工具; 2) 历史日期归并 moved out of filter bar into 统计详情; 3) 模型页直出按档位拆分 & 仅≥1%
            var legacyBtn = controls.OfType<Button>().Single(b => b.Text == "单会话监控");
            Check(!legacyBtn.Visible, "单会话监控 is collapsed under 更多工具 by default");
            Check(!controls.OfType<CheckBox>().Any(c => c.Text == "历史日期归并"), "历史日期归并 is removed from main dashboard filter bar");
            using (var detailsDlg = new StatisticsDetailsDialog("详情", null, settings))
            {
                var mergeChk = Children(detailsDlg).OfType<CheckBox>().Single(c => c.AccessibleName == "历史日期归并");
                mergeChk.Checked = !mergeChk.Checked;
                Check(detailsDlg.HistoricalMergeChanged, "StatisticsDetailsDialog hosts the 历史日期归并 setting");
            }
            controls.OfType<Button>().Single(b => b.AccessibleName == "导航：模型分析").PerformClick();
            Pump(() => dashboard.PendingPresentation.IsCompleted && dashboard.PendingTrend.IsCompleted);
            var splitEffortChk = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "按推理档位拆分模型");
            var onlyMajorChk = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "图表仅显示用量达到1%的模型");
            Check(splitEffortChk.Visible && onlyMajorChk.Visible, "Model tab surfaces 按档位拆分 and 仅 ≥1% directly without expanding 图表选项");

            // Session tree sort GUI test: preserve collapsed state & selected session row
            toolPicker.SelectedIndex = 0;
            range.SelectedItem = "全部历史";
            Pump(() => dashboard.PendingPresentation.IsCompleted && dashboard.PendingTrend.IsCompleted);
            dashboard.Close();
            Application.DoEvents();

            // Verify expired-only dashboard exits '会员本周期' & session tree UI sort preserves selection/collapse
            string area2 = Path.Combine(area, "ended-and-sort");
            onlyExpiredSettings.Save(area2);
            using (var store = new UsageStore(area2))
                store.ReplaceFile("session-fixture.jsonl", "synthetic", new(sessionSample, new()));
            using var dashboard2 = new UsageDashboard(home, area2, clock: fakeClock);
            dashboard2.Show();
            Pump(() => dashboard2.LoadedHistory);
            var c2 = Children(dashboard2).ToArray();
            var r2 = c2.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
            var fp2 = c2.OfType<DateTimePicker>().Single(p => p.AccessibleName == "起始日期");
            var lp2 = c2.OfType<DateTimePicker>().Single(p => p.AccessibleName == "结束日期");
            var m2 = c2.OfType<MetricsStrip>().Single();
            Check(!r2.Items.Contains("会员本周期") && r2.Items.Contains("上个会员周期"),
                "Expired-only subscription omits '会员本周期' and offers '上个会员周期' to review its data");
            r2.SelectedItem = "上个会员周期";
            Pump(() => dashboard2.PendingPresentation.IsCompleted && dashboard2.PendingTrend.IsCompleted);
            Check(fp2.Value.Date == new DateTime(2026, 10, 14) && lp2.Value.Date == new DateTime(2026, 11, 13)
                && (m2.SubscriptionBadgeText?.Contains("GPT plus") ?? false),
                $"Selecting '上个会员周期' loads the completed GPT cycle dates (2026-10-14..2026-11-13) and its historical ROI badge (badge='{m2.SubscriptionBadgeText}')");
            r2.SelectedItem = "全部历史";
            Pump(() => dashboard2.PendingPresentation.IsCompleted && dashboard2.PendingTrend.IsCompleted);
            var moreTools2 = c2.OfType<Button>().Single(b => b.AccessibleName == "更多工具");
            var sessionsNav2 = c2.OfType<Button>().Single(b => b.AccessibleName == "导航：会话与子任务");
            Check(!sessionsNav2.Visible, "会话与子任务 is collapsed under 更多工具 by default");
            moreTools2.PerformClick();
            Application.DoEvents();
            Check(sessionsNav2.Visible, "Expanding 更多工具 reveals 会话与子任务");
            sessionsNav2.PerformClick();
            Pump(() => dashboard2.PendingPresentation.IsCompleted && dashboard2.PendingTrend.IsCompleted);
            var sessionGrid = c2.OfType<TabControl>().Single().TabPages[3].Controls.Cast<Control>().SelectMany(Children).OfType<DataGridView>().Single();
            var sortSeg = c2.OfType<ChoiceSegments>().Single(s => s.AccessibleName == "会话排序方式");
            // Collapse root-low and select root-low, then switch sort to SubtreeCost
            c2.OfType<Button>().Single(b => b.Text == "收起子任务").PerformClick();
            int lowIdx = Enumerable.Range(0, sessionGrid.Rows.Count).Single(i => (sessionGrid.Rows[i].Tag as SessionUsage)?.Id == "root-low");
            sessionGrid.CurrentCell = sessionGrid.Rows[lowIdx].Cells[0];
            sortSeg.SelectedIndex = 1; // 按含子任务 USD
            Application.DoEvents();
            Check((sessionGrid.CurrentRow?.Tag as SessionUsage)?.Id == "root-low", "Switching session sort preserves selected session");
            var actualRows = Enumerable.Range(0, sessionGrid.Rows.Count).Select(i => (sessionGrid.Rows[i].Tag as SessionUsage)?.Id + ":" + (sessionGrid.Rows[i].Tag as SessionUsage)?.SubtreeCost.Display).ToArray();
            Check((sessionGrid.Rows[0].Tag as SessionUsage)?.Id == "root-mid" && (sessionGrid.Rows[^1].Tag as SessionUsage)?.Id == "root-unpriced",
                $"Session grid reorders roots by subtree USD with unpriced last (got {string.Join(", ", actualRows)})");
            Check(!Enumerable.Range(0, sessionGrid.Rows.Count).Any(i => (sessionGrid.Rows[i].Tag as SessionUsage)?.Id == "child-huge"),
                "Switching session sort preserves collapsed child state");
            dashboard2.Close();
            Application.DoEvents();

            // Verify one-time 30-day plan UI boundary: Day 30 shows 会员本周期 & badge, Day 31 hides both while SubscriptionDialog still shows history
            string area3 = Path.Combine(area, "once30-boundary");
            once30Settings.Save(area3);
            var oct10Entry = new UsageEntry("oct10", "t-oct10", null, "主会话", At(2026, 10, 10), "gpt-6.1-sol", @"D:\demo", 10_000_000, 0, 2_000_000, 0, "synthetic");
            using (var store = new UsageStore(area3))
                store.ReplaceFile("once30.jsonl", "synthetic", new([oct10Entry], new()));

            var day30Clock = new FixedTimeProvider(new DateTimeOffset(2026, 10, 30, 15, 0, 0, TimeSpan.FromHours(8)));
            using (var dashDay30 = new UsageDashboard(home, area3, clock: day30Clock))
            {
                dashDay30.Show();
                Pump(() => dashDay30.LoadedHistory);
                var cd30 = Children(dashDay30).ToArray();
                var rd30 = cd30.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
                var md30 = cd30.OfType<MetricsStrip>().Single();
                Check(rd30.Items.Contains("会员本周期") && !string.IsNullOrEmpty(md30.SubscriptionBadgeText),
                    $"Day 30 dashboard keeps '会员本周期' and ROI badge (hasPreset={rd30.Items.Contains("会员本周期")}, badge='{md30.SubscriptionBadgeText}')");
                dashDay30.Close();
                Application.DoEvents();
            }

            var day31Clock = new FixedTimeProvider(new DateTimeOffset(2026, 10, 31, 15, 0, 0, TimeSpan.FromHours(8)));
            using (var dashDay31 = new UsageDashboard(home, area3, clock: day31Clock))
            {
                dashDay31.Show();
                Pump(() => dashDay31.LoadedHistory);
                var cd31 = Children(dashDay31).ToArray();
                var rd31 = cd31.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
                var md31 = cd31.OfType<MetricsStrip>().Single();
                Check(!rd31.Items.Contains("会员本周期") && string.IsNullOrEmpty(md31.SubscriptionBadgeText),
                    $"Day 31 dashboard removes '会员本周期' and clears ROI badge (hasPreset={rd31.Items.Contains("会员本周期")}, badge='{md31.SubscriptionBadgeText}')");
                dashDay31.Close();
                Application.DoEvents();
            }

            // Historical SubscriptionDialog still views the naturally expired one-time 30-day cycle on Day 31
            using (var histDlg = new SubscriptionDialog([oct10Entry], once30Settings, day31))
            {
                histDlg.Show(); Application.DoEvents();
                var hp = Children(histDlg).ToArray();
                var hGrid = hp.OfType<DataGridView>().Single();
                Check(hGrid.Rows.Count == 1
                    && hGrid.Rows[0].Cells[0].Value?.ToString() == "2026-10-01 — 2026-10-30"
                    && hGrid.Rows[0].Cells[1].Value?.ToString()?.Contains("已结束") == true,
                    $"Historical dialog retains expired one-time 30-day cycle (rows={hGrid.Rows.Count}, range='{hGrid.Rows[0].Cells[0].Value}', status='{hGrid.Rows[0].Cells[1].Value}')");
                hp.OfType<Button>().Single(b => b.Text == "在主看板查看此周期").PerformClick();
                Application.DoEvents();
                Check(histDlg.JumpRequest is { Start: { Year: 2026, Month: 10, Day: 1 }, End: { Year: 2026, Month: 10, Day: 30 }, IsActiveCurrent: false },
                    "Historical dialog jump for naturally expired one-time plan opens custom range with IsActiveCurrent=false");
            }

            // One-time 1-month month-end anchor (2026-01-31 -> 2026-02-27) & Beijing midnight rollover via RefreshTickAsync
            var onceMonthEnd = new SubscriptionPlan("once-me", "单月月底", 20m, "2026-01-31", 1, null, false, "Codex");
            var (meStart, meEnd) = SubscriptionTracker.BoundsForIndex(onceMonthEnd, 0);
            Check(meStart == new DateOnly(2026, 1, 31) && meEnd == new DateOnly(2026, 2, 27),
                $"One-time month-end cycle spans 2026-01-31..2026-02-27 (got {meStart}..{meEnd})");
            Check(!SubscriptionTracker.IsEndedOn(onceMonthEnd, new DateOnly(2026, 2, 27))
                && SubscriptionTracker.IsEndedOn(onceMonthEnd, new DateOnly(2026, 2, 28)),
                "One-time month-end plan is valid on 2026-02-27 and expires on 2026-02-28");

            string area4 = Path.Combine(area, "once-monthend-midnight");
            var meSettings = new HistorySettings { Subscriptions = [onceMonthEnd], ActiveSubscriptionId = onceMonthEnd.Id };
            SubscriptionTracker.SetActivePlan(meSettings, onceMonthEnd);
            meSettings.Save(area4);
            var feb10Entry = new UsageEntry("feb10", "t-feb10", null, "主会话", At(2026, 2, 10), "gpt-6.1-sol", @"D:\demo", 10_000_000, 0, 2_000_000, 0, "synthetic");
            using (var store = new UsageStore(area4))
                store.ReplaceFile("monthend.jsonl", "synthetic", new([feb10Entry], new()));

            var midnightClock = new MutableTimeProvider(new DateTimeOffset(2026, 2, 27, 23, 59, 0, TimeSpan.FromHours(8)));
            using (var dashMe = new UsageDashboard(home, area4, clock: midnightClock))
            {
                dashMe.Show();
                Pump(() => dashMe.LoadedHistory);
                var cme = Children(dashMe).ToArray();
                var rme = cme.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
                var mme = cme.OfType<MetricsStrip>().Single();
                var fpMe = cme.OfType<DateTimePicker>().Single(p => p.AccessibleName == "起始日期");
                var lpMe = cme.OfType<DateTimePicker>().Single(p => p.AccessibleName == "结束日期");
                Check(rme.Items.Contains("会员本周期") && mme.SubscriptionBadgeText == "单月月底 2.00×",
                    $"Before Beijing midnight (2026-02-27 23:59), month-end one-time plan shows preset and badge (hasPreset={rme.Items.Contains("会员本周期")}, badge='{mme.SubscriptionBadgeText}')");
                rme.SelectedItem = "会员本周期";
                Pump(() => dashMe.PendingPresentation.IsCompleted && dashMe.PendingTrend.IsCompleted);
                Check(fpMe.Value.Date == new DateTime(2026, 1, 31) && lpMe.Value.Date == new DateTime(2026, 2, 27),
                    "Selecting '会员本周期' before midnight applies 2026-01-31..2026-02-27");

                // Cross Beijing midnight to 2026-02-28 00:01 +08:00
                midnightClock.Now = new DateTimeOffset(2026, 2, 28, 0, 1, 0, TimeSpan.FromHours(8));
                var tickTask = dashMe.RefreshTickAsync();
                Pump(() => tickTask.IsCompleted);
                tickTask.GetAwaiter().GetResult();
                Pump(() => dashMe.PendingPresentation.IsCompleted && dashMe.PendingTrend.IsCompleted);
                Check(!rme.Items.Contains("会员本周期") && Equals(rme.SelectedItem, "近 30 天") && string.IsNullOrEmpty(mme.SubscriptionBadgeText),
                    $"After Beijing midnight (2026-02-28 00:01), month-end one-time plan exits preset/badge (hasPreset={rme.Items.Contains("会员本周期")}, selected='{rme.SelectedItem}', badge='{mme.SubscriptionBadgeText}')");
                dashMe.Close();
                Application.DoEvents();
            }

            // Custom-range mode also clears ROI badge & preset across Beijing midnight
            var customClock = new MutableTimeProvider(new DateTimeOffset(2026, 2, 27, 23, 59, 0, TimeSpan.FromHours(8)));
            using (var dashCustom = new UsageDashboard(home, area4, clock: customClock))
            {
                dashCustom.Show();
                Pump(() => dashCustom.LoadedHistory);
                var cc = Children(dashCustom).ToArray();
                var rc = cc.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
                var mc = cc.OfType<MetricsStrip>().Single();
                rc.SelectedItem = "自定义";
                Pump(() => dashCustom.PendingPresentation.IsCompleted && dashCustom.PendingTrend.IsCompleted);
                Check(rc.Items.Contains("会员本周期") && mc.SubscriptionBadgeText == "单月月底 2.00×",
                    "Custom range before midnight still displays active month-end badge");
                customClock.Now = new DateTimeOffset(2026, 2, 28, 0, 1, 0, TimeSpan.FromHours(8));
                var tickTask = dashCustom.RefreshTickAsync();
                Pump(() => tickTask.IsCompleted);
                tickTask.GetAwaiter().GetResult();
                Check(!rc.Items.Contains("会员本周期") && string.IsNullOrEmpty(mc.SubscriptionBadgeText),
                    $"Custom range across Beijing midnight removes preset and clears badge (hasPreset={rc.Items.Contains("会员本周期")}, badge='{mc.SubscriptionBadgeText}')");
                dashCustom.Close();
                Application.DoEvents();
            }

            // Historical dialog on 2026-02-28 still displays the expired month-end cycle
            using (var meHistDlg = new SubscriptionDialog([feb10Entry], meSettings, new DateOnly(2026, 2, 28)))
            {
                meHistDlg.Show(); Application.DoEvents();
                var mp = Children(meHistDlg).ToArray();
                var picker = mp.OfType<ComboBox>().Single(c => c.AccessibleName == "已保存的会员方案");
                var mGrid = mp.OfType<DataGridView>().Single();
                Check((picker.SelectedItem?.ToString()?.Contains("已到期") ?? false)
                    && mGrid.Rows.Count == 1
                    && mGrid.Rows[0].Cells[0].Value?.ToString() == "2026-01-31 — 2026-02-27"
                    && (mGrid.Rows[0].Cells[1].Value?.ToString()?.Contains("已结束") ?? false),
                    $"Historical dialog retains month-end expired cycle (picker='{picker.SelectedItem}', range='{mGrid.Rows[0].Cells[0].Value}', status='{mGrid.Rows[0].Cells[1].Value}')");
                mp.OfType<Button>().Single(b => b.Text == "在主看板查看此周期").PerformClick();
                Application.DoEvents();
                Check(meHistDlg.JumpRequest is { Start: { Year: 2026, Month: 1, Day: 31 }, End: { Year: 2026, Month: 2, Day: 27 }, IsActiveCurrent: false },
                    "Historical jump for expired month-end one-time plan targets custom range with IsActiveCurrent=false");
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(area)) Directory.Delete(area, true);
        }

        Console.WriteLine($"PASS: {checks} subscription ROI assertions (billing cycles, month-end rollover, tool scope, projection, persistence, dialog & dashboard badge).");
    }

    public static void Capture(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var sync = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(sync);

        long At(int y, int m, int d) => new DateTimeOffset(y, m, d, 12, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        var agSample = Enumerable.Range(0, 12).Select(i =>
            new UsageEntry($"ag-{i}", $"t-ag-{i}", null, "主会话", At(2026, 11, 26) + i * 86_400_000L, "gemini-4-neon", @"D:\demo", 28_000_000, 22_000_000, 1_500_000, 0, "synthetic")
            {
                Context = UsageContext.Unknown with { Provider = AntigravityDbReader.ProviderName }
            }).ToArray();
        var bfPlan = new SubscriptionPlan("bf-jpy", "Google pro 黑五年卡", 96.67m, "2026-11-26", 12, null, false, "Antigravity",
            PaidCurrency: "JPY", PaidAmount: 14500m, FxPerUsd: 150m);
        var gptPlan = new SubscriptionPlan("gpt-1", "ChatGPT Plus", 20m, "2026-11-05", 1, null, true, "Codex");
        var settings = new HistorySettings { Subscriptions = [bfPlan, gptPlan], ActiveSubscriptionId = bfPlan.Id };
        SubscriptionTracker.SetActivePlan(settings, bfPlan);
        SubscriptionTracker.SetActivePlan(settings, gptPlan);

        void SaveShot(Form form, string file)
        {
            Application.DoEvents();
            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
            bmp.Save(Path.Combine(outputDir, file));
        }

        foreach (bool dark in new[] { false, true })
        {
            ThemeService.Configure(dark);
            string suffix = dark ? "dark" : "light";
            using var dlg = new SubscriptionDialog(agSample, settings.Clone(), new DateOnly(2026, 12, 8), "Antigravity");
            dlg.Show();
            SaveShot(dlg, $"sub-cycles-{suffix}.png");
            var parts = Children(dlg).ToArray();
            parts.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会员视图切换").SelectedIndex = 1;
            SaveShot(dlg, $"sub-editor-jpy-{suffix}.png");
            parts.OfType<CheckBox>().Single(c => c.AccessibleName == "启用周期内中途升级").Checked = true;
            SaveShot(dlg, $"sub-editor-upgrade-{suffix}.png");
            dlg.Close();
        }
        ThemeService.Configure(false);
        Console.WriteLine("CAPTURED: " + outputDir);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow.ToUniversalTime();
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }
}
