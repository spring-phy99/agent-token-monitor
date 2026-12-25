using System.Reflection;
using CodexTokenMonitor;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

internal static class WorkBuddyTests
{
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            checks++;
            if (!ok) throw new InvalidOperationException("WorkBuddy test failed: " + why);
        }

        string tempRoot = Path.Combine(root, "artifacts", "tests", "workbuddy-" + Guid.NewGuid().ToString("N")[..8]);
        string codexHome = Path.Combine(tempRoot, "codex-home");
        string agHome = Path.Combine(tempRoot, "ag-home");
        string wbHome = Path.Combine(tempRoot, "wb-home");
        string dataDir = Path.Combine(tempRoot, "data");

        try
        {
            Directory.CreateDirectory(codexHome);
            Directory.CreateDirectory(agHome);
            string projectSlug = Path.Combine(wbHome, "projects", "D-DemoProject");
            string mainSessionId = "aaaaaaaa-1111-2222-3333-444444444444";
            string subDir = Path.Combine(projectSlug, mainSessionId, "subagents");
            Directory.CreateDirectory(subDir);

            long t1 = DateTimeOffset.Parse("2026-12-24T10:00:00+08:00").ToUnixTimeMilliseconds();
            long t2 = DateTimeOffset.Parse("2026-12-24T10:05:00+08:00").ToUnixTimeMilliseconds();
            long t3 = DateTimeOffset.Parse("2026-12-24T10:06:00+08:00").ToUnixTimeMilliseconds();

            string mainLog = Path.Combine(projectSlug, mainSessionId + ".jsonl");
            File.WriteAllLines(mainLog, [
                $$$"""{"id":"u1","timestamp":{{{t1}}},"type":"message","role":"user","sessionId":"{{{mainSessionId}}}","cwd":"D:\\DemoProject","__codebuddyLocal":{"sensitiveUserInputReviewed":true}} """,
                $$$"""{"id":"t1","timestamp":{{{t1 + 500}}},"type":"ai-title","aiTitle":"WorkBuddy 文献分析任务","sessionId":"{{{mainSessionId}}}","cwd":"D:\\DemoProject"} """,
                $$$"""{"id":"f1","timestamp":{{{t1 + 2000}}},"type":"function_call","sessionId":"{{{mainSessionId}}}","cwd":"D:\\DemoProject","providerData":{"conversationRequestId":"req-1","messageId":"msg-1","model":"deepseek-v4.1-flash","requestModelId":"deepseek-v4.1-flash","requestModelName":"DeepSeek-V4.1-Flash","agent":"cli","rawUsage":{"prompt_tokens":10000,"completion_tokens":400,"total_tokens":10400,"cached_tokens":0,"prompt_cache_hit_tokens":7500,"prompt_cache_miss_tokens":2500,"prompt_cache_write_tokens":200,"completion_thinking_tokens":0,"credit":12.5,"quota":{"model":"deepseek-v4.1-flash","percent":25,"reset_at":"{{{t1 / 1000 + 86400}}}","shared_models":[]},"prompt_tokens_details":{"cached_tokens":7500},"completion_tokens_details":{"reasoning_tokens":120} } } } """,
                // Duplicate messageId emitted by model-usage (must deduplicate cleanly without double-counting)
                $$$"""{"id":"f1-dup","timestamp":{{{t1 + 2100}}},"type":"model-usage","sessionId":"{{{mainSessionId}}}","cwd":"D:\\DemoProject","providerData":{"conversationRequestId":"req-1","messageId":"msg-1","model":"deepseek-v4.1-flash","agent":"cli","rawUsage":{"prompt_tokens":10000,"completion_tokens":400,"total_tokens":10400,"credit":12.5,"prompt_tokens_details":{"cached_tokens":7500},"completion_tokens_details":{"reasoning_tokens":120} } } } """,
                $$$"""{"id":"m2","timestamp":{{{t2}}},"type":"message","role":"assistant","sessionId":"{{{mainSessionId}}}","cwd":"D:\\DemoProject","providerData":{"conversationRequestId":"req-2","messageId":"msg-2","model":"hy4.1-flash-free","requestModelId":"hy4.1-flash","agent":"cli","rawUsage":{"prompt_tokens":20000,"completion_tokens":600,"total_tokens":20600,"credit":0,"quota":{"model":"hy4.1-flash","percent":40,"reset_at":"{{{t2 / 1000 + 86400}}}","shared_models":[]},"prompt_tokens_details":{"cached_tokens":18000},"completion_tokens_details":{"reasoning_tokens":50} } } } """
            ]);

            string subLog = Path.Combine(subDir, "agent-sub01.jsonl");
            File.WriteAllLines(subLog, [
                $$$"""{"id":"su1","timestamp":{{{t3}}},"type":"function_call","sessionId":"sub-session-01","cwd":"D:\\DemoProject","providerData":{"conversationRequestId":"req-sub","messageId":"msg-sub-1","model":"kimi-k3","requestModelId":"custom-local:Kimi/Kimi-K3","agent":"general-purpose","isSubAgent":true,"rawUsage":{"prompt_tokens":5000,"completion_tokens":300,"total_tokens":5300,"prompt_tokens_details":{"cached_tokens":1000},"completion_tokens_details":{"reasoning_tokens":180} } } } """
            ]);

            // 1. Direct reader verification
            var parsedMain = WorkBuddyLogReader.ReadFile(mainLog);
            Check(parsedMain.Title == "WorkBuddy 文献分析任务", "Main session ai-title extracted");
            Check(parsedMain.ProjectPath == @"D:\DemoProject", "Main session cwd extracted");
            Check(parsedMain.Entries.Length == 2, $"Duplicate messageId deduplicated to 2 entries (got {parsedMain.Entries.Length})");
            Check(parsedMain.Entries[0].IsWorkBuddy && !parsedMain.Entries[0].IsCodex && parsedMain.Entries[0].ToolName == "WorkBuddy", "Entry marked as WorkBuddy");
            Check(parsedMain.Entries[0].Input == 10000 && parsedMain.Entries[0].Cached == 7500 && parsedMain.Entries[0].Output == 400 && parsedMain.Entries[0].Reasoning == 120, "Cache and reasoning subsets parsed accurately");
            Check(parsedMain.Entries[0].Model == "deepseek-v4.1-flash" && parsedMain.Entries[1].Model == "hy4.1-flash-free", "Models normalized cleanly");

            var parsedSub = WorkBuddyLogReader.ReadFile(subLog);
            Check(parsedSub.ParentId == mainSessionId && parsedSub.Entries.Length == 1, "Subagent parentId linked from folder structure");
            Check(parsedSub.Entries[0].ParentId == mainSessionId && parsedSub.Entries[0].Agent == "子智能体", "Subagent entry carries parentId and role");
            Check(parsedSub.Entries[0].Model == "kimi-k3" && parsedSub.Entries[0].Reasoning == 180, "Subagent model and reasoning parsed");

            // 2. HistoryCollector + incremental metadata skip + append update
            var report1 = HistoryCollector.Collect(codexHome, dataDir, workbuddyHome: wbHome, antigravityHome: agHome);
            Check(report1.Failed == 0 && report1.Updated == 2 && report1.Records == 3, $"Initial collect imported 2 files / 3 records (got updated={report1.Updated}, records={report1.Records}, failed={report1.Failed})");

            var report2 = HistoryCollector.Collect(codexHome, dataDir, workbuddyHome: wbHome, antigravityHome: agHome);
            Check(report2.Updated == 0 && report2.MetadataSkipped == 2 && report2.Records == 3, $"Second collect skipped 2 unchanged WorkBuddy files (updated={report2.Updated}, skipped={report2.MetadataSkipped})");

            // Append a new message to mainLog and verify re-collection picks it up
            File.AppendAllLines(mainLog, [
                $$$"""{"id":"m3","timestamp":{{{t3 + 60_000}}},"type":"message","role":"assistant","sessionId":"{{{mainSessionId}}}","cwd":"D:\\DemoProject","providerData":{"conversationRequestId":"req-3","messageId":"msg-3","model":"glm-5.3-flash","agent":"cli","rawUsage":{"prompt_tokens":8000,"completion_tokens":200,"total_tokens":8200,"credit":3.25,"prompt_tokens_details":{"cached_tokens":4000},"completion_tokens_details":{"reasoning_tokens":0} } } } """
            ]);
            var report3 = HistoryCollector.Collect(codexHome, dataDir, workbuddyHome: wbHome, antigravityHome: agHome);
            Check(report3.Updated == 1 && report3.Records == 4, $"Appended WorkBuddy entry collected (updated={report3.Updated}, records={report3.Records})");

            var titles = HistoryCollector.Titles(codexHome, antigravityHome: agHome, workbuddyHome: wbHome);
            Check(titles.TryGetValue(mainSessionId, out string? foundTitle) && foundTitle == "WorkBuddy 文献分析任务", "HistoryCollector.Titles includes WorkBuddy ai-title");

            // 3. Accounting, API pricing, quota trends, credits, speed tier, and subscription scope isolation
            using var store = new UsageStore(dataDir);
            var storedEntries = store.ReadSnapshot().Records;
            Check(storedEntries.Length == 4 && storedEntries.All(e => e.IsWorkBuddy), "UsageStore round-trips WorkBuddy provider context");

            var wbCost = ApiPricing.Estimate(storedEntries, new HistorySettings());
            Check(wbCost.Priced == 3 && wbCost.Unpriced == 1 && wbCost.Usd > 0m,
                $"Public API prices cover deepseek-v4.1-flash, hy4.1-flash-free, glm-5.3-flash while leaving unverified kimi-k3 unpriced (priced={wbCost.Priced}, unpriced={wbCost.Unpriced}, usd={wbCost.Usd})");

            var quotaNow = DateTimeOffset.Parse("2026-12-24T12:00:00+08:00");
            var quotaTrend = QuotaTrendData.Read(dataDir, quotaNow, fullHistory: true);
            var dsPool = quotaTrend.Pools.FirstOrDefault(p => p.Tool == "WorkBuddy" && p.Pool == "deepseek-v4.1-flash");
            var hyPool = quotaTrend.Pools.FirstOrDefault(p => p.Tool == "WorkBuddy" && p.Pool == "hy4.1-flash");
            Check(dsPool is not null && dsPool.PrimaryWindowMinutes == 1440 && dsPool.Weekly.Latest?.Percent == 75,
                $"WorkBuddy deepseek quota remaining=75% parsed (got {dsPool?.Weekly.Latest?.Percent})");
            Check(hyPool is not null && hyPool.Weekly.Latest?.Percent == 60,
                $"WorkBuddy hy4.1-flash quota remaining=60% parsed (got {hyPool?.Weekly.Latest?.Percent})");
            Check(quotaTrend.WorkBuddyCredits is { ChargedRequests: 2 } wbCred
                && Math.Abs(wbCred.TotalCredits - 15.75) < 0.001
                && Math.Abs(wbCred.TodayCredits - 15.75) < 0.001
                && wbCred.TopModels.Length == 2
                && wbCred.DailyTotals.Length == 1,
                $"WorkBuddy credit history deduplicates and sums to 15.75 (got total={quotaTrend.WorkBuddyCredits?.TotalCredits}, reqs={quotaTrend.WorkBuddyCredits?.ChargedRequests})");

            var speedSummary = SpeedTierSummary.Build(storedEntries, treatAllReviewFree: false);
            Check(speedSummary.TotalRequests == 0, "SpeedTierSummary excludes WorkBuddy from Codex speed denominator");

            var wbEntry = storedEntries[0];
            Check(!SubscriptionTracker.MatchesToolScope(wbEntry, "Codex"), "Codex subscription excludes WorkBuddy");
            Check(!SubscriptionTracker.MatchesToolScope(wbEntry, "Antigravity"), "Antigravity subscription excludes WorkBuddy");
            Check(SubscriptionTracker.MatchesToolScope(wbEntry, "WorkBuddy"), "WorkBuddy subscription matches WorkBuddy");
            Check(SubscriptionTracker.MatchesToolScope(wbEntry, "All"), "All-tools subscription matches WorkBuddy");

            // 4. SessionCatalog + SessionReader live monitoring
            var catalog = new SessionCatalog(codexHome, antigravityHome: agHome, workbuddyHome: wbHome);
            var sessions = catalog.Refresh();
            Check(sessions.Length == 1 && sessions[0].Tool == "WorkBuddy" && sessions[0].Title == "WorkBuddy 文献分析任务", "SessionCatalog discovers WorkBuddy main session with title");
            using var reader = new SessionReader();
            reader.Update(sessions[0].Paths);
            Check(reader.Measurements.Samples.Count == 3 && reader.Measurements.Model == "glm-5.3-flash", "SessionReader parses live WorkBuddy session samples");

            // 5. UsageDashboard GUI tool-switcher integration (Codex + WorkBuddy)
            // Seed a Codex entry so we verify mixed Codex + WorkBuddy filtering in the real UI
            var codexEntry = new UsageEntry(UsageEntry.Hash("codex-seed-1"), "codex-thread-1", null, "主会话", t1,
                "gpt-6.3-astra", @"D:\CodexProject", 2000, 1000, 500, 100, "逐请求记录");
            store.ReplaceFile("seed-codex", "seed-fp", new ParsedHistory([codexEntry], new ParseDiagnostics()), null);

            DashboardTests.RunOnDesktop(() =>
            {
                using var window = new UsageDashboard(codexHome, dataDir, antigravityHome: agHome, workbuddyHome: wbHome);
                window.Show();
                DashboardTests.Settle(window);
                var controls = AllControls(window).ToArray();
                var homeTools = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "主页工具筛选");
                var homeRange = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "主页时间范围");
                var quota = controls.OfType<HomeQuotaCard>().Single();
                var home = controls.OfType<HomeOverviewSurface>().Single();

                Check(homeTools.Items.Cast<string>().SequenceEqual(["全部工具", "Codex", "Antigravity", "WorkBuddy"]),
                    "Home tool switcher exposes all 4 tools when WorkBuddy is present");
                var initialRangeItems = homeRange.Items.Cast<string>().ToArray();
                int initialToolsLeft = homeTools.Left;

                homeTools.SelectedItem = "WorkBuddy";
                DashboardTests.Settle(window);
                Check(homeRange.Items.Cast<string>().SequenceEqual(initialRangeItems) && homeTools.Left == initialToolsLeft,
                    "Switching to WorkBuddy keeps top-bar date options and tool-switcher X position fixed");
                Check(home.CurrentData is not null && home.CurrentData.PeriodTotals.Requests == 4 && home.CurrentData.WorkBuddyRequests == 4,
                    $"WorkBuddy filter isolates the 4 WorkBuddy requests (got {home.CurrentData?.PeriodTotals.Requests})");
                Check(quota.AccessibleDescription?.Contains("WorkBuddy 不采集额度") == true,
                    "HomeQuotaCard reports Codex-only notice for WorkBuddy");

                homeTools.SelectedItem = "全部工具";
                DashboardTests.Settle(window);
                Check(home.CurrentData is not null && home.CurrentData.PeriodTotals.Requests == 5 && home.CurrentData.WorkBuddyRequests == 4,
                    $"All-tools view sums Codex + WorkBuddy (got total={home.CurrentData?.PeriodTotals.Requests}, wb={home.CurrentData?.WorkBuddyRequests})");

                // 6. Data source toggle switches (exclude WorkBuddy -> exclude Codex -> last-one guard -> re-enable)
                var sourcesBtn = controls.OfType<Button>().Single(b => b.AccessibleName == "统计来源");
                var codexChk = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "统计 Codex 数据");
                var agChk = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "统计 Antigravity 数据");
                var wbChk = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "统计 WorkBuddy 数据");

                wbChk.Checked = false;
                DashboardTests.Settle(window);
                Check(sourcesBtn.Text == "统计来源 (2/3)", $"Button badge reflects disabled source (got '{sourcesBtn.Text}')");
                Check(!homeTools.Items.Cast<string>().Contains("WorkBuddy"), "Disabled WorkBuddy removed from top tool switcher");
                Check(home.CurrentData is not null && home.CurrentData.PeriodTotals.Requests == 1 && home.CurrentData.WorkBuddyRequests == 0,
                    $"Unchecking WorkBuddy excludes its 4 records from totals (got {home.CurrentData?.PeriodTotals.Requests})");
                Check(HistorySettings.Load(dataDir).IncludeWorkBuddy == false, "IncludeWorkBuddy=false persisted to settings.json");

                codexChk.Checked = false;
                DashboardTests.Settle(window);
                Check(sourcesBtn.Text == "统计来源 (1/3)", $"Button badge shows 1/3 enabled (got '{sourcesBtn.Text}')");
                Check(home.CurrentData is not null && home.CurrentData.PeriodTotals.Requests == 0,
                    "Disabling both WorkBuddy and Codex excludes both from totals");
                Check(quota.AccessibleDescription?.Contains("已关闭 Codex") == true,
                    "Quota card shows Codex-disabled message when Codex source is unchecked");

                // Guard: attempting to uncheck the last remaining source (Antigravity) must keep it checked
                agChk.Checked = false;
                DashboardTests.Settle(window);
                Check(agChk.Checked && HistorySettings.Load(dataDir).IncludeAntigravity,
                    "Guard prevents disabling all three data sources simultaneously");

                // Re-enabling WorkBuddy and Codex restores all historical records without loss
                codexChk.Checked = true;
                wbChk.Checked = true;
                DashboardTests.Settle(window);
                Check(sourcesBtn.Text == "统计来源", $"Re-enabling all sources clears badge (got '{sourcesBtn.Text}')");
                Check(home.CurrentData is not null && home.CurrentData.PeriodTotals.Requests == 5 && home.CurrentData.WorkBuddyRequests == 4,
                    $"Re-enabling restores all 5 records without data loss (got {home.CurrentData?.PeriodTotals.Requests})");
                window.Close();
            });

            // 7. Collector respects IncludeWorkBuddy=false without deleting already-indexed records
            var pausedSettings = HistorySettings.Load(dataDir);
            pausedSettings.IncludeWorkBuddy = false;
            pausedSettings.IncludeCodex = false;
            pausedSettings.Save(dataDir);
            var pausedReport = HistoryCollector.Collect(codexHome, dataDir, workbuddyHome: wbHome, antigravityHome: agHome);
            Check(pausedReport.Failed == 0 && pausedReport.Updated == 0 && pausedReport.Files == 0,
                $"Collector skips disabled sources cleanly (files={pausedReport.Files}, updated={pausedReport.Updated}, failed={pausedReport.Failed})");
            Check(store.ReadSnapshot().Records.Length == 5, "Pausing collection preserves existing historical records in SQLite");

            Console.WriteLine($"PASS: {checks} WorkBuddy assertions (JSONL parsing, dedup, subagents, incremental collect, scope isolation, live reader, dashboard UI & source toggles).");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static IEnumerable<Control> AllControls(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var child in AllControls(c)) yield return child;
        }
    }
}
