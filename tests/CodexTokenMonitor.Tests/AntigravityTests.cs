using System.Text;
using CodexTokenMonitor;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class AntigravityTests
{
    public static void Run(string root)
    {
        UiMotion.TestEnabled = false;
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Antigravity: " + why); }

        string area = Path.Combine(root, "artifacts", "tests", "antigravity-" + Guid.NewGuid().ToString("N"));
        string codexHome = Path.Combine(area, "codex-home");
        string agHome = Path.Combine(area, "ag-home");
        string dataDir = Path.Combine(area, "data");
        try
        {
            Directory.CreateDirectory(Path.Combine(codexHome, "sessions"));
            Directory.CreateDirectory(Path.Combine(agHome, "conversations"));

            // 1. Create synthetic Codex session with two effort tiers (xhigh + high).
            string codexLog = Path.Combine(codexHome, "sessions", "rollout-effort.jsonl");
            var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);
            File.WriteAllLines(codexLog,
            [
                $$$$"""{"timestamp":"{{{{t0:O}}}}","type":"session_meta","payload":{"id":"codex-s1","model":"gpt-6.2-sol","cwd":"D:\\demo\\监控项目","originator":"codex_cli_rs"}}""",
                $$$$"""{"timestamp":"{{{{t0.AddSeconds(1):O}}}}","type":"turn_context","payload":{"model":"gpt-6.2-sol","effort":"xhigh","cwd":"D:\\demo\\监控项目","turn_id":"t1"}}""",
                $$$$"""{"timestamp":"{{{{t0.AddSeconds(5):O}}}}","type":"token_usage_record","payload":{"response_id":"c-r1","turn_id":"t1","usage":{"input_tokens":10000,"cached_input_tokens":6000,"output_tokens":1000,"reasoning_output_tokens":400}}}""",
                $$$$"""{"timestamp":"{{{{t0.AddSeconds(6):O}}}}","type":"turn_context","payload":{"model":"gpt-6.2-sol","effort":"high","cwd":"D:\\demo\\监控项目","turn_id":"t2"}}""",
                $$$$"""{"timestamp":"{{{{t0.AddSeconds(10):O}}}}","type":"token_usage_record","payload":{"response_id":"c-r2","turn_id":"t2","usage":{"input_tokens":5000,"cached_input_tokens":2000,"output_tokens":500,"reasoning_output_tokens":100}}}"""
            ]);

            // 2. Create synthetic Antigravity conversation_summaries.db + parent/child conversation DBs.
            string parentId = "ag-parent-1";
            string childId = "ag-child-1";
            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 15;
            CreateSummaryDb(Path.Combine(agHome, "conversation_summaries.db"),
            [
                (parentId, "Antigravity 主任务", "[\"file:///D%3A/demo/%E7%9B%91%E6%8E%A7%E9%A1%B9%E7%9B%AE\"]", "", "", 0),
                (childId, "Browser 子任务", "[\"file:///D%3A/demo/%E7%9B%91%E6%8E%A7%E9%A1%B9%E7%9B%AE\"]", parentId, "browser", 1)
            ]);
            CreateConversationDb(Path.Combine(agHome, "conversations", parentId + ".db"),
                [
                    // Gemini 4 Neon (High): uncached 2000 + cacheRead 8000 = 10000 total input, 500 output (300 thinking), TTFT 4.0s, stream 2.5s => 200 tok/s
                    (0, 1, "ag-r1", "gemini-4-neon", "Gemini 4 Neon (High)", 2000, 8000, 500, 300, nowSec - 10, 4, 0, 2, 500_000_000),
                    // Claude Sonnet 5.5 (Medium): uncached 3000 + cacheRead 1000 = 4000 total input, 400 output (no thinking), TTFT 2.0s, stream 4.0s => 100 tok/s
                    (1, 3, "ag-r2", "claude-sonnet-5-5-medium", "Claude Sonnet 5.5 (Medium)", 3000, 1000, 399, null, nowSec - 2, 2, 0, 4, 0),
                    (2, 4, "invalid", "unknown", "", long.MaxValue, 1, 10, null, nowSec - 2, 2, 0, 1, 0),
                    (3, 5, "ag-r2", "claude-sonnet-5-5-medium", "Claude Sonnet 5.5 (Medium)", 3000, 1000, 400, null, nowSec - 2, 2, 0, 4, 0)
                ],
                latestStepType: 15, latestStepStatus: 3);
            CreateConversationDb(Path.Combine(agHome, "conversations", childId + ".db"),
                [
                    // Gemini 4 Hydrogen (High): uncached 1000 + cacheRead 0, 200 output (50 thinking), TTFT 1.0s, stream 0.5s => 400 tok/s
                    (0, 1, "ag-c1", "gemini-4-hydrogen-tiered-high", "Gemini 4 Hydrogen (High)", 1000, 0, 200, 50, nowSec - 5, 1, 0, 0, 500_000_000)
                ],
                latestStepType: 132, latestStepStatus: 2);

            // 3. Collect both sources into unified store.
            var scan = HistoryCollector.Collect(codexHome, dataDir, antigravityHome: agHome);
            Check(scan.Failed == 0 && scan.Records == 5, $"Unified scan indexed all 5 records (got {scan.Records}, failed {scan.Failed})");

            // Second collect with no file changes must skip all files cleanly.
            var second = HistoryCollector.Collect(codexHome, dataDir, antigravityHome: agHome);
            Check(second.Updated == 0 && second.Unchanged == 3, $"Second scan skips unchanged Codex + Antigravity sources (updated={second.Updated}, unchanged={second.Unchanged})");

            using var store = new UsageStore(dataDir);
            var all = store.ReadAll();
            Check(all.Length == 5, "Store returns all 5 entries");

            var codexEntries = HistoryQuery.Apply(all, new(Tool: "Codex"), new());
            var agEntries = HistoryQuery.Apply(all, new(Tool: "Antigravity"), new());
            Check(codexEntries.Length == 2 && agEntries.Length == 3, "Tool filter cleanly separates Codex (2) and Antigravity (3)");
            Check(codexEntries.Single(e => e.ResponseId == "c-r1").Effort == "xhigh"
                && codexEntries.Single(e => e.ResponseId == "c-r2").Effort == "high", "Codex effort tiers extracted from turn_context");

            var neon = agEntries.Single(e => e.ResponseId == "ag-r1");
            Check(neon.Model == "gemini-4-neon" && neon.Effort == "high"
                && neon.Input == 10000 && neon.Cached == 8000 && neon.Output == 500 && neon.Reasoning == 300
                && neon.Project.Equals(@"D:\demo\监控项目", StringComparison.OrdinalIgnoreCase),
                "Antigravity normalizes uncached+cacheRead into canonical Input/Cached, preserves thinking subset, effort, and Chinese workspace URI");

            var claude = agEntries.Single(e => e.ResponseId == "ag-r2");
            Check(claude.Model == "claude-sonnet-5-5" && claude.Effort == "medium" && claude.Reasoning is null,
                "Antigravity strips known effort suffix into Effort and preserves null reasoning when absent");

            var child = agEntries.Single(e => e.ResponseId == "ag-c1");
            Check(child.Model == "gemini-4-hydrogen" && child.Effort == "high" && child.ParentId == parentId && child.Agent == "子智能体",
                "Antigravity child conversation preserves parent linkage and subagent role");

            // 4. Verify pricing for Gemini 4 Neon, Gemini 4 Hydrogen, Claude Sonnet 5.5, and unified project merge.
            var neonCost = ApiPricing.Estimate([neon], new());
            // (2000 * 3 + 8000 * 0.15 + 500 * 15) / 1e6 = (6000 + 1200 + 7500) / 1e6 = 0.0147
            Check(neonCost.Priced == 1 && neonCost.Usd == 0.0147m, $"Gemini 4 Neon pricing exact (got {neonCost.Usd})");
            var claudeCost = ApiPricing.Estimate([claude], new());
            // (3000 * 2 + 1000 * 0.1 + 400 * 10) / 1e6 = (6000 + 100 + 4000) / 1e6 = 0.0101
            Check(claudeCost.Priced == 1 && claudeCost.Usd == 0.0101m, $"Claude Sonnet 5.5 pricing exact (got {claudeCost.Usd})");
            var hydroCost = ApiPricing.Estimate([child], new());
            // (1000 * 1.5 + 0 + 200 * 7.5) / 1e6 = 3000 / 1e6 = 0.003
            Check(hydroCost.Priced == 1 && hydroCost.Usd == 0.003m, $"Gemini 4 Hydrogen pricing exact (got {hydroCost.Usd})");

            // 5. Verify Antigravity real-time speed source (streaming duration excluding TTFT + stage detection).
            using (var live = new LiveSpeedSource(codexHome, antigravityHome: agHome))
            {
                var reading = live.Poll(parentId, DateTimeOffset.UtcNow);
                Check(reading.Session?.Tool == "Antigravity" && reading.Latest?.Model == "claude-sonnet-5-5"
                    && reading.Latest?.Effort == "medium"
                    && reading.Latest?.DurationMs == 4000d && reading.Latest?.TtftMs == 2000d
                    && reading.Latest?.Rate == 100d,
                    $"Antigravity live speed computes exact TTFT-excluded rate (rate={reading.Latest?.Rate}, ttft={reading.Latest?.TtftMs})");
                var childReading = live.Poll(childId, DateTimeOffset.UtcNow);
                Check(childReading.Stage == "tools" && childReading.Latest?.Rate == 400d,
                    $"Antigravity running tool step detected as stage=tools with 400 tok/s (stage={childReading.Stage}, rate={childReading.Latest?.Rate})");
            }
            string parentDb = Path.Combine(agHome, "conversations", parentId + ".db");
            using (var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = parentDb, Pooling = false }.ToString()))
            {
                writer.Open();
                using var command = writer.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=WAL;";
                Check((string?)command.ExecuteScalar() == "wal", "Fixture uses WAL");
                using var pending = writer.BeginTransaction();
                command.Transaction = pending;
                command.CommandText = "UPDATE steps SET status=2 WHERE idx=(SELECT max(idx) FROM steps);";
                command.ExecuteNonQuery();
                var before = AntigravityDbReader.ReadConversation(parentDb);
                Check(before.Stage == "idle" && before.Samples.Length == 2 && before.Entries.Length == 2 &&
                    before.Samples[^1].Usage.Output == 400, "Read-only WAL snapshot skips overflow and uses the latest revision of each response while a writer is active");
                pending.Commit();
                Check(AntigravityDbReader.ReadConversation(parentDb).Stage == "generating", "Committed WAL changes are visible to the next read");
            }
            byte[] overflowVarint = [.. Enumerable.Repeat((byte)0x80, 9), 0x02];
            int offset = 0;
            Check(!ProtobufWire.TryReadVarint(overflowVarint, ref offset, out _), "A tenth byte wider than one bit is rejected");
            Check(ProtobufWire.ReadDurationMs(PbDuration(2, 1_000_000_000)) is null &&
                ProtobufWire.ReadTimestampMs(PbTimestamp(nowSec, 1_000_000_000)) is null,
                "Invalid nanos cannot bias time or generation rate");

            // 6. Verify Dashboard GUI: tool filter, effort split, and share column.
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var sync = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(sync);
            using var window = new UsageDashboard(codexHome, dataDir, antigravityHome: agHome);
            window.Show();
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(10); }
            Check(window.LoadedHistory, "Dashboard loads unified Codex + Antigravity data");

            var controls = Descendants(window).ToArray();
            var toolFilter = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "工具筛选");
            var splitCheck = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "按推理档位拆分模型");
            var tabs = controls.OfType<TabControl>().Single();
            Check(toolFilter.Visible, "Tool switcher is visible when Antigravity data is present");

            // Switch to Models tab, verify share column and effort split.
            tabs.SelectedIndex = 2; Application.DoEvents();
            var modelGrid = Descendants(tabs.SelectedTab!).OfType<DataGridView>().Single();
            Check(modelGrid.Rows.Count == 4, $"Aggregated model view has 4 base models (got {modelGrid.Rows.Count})");
            decimal shareSum = modelGrid.Rows.Cast<DataGridViewRow>().Sum(r => Convert.ToDecimal(r.Cells[9].Value));
            Check(Math.Abs(shareSum - 100m) < 0.01m, $"Model share column sums to 100% (got {shareSum})");

            splitCheck.Checked = true;
            DashboardTests.Settle(window);
            Check(modelGrid.Rows.Count == 5, $"Effort-split model view separates gpt-6.2-sol (xhigh) and (high) into 5 rows (got {modelGrid.Rows.Count})");
            var names = modelGrid.Rows.Cast<DataGridViewRow>().Select(r => Convert.ToString(r.Cells[0].Value)).ToArray();
            Check(names.Contains("gpt-6.2-sol (xhigh)") && names.Contains("gpt-6.2-sol (high)") && names.Contains("gemini-4-neon (high)"),
                "Effort-split model names include both Codex and Antigravity tiers");

            // Filter to Antigravity only.
            toolFilter.SelectedIndex = 2;
            DashboardTests.Settle(window);
            Check(modelGrid.Rows.Count == 3, $"Antigravity-only filter shows 3 Antigravity models (got {modelGrid.Rows.Count})");

            // Switch to Projects tab, verify unified project share column.
            toolFilter.SelectedIndex = 0;
            DashboardTests.Settle(window);
            tabs.SelectedIndex = 1; Application.DoEvents();
            var projectGrid = Descendants(tabs.SelectedTab!).OfType<DataGridView>().Single();
            Check(projectGrid.Rows.Count == 1 && Math.Abs(Convert.ToDecimal(projectGrid.Rows[0].Cells[10].Value) - 100m) < 0.01m,
                "Codex and Antigravity sessions in the same workspace merge into one project with 100% share");

            // 7. Verify ModelPalette effort shading & TreatAllReviewFree policy.
            var baseSol = ModelPalette.For("gpt-6.2-sol");
            var xhighSol = ModelPalette.For("gpt-6.2-sol (xhigh)");
            var highSol = ModelPalette.For("gpt-6.2-sol (high)");
            var medSol = ModelPalette.For("gpt-6.2-sol (medium)");
            var lowSol = ModelPalette.For("gpt-6.2-sol (low)");
            int Luma(Color c) => c.R * 299 + c.G * 587 + c.B * 114;
            Check(highSol == baseSol && Luma(xhighSol) < Luma(highSol) && Luma(highSol) < Luma(medSol) && Luma(medSol) < Luma(lowSol),
                "Same-model effort shades stay anchored to base hue with xhigh darkest and low lightest");

            var legacyReview = new UsageEntry("rev-old", "t-rev", null, "自动审查",
                DateTimeOffset.Parse("2026-09-01T00:00:00Z").ToUnixTimeMilliseconds(),
                "codex-auto-review", @"D:\demo", 10000, 5000, 200, 50, "逐请求记录");
            Check(ApiPricing.Estimate([legacyReview], new()).ReviewUnknown == 1, "Default policy keeps pre-boundary review unknown");
            var freeAll = ApiPricing.Estimate([legacyReview], new() { TreatAllReviewFree = true });
            Check(freeAll.FreeReviews == 1 && freeAll.Unpriced == 0 && freeAll.Usd == 0, "TreatAllReviewFree marks historical auto-review free");

            // 8. Verify chart-only filtering and scope transitions.
            tabs.SelectedIndex = 2; Application.DoEvents();
            splitCheck.Checked = false;
            DashboardTests.Settle(window);
            var onlyMajor = controls.OfType<CheckBox>().Single(c => c.Text == "仅 ≥1%");
            var trend = controls.OfType<UsageTrend>().Single();
            onlyMajor.Checked = true;
            DashboardTests.Settle(window);
            Check(modelGrid.Rows.Count == 4 && trend.AlignedModels.Length <= modelGrid.Rows.Count,
                "Enabling the 1% filter preserves all models in modelGrid");

            var chartModels = controls.OfType<Button>().Single(b => b.Text.StartsWith("图表模型", StringComparison.Ordinal));
            Exception? dialogFailure = null;
            window.BeginInvoke(() =>
            {
                var dialog = Application.OpenForms.OfType<ChartModelsDialog>().Single();
                try
                {
                    Descendants(dialog).OfType<Button>().Single(b => b.Text == "全不选").PerformClick();
                    dialog.AcceptButton!.PerformClick();
                }
                catch (Exception ex) { dialogFailure = ex; dialog.Close(); }
            });
            chartModels.PerformClick();
            if (dialogFailure is not null) throw new InvalidOperationException("Chart model dialog failed", dialogFailure);
            DashboardTests.Settle(window);
            Check(!onlyMajor.Checked && trend.AlignedModels.Length == 0 && modelGrid.Rows.Count == 4,
                "Explicit empty selection clears only the chart and exits threshold mode");
            toolFilter.SelectedIndex = 2;
            DashboardTests.Settle(window);
            Check(trend.AlignedModels.Length == 3 && modelGrid.Rows.Count == 3,
                "Changing tool clears the previous tool's explicit chart selection");

            window.Close();
            Application.DoEvents();

            // 9. P1 regression: summary DB read failure preserves Antigravity attribution/fingerprints,
            //    reports failure source, continues indexing new Codex records, and recovers cleanly without duplicates.
            string roundArea = Path.Combine(area, "summary-failure-recovery");
            string rCodexHome = Path.Combine(roundArea, "codex-home");
            string rAgHome = Path.Combine(roundArea, "ag-home");
            string rDataDir = Path.Combine(roundArea, "data");
            Directory.CreateDirectory(Path.Combine(rCodexHome, "sessions"));
            Directory.CreateDirectory(Path.Combine(rAgHome, "conversations"));

            string rCodexLog = Path.Combine(rCodexHome, "sessions", "rollout-p1.jsonl");
            var rt0 = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllLines(rCodexLog,
            [
                $$$$"""{"timestamp":"{{{{rt0:O}}}}","type":"session_meta","payload":{"id":"codex-p1","model":"gpt-6.1-sol","cwd":"D:\\demo\\codex-proj","originator":"codex_cli_rs"}}""",
                $$$$"""{"timestamp":"{{{{rt0.AddSeconds(5):O}}}}","type":"token_usage_record","payload":{"response_id":"cp1-r1","turn_id":"t1","usage":{"input_tokens":2000,"cached_input_tokens":500,"output_tokens":300,"reasoning_output_tokens":50}}}"""
            ]);
            string rParentId = "ag-p1-parent";
            string rChildId = "ag-p1-child";
            string rSummaryDb = Path.Combine(rAgHome, "conversation_summaries.db");
            CreateSummaryDb(rSummaryDb,
            [
                (rParentId, "AG 主会话", "[\"file:///D%3A/demo/ag-proj\"]", "", "", 0),
                (rChildId, "AG 子会话", "[\"file:///D%3A/demo/ag-proj\"]", rParentId, "browser", 1)
            ]);
            CreateConversationDb(Path.Combine(rAgHome, "conversations", rParentId + ".db"),
                [(0, 1, "agp1-r1", "gemini-4-neon", "Gemini 4 Neon (High)", 1000, 500, 200, 50, rt0.ToUnixTimeSeconds(), 1, 0, 1, 0)],
                latestStepType: 15, latestStepStatus: 3);
            CreateConversationDb(Path.Combine(rAgHome, "conversations", rChildId + ".db"),
                [(0, 1, "agp1-c1", "gemini-4-hydrogen", "Gemini 4 Hydrogen (High)", 800, 200, 150, 30, rt0.AddSeconds(3).ToUnixTimeSeconds(), 1, 0, 1, 0)],
                latestStepType: 15, latestStepStatus: 3);

            // Round 1: Normal collection
            var round1 = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
            Check(round1.Failed == 0 && round1.Records == 3, $"P1 Round 1 normal collect indexed 3 records (got {round1.Records}, failed={round1.Failed})");
            Dictionary<string, string> fpRound1;
            using (var s1 = new UsageStore(rDataDir))
            {
                fpRound1 = s1.Fingerprints();
                var c1 = s1.ReadAll().Single(e => e.ResponseId == "agp1-c1");
                Check(c1.ParentId == rParentId && c1.Project.Equals(@"D:\demo\ag-proj", StringComparison.OrdinalIgnoreCase) && c1.Agent == "子智能体",
                    $"P1 Round 1 child attribution intact (parent={c1.ParentId}, project={c1.Project}, agent={c1.Agent})");
            }

            // Round 2: Break conversation_summaries table (conversation DBs remain readable) & add a new Codex record
            using (var breakCon = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = rSummaryDb, Pooling = false }.ToString()))
            {
                breakCon.Open();
                using var cmd = breakCon.CreateCommand();
                cmd.CommandText = "ALTER TABLE conversation_summaries RENAME TO conversation_summaries_broken;";
                cmd.ExecuteNonQuery();
            }
            File.AppendAllLines(rCodexLog,
            [
                $$$$"""{"timestamp":"{{{{rt0.AddSeconds(20):O}}}}","type":"token_usage_record","payload":{"response_id":"cp1-r2","turn_id":"t2","usage":{"input_tokens":3000,"cached_input_tokens":1000,"output_tokens":400,"reasoning_output_tokens":80}}}"""
            ]);
            var round2 = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
            Check(round2.Failed == 1 && round2.Failures.Length == 1
                && string.Equals(round2.Failures[0].Path, rSummaryDb, StringComparison.OrdinalIgnoreCase)
                && round2.Failures[0].Kind == nameof(SqliteException) && round2.Failures[0].Reason.Length > 0,
                $"P1 Round 2 reports summary DB failure (failed={round2.Failed}, failures={round2.Failures.Length})");
            Check(round2.MissingSources == 0 && round2.Records == 4,
                $"P1 Round 2 preserves AG sources (missing={round2.MissingSources}) and indexes new Codex record (records={round2.Records})");
            using (var s2 = new UsageStore(rDataDir))
            {
                var entries2 = s2.ReadAll();
                var fpRound2 = s2.Fingerprints();
                var child2 = entries2.Single(e => e.ResponseId == "agp1-c1");
                bool newCodexIn = entries2.Any(e => e.ResponseId == "cp1-r2");
                Check(newCodexIn, "P1 Round 2 indexes newly appended Codex record despite AG summary failure");
                Check(child2.ParentId == rParentId && child2.Project.Equals(@"D:\demo\ag-proj", StringComparison.OrdinalIgnoreCase) && child2.Agent == "子智能体",
                    $"P1 Round 2 preserves child parent/project/role (parent={child2.ParentId}, project={child2.Project}, agent={child2.Agent})");
                foreach (var kv in fpRound1.Where(k => k.Value.StartsWith("ag:", StringComparison.Ordinal)))
                    Check(fpRound2.TryGetValue(kv.Key, out var afterFp) && afterFp == kv.Value,
                        $"P1 Round 2 preserves Antigravity fingerprint for {kv.Key}");
                Console.WriteLine($"P1 Round 2 verified: childParentId={child2.ParentId}, childProject={child2.Project}, childAgent={child2.Agent}, failed={round2.Failed}, failurePath={round2.Failures[0].Path}, newCodexIndexed={newCodexIn}");
            }

            // Round 3: Restore conversation_summaries table and verify clean recovery with no duplicates
            using (var fixCon = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = rSummaryDb, Pooling = false }.ToString()))
            {
                fixCon.Open();
                using var cmd = fixCon.CreateCommand();
                cmd.CommandText = "ALTER TABLE conversation_summaries_broken RENAME TO conversation_summaries;";
                cmd.ExecuteNonQuery();
            }
            var round3 = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
            Check(round3.Failed == 0 && round3.Failures.Length == 0 && round3.Records == 4 && round3.MissingSources == 0,
                $"P1 Round 3 recovers cleanly with no duplicates (failed={round3.Failed}, records={round3.Records}, missing={round3.MissingSources})");
            using (var s3 = new UsageStore(rDataDir))
            {
                var entries3 = s3.ReadAll();
                var child3 = entries3.Single(e => e.ResponseId == "agp1-c1");
                Check(entries3.Length == 4 && entries3.Count(e => !e.IsAntigravity) == 2 && entries3.Count(e => e.IsAntigravity) == 2
                    && child3.ParentId == rParentId && child3.Project.Equals(@"D:\demo\ag-proj", StringComparison.OrdinalIgnoreCase) && child3.Agent == "子智能体",
                    "P1 Round 3 retains exact 2 Codex + 2 Antigravity records with intact attribution");
            }

            // Round 4: Temporarily move conversation_summaries.db away while conversation DBs remain readable + append new Codex record
            void AssertAttributionAndFingerprintsPreserved(string label, int expectedTotal, string? expectedNewCodexId = null)
            {
                using var st = new UsageStore(rDataDir);
                var entries = st.ReadAll();
                var fps = st.Fingerprints();
                var ch = entries.Single(e => e.ResponseId == "agp1-c1");
                Check(entries.Length == expectedTotal, $"{label}: expected {expectedTotal} records (got {entries.Length})");
                if (expectedNewCodexId is not null)
                    Check(entries.Any(e => e.ResponseId == expectedNewCodexId), $"{label}: new Codex record {expectedNewCodexId} indexed");
                Check(ch.ParentId == rParentId && ch.Project.Equals(@"D:\demo\ag-proj", StringComparison.OrdinalIgnoreCase) && ch.Agent == "子智能体",
                    $"{label}: child attribution preserved (parent={ch.ParentId}, project={ch.Project}, agent={ch.Agent})");
                foreach (var kv in fpRound1.Where(k => k.Value.StartsWith("ag:", StringComparison.Ordinal)))
                    Check(fps.TryGetValue(kv.Key, out var afterFp) && afterFp == kv.Value,
                        $"{label}: Antigravity fingerprint preserved for {kv.Key}");
            }

            string summaryBackup = rSummaryDb + ".moved";
            File.Move(rSummaryDb, summaryBackup);
            File.AppendAllLines(rCodexLog,
            [
                $$$$"""{"timestamp":"{{{{rt0.AddSeconds(30):O}}}}","type":"token_usage_record","payload":{"response_id":"cp1-r3","turn_id":"t3","usage":{"input_tokens":2500,"cached_input_tokens":800,"output_tokens":350,"reasoning_output_tokens":60}}}"""
            ]);
            var missingRound = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
            Check(missingRound.Failed == 1 && missingRound.Failures.Length == 1
                && string.Equals(missingRound.Failures[0].Path, rSummaryDb, StringComparison.OrdinalIgnoreCase)
                && missingRound.Failures[0].Kind == nameof(FileNotFoundException)
                && missingRound.MissingSources == 0 && missingRound.Records == 5,
                $"Missing summary file preserves attribution and reports failure (failed={missingRound.Failed}, kind={missingRound.Failures.FirstOrDefault()?.Kind}, missing={missingRound.MissingSources}, records={missingRound.Records})");
            AssertAttributionAndFingerprintsPreserved("Missing summary file", 5, "cp1-r3");
            Console.WriteLine($"Batch1 MissingSummary verified: parentId={rParentId}, project=D:\\demo\\ag-proj, failed={missingRound.Failed}, kind={missingRound.Failures[0].Kind}, path={missingRound.Failures[0].Path}, newCodex=cp1-r3, records={missingRound.Records}");

            // Round 5: Zero-byte summary file
            File.WriteAllBytes(rSummaryDb, []);
            var zeroByteRound = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
            Check(zeroByteRound.Failed == 1 && zeroByteRound.Failures.Length == 1
                && string.Equals(zeroByteRound.Failures[0].Path, rSummaryDb, StringComparison.OrdinalIgnoreCase)
                && zeroByteRound.Failures[0].Kind == nameof(SqliteException) && zeroByteRound.MissingSources == 0,
                $"Zero-byte summary file reports SqliteException failure (failed={zeroByteRound.Failed}, kind={zeroByteRound.Failures.FirstOrDefault()?.Kind})");
            AssertAttributionAndFingerprintsPreserved("Zero-byte summary file", 5);
            Console.WriteLine($"Batch1 ZeroByte verified: failed={zeroByteRound.Failed}, kind={zeroByteRound.Failures[0].Kind}, reason={zeroByteRound.Failures[0].Reason}");

            // Round 6: Corrupt header summary file
            File.WriteAllText(rSummaryDb, "NOT-A-VALID-SQLITE-DATABASE-HEADER-CORRUPT");
            var corruptRound = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
            Check(corruptRound.Failed == 1 && corruptRound.Failures.Length == 1
                && string.Equals(corruptRound.Failures[0].Path, rSummaryDb, StringComparison.OrdinalIgnoreCase)
                && corruptRound.Failures[0].Kind == nameof(SqliteException) && corruptRound.MissingSources == 0,
                $"Corrupt header summary file reports SqliteException failure (failed={corruptRound.Failed}, kind={corruptRound.Failures.FirstOrDefault()?.Kind})");
            AssertAttributionAndFingerprintsPreserved("Corrupt header summary file", 5);
            Console.WriteLine($"Batch1 CorruptHeader verified: failed={corruptRound.Failed}, kind={corruptRound.Failures[0].Kind}, reason={corruptRound.Failures[0].Reason}");

            // Round 7: Restore summary DB and hold real EXCLUSIVE lock to trigger SQLITE_BUSY + append Codex record
            File.Move(summaryBackup, rSummaryDb, overwrite: true);
            using (var lockCon = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = rSummaryDb, Pooling = false }.ToString()))
            {
                lockCon.Open();
                using var lockCmd = lockCon.CreateCommand();
                lockCmd.CommandText = "BEGIN EXCLUSIVE;";
                lockCmd.ExecuteNonQuery();
                File.AppendAllLines(rCodexLog,
                [
                    $$$$"""{"timestamp":"{{{{rt0.AddSeconds(40):O}}}}","type":"token_usage_record","payload":{"response_id":"cp1-r4","turn_id":"t4","usage":{"input_tokens":2800,"cached_input_tokens":900,"output_tokens":360,"reasoning_output_tokens":70}}}"""
                ]);
                var busyRound = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
                Check(busyRound.Failed == 1 && busyRound.Failures.Length == 1
                    && string.Equals(busyRound.Failures[0].Path, rSummaryDb, StringComparison.OrdinalIgnoreCase)
                    && busyRound.Failures[0].Kind == nameof(SqliteException)
                    && busyRound.Failures[0].Reason.Contains("locked", StringComparison.OrdinalIgnoreCase)
                    && busyRound.MissingSources == 0 && busyRound.Records == 6,
                    $"SQLITE_BUSY exclusive lock reports failure and still indexes Codex (failed={busyRound.Failed}, reason={busyRound.Failures.FirstOrDefault()?.Reason}, records={busyRound.Records})");
                AssertAttributionAndFingerprintsPreserved("SQLITE_BUSY lock", 6, "cp1-r4");
                Console.WriteLine($"Batch1 SQLITE_BUSY verified: failed={busyRound.Failed}, kind={busyRound.Failures[0].Kind}, reason={busyRound.Failures[0].Reason}, newCodex=cp1-r4, records={busyRound.Records}");
                using var unlockCmd = lockCon.CreateCommand();
                unlockCmd.CommandText = "ROLLBACK;";
                unlockCmd.ExecuteNonQuery();
            }

            // Round 8: Clean recovery after all faults with zero duplicates
            var finalRecovery = HistoryCollector.Collect(rCodexHome, rDataDir, antigravityHome: rAgHome);
            Check(finalRecovery.Failed == 0 && finalRecovery.Failures.Length == 0 && finalRecovery.MissingSources == 0 && finalRecovery.Records == 6,
                $"Final recovery succeeds with exact 6 records and no duplicates (failed={finalRecovery.Failed}, records={finalRecovery.Records})");
            using (var sFinal = new UsageStore(rDataDir))
            {
                var allFinal = sFinal.ReadAll();
                var chFinal = allFinal.Single(e => e.ResponseId == "agp1-c1");
                Check(allFinal.Length == 6 && allFinal.Count(e => !e.IsAntigravity) == 4 && allFinal.Count(e => e.IsAntigravity) == 2
                    && chFinal.ParentId == rParentId && chFinal.Project.Equals(@"D:\demo\ag-proj", StringComparison.OrdinalIgnoreCase) && chFinal.Agent == "子智能体",
                    "Final recovery retains exact 4 Codex + 2 Antigravity records with intact attribution");
            }

            // Verify first import without summary DB succeeds cleanly (no prior attribution), and empty summary table succeeds cleanly
            string firstNoSumArea = Path.Combine(roundArea, "first-no-summary");
            string fCodex = Path.Combine(firstNoSumArea, "codex"), fAg = Path.Combine(firstNoSumArea, "ag"), fData = Path.Combine(firstNoSumArea, "data");
            Directory.CreateDirectory(Path.Combine(fCodex, "sessions"));
            Directory.CreateDirectory(Path.Combine(fAg, "conversations"));
            CreateConversationDb(Path.Combine(fAg, "conversations", "ag-solo.db"),
                [(0, 1, "solo-1", "gemini-4-neon", "Gemini 4 Neon (High)", 1000, 0, 100, 20, rt0.ToUnixTimeSeconds(), 1, 0, 1, 0)],
                latestStepType: 15, latestStepStatus: 3);
            var firstNoSumScan = HistoryCollector.Collect(fCodex, fData, antigravityHome: fAg);
            Check(firstNoSumScan.Failed == 0 && firstNoSumScan.Records == 1,
                $"First import without conversation_summaries.db succeeds cleanly (failed={firstNoSumScan.Failed}, records={firstNoSumScan.Records})");

            string emptySumArea = Path.Combine(roundArea, "empty-summary-table");
            string eCodex = Path.Combine(emptySumArea, "codex"), eAg = Path.Combine(emptySumArea, "ag"), eData = Path.Combine(emptySumArea, "data");
            Directory.CreateDirectory(Path.Combine(eCodex, "sessions"));
            Directory.CreateDirectory(Path.Combine(eAg, "conversations"));
            CreateSummaryDb(Path.Combine(eAg, "conversation_summaries.db"), []);
            CreateConversationDb(Path.Combine(eAg, "conversations", "ag-empty.db"),
                [(0, 1, "empty-1", "gemini-4-neon", "Gemini 4 Neon (High)", 1000, 0, 100, 20, rt0.ToUnixTimeSeconds(), 1, 0, 1, 0)],
                latestStepType: 15, latestStepStatus: 3);
            var emptySumScan = HistoryCollector.Collect(eCodex, eData, antigravityHome: eAg);
            Check(emptySumScan.Failed == 0 && emptySumScan.Records == 1,
                $"Collect with readable but empty conversation_summaries table succeeds cleanly (failed={emptySumScan.Failed}, records={emptySumScan.Records})");

            var absentRes = AntigravityDbReader.ReadSummariesDetailed(fAg);
            Check(absentRes.Status == AntigravitySummariesStatus.FileMissing && absentRes.Summaries!.Count == 0,
                "Missing conversation_summaries.db reports FileMissing with empty dictionary");
            var emptyRes = AntigravityDbReader.ReadSummariesDetailed(eAg);
            Check(emptyRes.Status == AntigravitySummariesStatus.Loaded && emptyRes.Summaries!.Count == 0,
                "Empty conversation_summaries table reports Loaded with empty dictionary");

            Console.WriteLine($"PASS: {checks} Antigravity & effort assertions (SQLite+Protobuf reader, Codex effort, pricing, live speed/TTFT, UI tool filter & share, summary failure recovery).");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(area))
            {
                try { Directory.Delete(area, true); } catch { }
            }
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var item in Descendants(child)) yield return item;
        }
    }

    private static void CreateSummaryDb(string path, (string Id, string Title, string Uris, string Parent, string Agent, int Depth)[] rows)
    {
        using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE conversation_summaries(
              conversation_id TEXT PRIMARY KEY,
              title TEXT NOT NULL DEFAULT '',
              workspace_uris TEXT NOT NULL DEFAULT '',
              parent_conversation_id TEXT NOT NULL DEFAULT '',
              agent_name TEXT NOT NULL DEFAULT '',
              nesting_depth INTEGER NOT NULL DEFAULT 0,
              last_modified_time DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            CREATE TABLE conversation_parents(conversation_id TEXT PRIMARY KEY, parent_id TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
        foreach (var r in rows)
        {
            using var ins = con.CreateCommand();
            ins.CommandText = "INSERT INTO conversation_summaries(conversation_id,title,workspace_uris,parent_conversation_id,agent_name,nesting_depth) VALUES($id,$t,$u,$p,$a,$d);";
            ins.Parameters.AddWithValue("$id", r.Id);
            ins.Parameters.AddWithValue("$t", r.Title);
            ins.Parameters.AddWithValue("$u", r.Uris);
            ins.Parameters.AddWithValue("$p", r.Parent);
            ins.Parameters.AddWithValue("$a", r.Agent);
            ins.Parameters.AddWithValue("$d", r.Depth);
            ins.ExecuteNonQuery();
        }
    }

    private static void CreateConversationDb(string path,
        (int GenIdx, int StepIdx, string ResponseId, string Slug, string Label, long UncachedInput, long CacheRead, long Output, long? Thinking, long CompletedSec, long TtftSec, long TtftNanos, long StreamSec, long StreamNanos)[] items,
        int latestStepType, int latestStepStatus)
    {
        using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE steps(idx INTEGER PRIMARY KEY, step_type INTEGER NOT NULL DEFAULT 0, status INTEGER NOT NULL DEFAULT 0, metadata BLOB);
            CREATE TABLE gen_metadata(idx INTEGER PRIMARY KEY, data BLOB, size INTEGER NOT NULL DEFAULT 0);
            """;
        cmd.ExecuteNonQuery();
        int maxStep = 0;
        foreach (var item in items)
        {
            maxStep = Math.Max(maxStep, item.StepIdx);
            byte[] usagePb = EncodeUsage(item.UncachedInput, item.Output, item.CacheRead, item.ResponseId, item.Thinking);
            byte[] chatPb = Concat(
                PbBytes(4, usagePb),
                PbBytes(11, PbDuration(item.TtftSec, item.TtftNanos)),
                PbBytes(12, PbDuration(item.StreamSec, item.StreamNanos)),
                PbString(19, item.Slug),
                PbString(21, item.Label));
            byte[] genPb = Concat(PbBytes(1, chatPb), PbBytes(2, EncodeVarint((ulong)item.StepIdx)));

            using var insGen = con.CreateCommand();
            insGen.CommandText = "INSERT INTO gen_metadata(idx,data,size) VALUES($i,$d,0);";
            insGen.Parameters.AddWithValue("$i", item.GenIdx);
            insGen.Parameters.AddWithValue("$d", genPb);
            insGen.ExecuteNonQuery();

            byte[] stepMeta = Concat(
                PbBytes(1, PbTimestamp(item.CompletedSec - item.TtftSec - item.StreamSec, 0)),
                PbBytes(6, PbTimestamp(item.CompletedSec - item.StreamSec, 0)),
                PbBytes(7, PbTimestamp(item.CompletedSec, 0)),
                PbBytes(9, usagePb),
                PbString(35, item.ResponseId));
            using var insStep = con.CreateCommand();
            insStep.CommandText = "INSERT INTO steps(idx,step_type,status,metadata) VALUES($i,15,3,$m);";
            insStep.Parameters.AddWithValue("$i", item.StepIdx);
            insStep.Parameters.AddWithValue("$m", stepMeta);
            insStep.ExecuteNonQuery();
        }
        using var insTail = con.CreateCommand();
        insTail.CommandText = "INSERT INTO steps(idx,step_type,status,metadata) VALUES($i,$t,$s,$m);";
        insTail.Parameters.AddWithValue("$i", maxStep + 1);
        insTail.Parameters.AddWithValue("$t", latestStepType);
        insTail.Parameters.AddWithValue("$s", latestStepStatus);
        insTail.Parameters.AddWithValue("$m", PbBytes(1, PbTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 0)));
        insTail.ExecuteNonQuery();
    }

    private static byte[] EncodeUsage(long uncachedInput, long output, long cacheRead, string responseId, long? thinking)
    {
        var parts = new List<byte[]>
        {
            PbVarint(2, (ulong)uncachedInput),
            PbVarint(3, (ulong)output),
            PbString(7, responseId)
        };
        if (cacheRead > 0) parts.Add(PbVarint(5, (ulong)cacheRead));
        if (thinking is long t) parts.Add(PbVarint(9, (ulong)t));
        return Concat(parts.ToArray());
    }

    private static byte[] PbTimestamp(long seconds, long nanos) => Concat(PbVarint(1, (ulong)seconds), PbVarint(2, (ulong)nanos));
    private static byte[] PbDuration(long seconds, long nanos) => Concat(PbVarint(1, (ulong)seconds), PbVarint(2, (ulong)nanos));
    private static byte[] PbVarint(int field, ulong value) => Concat(EncodeVarint((ulong)(field << 3)), EncodeVarint(value));
    private static byte[] PbBytes(int field, byte[] value) => Concat(EncodeVarint((ulong)((field << 3) | 2)), EncodeVarint((ulong)value.Length), value);
    private static byte[] PbString(int field, string value) => PbBytes(field, Encoding.UTF8.GetBytes(value));
    private static byte[] EncodeVarint(ulong value)
    {
        using var ms = new MemoryStream();
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            ms.WriteByte(b);
        } while (value != 0);
        return ms.ToArray();
    }
    private static byte[] Concat(params byte[][] chunks)
    {
        int len = chunks.Sum(c => c.Length);
        byte[] result = new byte[len];
        int pos = 0;
        foreach (var c in chunks) { Buffer.BlockCopy(c, 0, result, pos, c.Length); pos += c.Length; }
        return result;
    }
}
