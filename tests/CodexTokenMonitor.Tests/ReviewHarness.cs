using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;
using ZstdSharp;

internal static partial class ReviewHarness
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            yield return c;
            foreach (var nested in Descendants(c)) yield return nested;
        }
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void Call(object instance, string name) =>
        instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, null);

    private static bool desktopInitialized;

    private static void RunOnDesktopOnce(Action checks)
    {
        if (!desktopInitialized)
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Control.CheckForIllegalCrossThreadCalls = true;
            desktopInitialized = true;
        }
        using var dispatcher = new Form { ShowInTaskbar = false, Opacity = 0, Size = new(1, 1) };
        Exception? failure = null;
        dispatcher.Shown += (_, _) =>
        {
            try { checks(); }
            catch (Exception ex) { failure = ex; }
            finally { dispatcher.Close(); }
        };
        Application.Run(dispatcher);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public static void Run(string root, string outDir, string label, bool captureOnly = false, bool homeOnly = false)
    {
        Directory.CreateDirectory(outDir);
        string scratch = Path.Combine(root, "artifacts/tests/review-" + label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            if (!captureOnly)
            {
                var perf = MeasurePerformance(root, scratch);
                string perfPath = Path.Combine(outDir, $"perf-{label}.json");
                File.WriteAllText(perfPath, JsonSerializer.Serialize(perf, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"SAVED PERF: {perfPath}");
            }
            CaptureScreenshots(scratch, outDir, label, homeOnly);
            Console.WriteLine($"PASS: ReviewHarness ({label}) complete.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }

    private static object MeasurePerformance(string root, string scratch)
    {
        // 1. Synthetic log ingestion + incremental + daily audit probe benchmark
        string logHome = Path.Combine(scratch, "log-home");
        string logData = Path.Combine(scratch, "log-data");
        string sessionsDir = Path.Combine(logHome, "sessions");
        string archiveDir = Path.Combine(logHome, "archived_sessions");
        Directory.CreateDirectory(sessionsDir);
        Directory.CreateDirectory(archiveDir);

        string[] models = ["gpt-6.2-sol", "gpt-6.2-astra", "gpt-6.1-sol", "gpt-6.1-terra", "gpt-6-astra", "gpt-5.6-luna", "codex-auto-review", "custom-long-model-preview-2026-11"];
        string[] projects = Enumerable.Range(0, 24).Select(i => $@"D:\workspace\project-{i:00}-service").ToArray();
        var baseTime = DateTimeOffset.Parse("2026-10-28T09:00:00+08:00");
        const int plainFiles = 120, zstFiles = 40, eventsPerFile = 100; // 16,000 usage events + 32,000 noise response_items
        string noisePayload = new string('x', 2048);

        for (int f = 0; f < plainFiles + zstFiles; f++)
        {
            bool zst = f >= plainFiles;
            string threadId = $"thread-{f:0000}";
            string? parentId = f % 4 == 0 ? null : $"thread-{(f / 4) * 4:0000}";
            var sb = new StringBuilder(65536);
            var start = baseTime.AddHours(f * 4);
            sb.AppendLine(JsonSerializer.Serialize(new
            {
                timestamp = start.ToString("o"),
                type = "session_meta",
                payload = new
                {
                    id = threadId,
                    cwd = projects[f % projects.Length],
                    model_provider = "openai",
                    source = parentId is null ? (object)"vscode" : new { subagent = new { thread_spawn = new { parent_thread_id = parentId } } }
                }
            }));
            for (int e = 0; e < eventsPerFile; e++)
            {
                var at = start.AddSeconds(e * 30);
                string model = models[(f + e) % models.Length];
                sb.AppendLine(JsonSerializer.Serialize(new { timestamp = at.ToString("o"), type = "turn_context", payload = new { model, cwd = projects[f % projects.Length], turn_id = $"turn-{e}" } }));
                // Realistic noise: Codex logs have large response_item tool outputs between usage records.
                sb.AppendLine(JsonSerializer.Serialize(new { timestamp = at.AddSeconds(5).ToString("o"), type = "response_item", payload = new { type = "function_call_output", call_id = $"call-{e}", output = noisePayload } }));
                sb.AppendLine(JsonSerializer.Serialize(new
                {
                    timestamp = at.AddSeconds(10).ToString("o"),
                    type = "token_usage_record",
                    payload = new
                    {
                        thread_id = threadId,
                        response_id = $"resp-{f}-{e}",
                        model,
                        turn_id = $"turn-{e}",
                        usage = new { input_tokens = 25000 + (e * 137) % 15000, cached_input_tokens = 20000 + (e * 97) % 5000, output_tokens = 800 + (e * 31) % 600, reasoning_output_tokens = 200 + (e * 13) % 150 }
                    }
                }));
            }
            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
            if (!zst)
            {
                File.WriteAllBytes(Path.Combine(sessionsDir, $"rollout-{f:0000}.jsonl"), utf8);
            }
            else
            {
                using var compressor = new Compressor(1);
                File.WriteAllBytes(Path.Combine(archiveDir, $"rollout-{f:0000}.jsonl.zst"), compressor.Wrap(utf8).ToArray());
            }
        }

        var coldScan = HistoryCollector.Collect(logHome, logData);
        // Unchanged hot scan (metadata skip)
        var hotScan = HistoryCollector.Collect(logHome, logData);
        // Simulate next-day daily audit (head+tail probe across all 160 files)
        using (var store = new UsageStore(logData)) store.SetMetadata("last_source_audit", "2026-01-01");
        var auditScan = HistoryCollector.Collect(logHome, logData);
        // Append 5 records to 1 active file
        string activeFile = Path.Combine(sessionsDir, "rollout-0000.jsonl");
        var appendSb = new StringBuilder();
        for (int k = 0; k < 5; k++)
        {
            var at = baseTime.AddDays(10).AddSeconds(k * 10);
            appendSb.AppendLine(JsonSerializer.Serialize(new
            {
                timestamp = at.ToString("o"),
                type = "token_usage_record",
                payload = new { thread_id = "thread-0000", response_id = $"resp-append-{k}", model = "gpt-6.2-sol", usage = new { input_tokens = 30000, cached_input_tokens = 24000, output_tokens = 1200, reasoning_output_tokens = 300 } }
            }));
        }
        File.AppendAllText(activeFile, appendSb.ToString(), new UTF8Encoding(false));
        var appendScan = HistoryCollector.Collect(logHome, logData);

        // Consistency check: full rebuild vs incremental DB
        string freshData = Path.Combine(scratch, "log-data-fresh");
        var freshScan = HistoryCollector.Collect(logHome, freshData);
        UsageEntry[] incEntries, freshEntries;
        using (var s1 = new UsageStore(logData)) incEntries = s1.ReadAll();
        using (var s2 = new UsageStore(freshData)) freshEntries = s2.ReadAll();
        bool incrementalMatchesFresh = incEntries.Length == freshEntries.Length &&
            UsageTotals.Of(incEntries) == UsageTotals.Of(freshEntries) &&
            ApiPricing.Estimate(incEntries, new()).Usd == ApiPricing.Estimate(freshEntries, new()).Usd;

        // 2. Real-scale SQLite benchmark via safe online backup copy of read-only snapshot.sqlite
        string snapshotSrc = Path.Combine(root, "artifacts/independent-review-20261029/accounting/snapshot.sqlite");
        object? realScale = null;
        if (File.Exists(snapshotSrc))
        {
            string snapDir = Path.Combine(scratch, "snap-copy");
            Directory.CreateDirectory(snapDir);
            string snapDst = Path.Combine(snapDir, "usage.sqlite");
            using (var srcConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = snapshotSrc, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            using (var dstConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = snapDst, Pooling = false }.ToString()))
            {
                srcConn.Open(); dstConn.Open();
                srcConn.BackupDatabase(dstConn);
            }

            var sw = Stopwatch.StartNew();
            UsageEntry[] snapRecords;
            RealtimeObservation[] snapPending;
            using (var store = new UsageStore(snapDir))
            {
                double openMigrateMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                var snap = store.ReadSnapshot();
                double readSnapColdMs = sw.Elapsed.TotalMilliseconds;
                snapRecords = snap.Records;
                snapPending = snap.Pending;

                // Measure fresh UsageStore open + ReadSnapshot (after migration already done)
                sw.Restart();
                using (var store2 = new UsageStore(snapDir)) { _ = store2.ReadSnapshot(); }
                double readSnapPostMigrateMs = sw.Elapsed.TotalMilliseconds;

                // Collect EXPLAIN QUERY PLAN for main queries
                var plans = new Dictionary<string, string[]>();
                using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = snapDst, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
                {
                    conn.Open();
                    string[] sqls = [
                        "SELECT e.*,f.provider,f.chatgpt_account,f.agent_kind,f.response_id,f.cache_write_input,COALESCE(f.context_conflict,0),COALESCE(f.context_inherited,0),CASE WHEN c.event_id IS NULL THEN 0 ELSE 1 END FROM events e LEFT JOIN event_facts f ON f.event_id=e.id LEFT JOIN event_conflicts c ON c.event_id=e.id ORDER BY e.at_ms",
                        "SELECT l.*,COALESCE(p.project,''),f.response_id,f.cache_write_input FROM live_usage l LEFT JOIN live_projects p ON p.thread_id=l.thread_id LEFT JOIN live_facts f ON f.event_id=l.id ORDER BY l.at_ms,l.id"
                    ];
                    for (int q = 0; q < sqls.Length; q++)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "EXPLAIN QUERY PLAN " + sqls[q];
                        var lines = new List<string>();
                        using var r = cmd.ExecuteReader();
                        while (r.Read()) lines.Add(r.GetString(3));
                        plans["query_" + q] = lines.ToArray();
                    }
                }

                var settings = new HistorySettings();
                var titles = new Dictionary<string, string>();
                var allFilter = new HistoryFilter();
                var monthFilter = new HistoryFilter("2026-09-29", "2026-10-28");
                var searchFilter = new HistoryFilter("2026-09-29", "2026-10-28", Search: "gpt-6");

                double MeasureMedian(Action act, int n = 5)
                {
                    act(); // warmup
                    var t = new double[n];
                    for (int i = 0; i < n; i++) { var w = Stopwatch.StartNew(); act(); t[i] = w.Elapsed.TotalMilliseconds; }
                    Array.Sort(t);
                    return Math.Round(t[n / 2], 3);
                }

                double applyAllMs = MeasureMedian(() => GC.KeepAlive(HistoryQuery.Apply(snapRecords, allFilter, settings, titles)));
                double applyMonthMs = MeasureMedian(() => GC.KeepAlive(HistoryQuery.Apply(snapRecords, monthFilter, settings, titles)));
                double applySearchMs = MeasureMedian(() => GC.KeepAlive(HistoryQuery.Apply(snapRecords, searchFilter, settings, titles)));
                var monthSelected = HistoryQuery.Apply(snapRecords, monthFilter, settings, titles);
                double dailyAllMs = MeasureMedian(() => GC.KeepAlive(HistoryQuery.Daily(snapRecords, null, null, settings)));
                double dailyMonthMs = MeasureMedian(() => GC.KeepAlive(HistoryQuery.Daily(monthSelected, "2026-09-29", "2026-10-28", settings)));
                double sessionsAllMs = MeasureMedian(() => GC.KeepAlive(HistoryQuery.Sessions(snapRecords, snapRecords, settings)));
                double sessionsMonthMs = MeasureMedian(() => GC.KeepAlive(HistoryQuery.Sessions(monthSelected, snapRecords, settings)));
                double buildAllMs = MeasureMedian(() => GC.KeepAlive(DashboardQuery.Build(snapRecords, allFilter, settings, titles, CancellationToken.None)));
                double buildMonthMs = MeasureMedian(() => GC.KeepAlive(DashboardQuery.Build(snapRecords, monthFilter, settings, titles, CancellationToken.None)));
                var allDays = HistoryQuery.Daily(snapRecords, null, null, settings);
                var monthDays = HistoryQuery.Daily(monthSelected, "2026-09-29", "2026-10-28", settings);
                double timelineAllHourlyMs = MeasureMedian(() => GC.KeepAlive(UsageTimeline.Build(allDays, snapRecords, 1, settings, true)));
                double timelineMonthHourlyMs = MeasureMedian(() => GC.KeepAlive(UsageTimeline.Build(monthDays, monthSelected, 1, settings, true)));

                // Digest for exact parity verification
                var projAll = DashboardQuery.Build(snapRecords, allFilter, settings, titles, CancellationToken.None);
                string parityDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
                {
                    records = snapRecords.Length,
                    pending = snapPending.Length,
                    projAll.Totals,
                    costUsd = projAll.Cost.Usd,
                    costPriced = projAll.Cost.Priced,
                    costUnpriced = projAll.Cost.Unpriced,
                    days = projAll.Days.Length,
                    projects = projAll.Projects.Length,
                    models = projAll.Models.Select(m => new { m.Name, m.Totals.Total, m.Cost.Usd }).ToArray(),
                    sessions = projAll.Sessions.Length
                }))));

                // Measure WinForms UI operations on real-scale dataset
                var uiTimings = MeasureDashboardUi(scratch, snapDir, snapRecords);

                realScale = new
                {
                    records = snapRecords.Length,
                    pending = snapPending.Length,
                    openMigrateMs = Math.Round(openMigrateMs, 2),
                    readSnapColdMs = Math.Round(readSnapColdMs, 2),
                    readSnapPostMigrateMs = Math.Round(readSnapPostMigrateMs, 2),
                    applyAllMs,
                    applyMonthMs,
                    applySearchMs,
                    dailyAllMs,
                    dailyMonthMs,
                    sessionsAllMs,
                    sessionsMonthMs,
                    buildAllMs,
                    buildMonthMs,
                    timelineAllHourlyMs,
                    timelineMonthHourlyMs,
                    parityDigest,
                    queryPlans = plans,
                    uiTimings
                };
            }
        }

        return new
        {
            syntheticIngestion = new
            {
                files = coldScan.Files,
                records = coldScan.Records,
                incrementalMatchesFresh,
                cold = new { totalSec = Math.Round(coldScan.Seconds, 3), discoverySec = Math.Round(coldScan.DiscoverySeconds, 3), probeSec = Math.Round(coldScan.ProbeSeconds, 3), readSec = Math.Round(coldScan.ReadSeconds, 3), writeSec = Math.Round(coldScan.WriteSeconds, 3), bytesRead = coldScan.SourceBytesRead },
                hotUnchanged = new { totalSec = Math.Round(hotScan.Seconds, 4), discoverySec = Math.Round(hotScan.DiscoverySeconds, 4), probeSec = Math.Round(hotScan.ProbeSeconds, 4), metadataSkipped = hotScan.MetadataSkipped },
                dailyAuditProbe = new { totalSec = Math.Round(auditScan.Seconds, 4), probeSec = Math.Round(auditScan.ProbeSeconds, 4), probeFiles = auditScan.ProbeFiles },
                singleFileAppend = new { totalSec = Math.Round(appendScan.Seconds, 4), readSec = Math.Round(appendScan.ReadSeconds, 4), writeSec = Math.Round(appendScan.WriteSeconds, 4), incrementalFiles = appendScan.IncrementalFiles, bytesRead = appendScan.SourceBytesRead }
            },
            realScale
        };
    }

    private static object MeasureDashboardUi(string scratch, string snapDir, UsageEntry[] snapRecords)
    {
        object result = new { };
        string emptyHome = Path.Combine(scratch, "ui-empty-home");
        Directory.CreateDirectory(Path.Combine(emptyHome, "sessions"));
        RunOnDesktopOnce(() =>
        {
            var clock = new FixedClock(DateTimeOffset.Parse("2026-10-29T14:00:00+08:00"));
            var sw = Stopwatch.StartNew();
            using var window = new UsageDashboard(emptyHome, snapDir, clock: clock) { Size = new Size(1440, 940) };
            window.Show();
            while (!window.LoadedHistory && sw.Elapsed < TimeSpan.FromSeconds(30)) { Application.DoEvents(); Thread.Sleep(5); }
            DashboardTests.Settle(window);
            double firstOpenMs = sw.Elapsed.TotalMilliseconds;

            var controls = Descendants(window).ToArray();
            var range = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
            var tabs = controls.OfType<TabControl>().Single();
            var modelCombo = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "模型");

            double SwitchTo(Action act)
            {
                var w = Stopwatch.StartNew();
                act();
                DashboardTests.Settle(window);
                window.Refresh();
                return Math.Round(w.Elapsed.TotalMilliseconds, 2);
            }

            double switchAllHistoryMs = SwitchTo(() => range.SelectedItem = "全部历史");
            double switch30DaysMs = SwitchTo(() => range.SelectedItem = "近 30 天");
            double switchModelFilterMs = SwitchTo(() => modelCombo.SelectedIndex = Math.Min(1, modelCombo.Items.Count - 1));
            double resetModelFilterMs = SwitchTo(() => modelCombo.SelectedIndex = 0);
            double switchAllAgainMs = SwitchTo(() => range.SelectedItem = "全部历史");
            double tabProjectsMs = SwitchTo(() => tabs.SelectedIndex = 1);
            double tabModelsMs = SwitchTo(() => tabs.SelectedIndex = 2);
            double tabSessionsMs = SwitchTo(() => tabs.SelectedIndex = 3);
            double lastUiCommitMs = Math.Round(window.LastUiCommitMilliseconds, 2);
            double lastTrendCommitMs = Math.Round(window.LastTrendCommitMilliseconds, 2);

            window.Close();
            Application.DoEvents();
            result = new
            {
                firstOpenMs = Math.Round(firstOpenMs, 2),
                switchAllHistoryMs,
                switch30DaysMs,
                switchModelFilterMs,
                resetModelFilterMs,
                switchAllAgainMs,
                tabProjectsMs,
                tabModelsMs,
                tabSessionsMs,
                lastUiCommitMs,
                lastTrendCommitMs
            };
        });
        return result;
    }

    private static void CaptureScreenshots(string scratch, string outDir, string label, bool homeOnly)
    {
        string home = Path.Combine(scratch, "cap-home");
        string data = Path.Combine(scratch, "cap-data");
        Directory.CreateDirectory(Path.Combine(home, "sessions"));

        // Deterministic rich synthetic dataset for before/after visual comparison
        var clock = new FixedClock(DateTimeOffset.Parse("2026-11-27T14:30:00+08:00"));
        var today = new DateTime(2026, 11, 27);
        var entries = new List<UsageEntry>();
        string[] models = ["gpt-6.2-sol", "gpt-6.2-astra", "gpt-6.1-sol", "gemini-4-neon", "codex-auto-review", "experimental-ultra-long-model-name-2026-11"];
        string[] projects = [
            @"D:\projects\codex-token-monitor",
            @"D:\projects\quantum-simulation-workbench-long-repository-name",
            @"C:\Users\demo\Documents\Codex\2026-11-20\daily-notes",
            @"D:\projects\analytics-pipeline"
        ];
        int idCounter = 0;
        var speedEvidence = new List<TurnSpeedEvidence>();
        for (int dayOffset = homeOnly ? -166 : -29; dayOffset <= 0; dayOffset++)
        {
            // Leave a 4-day gap (-18..-15) to exercise gap folding
            if (dayOffset is >= -18 and <= -15) continue;
            if (homeOnly && (dayOffset == -1 || (dayOffset < -29 && dayOffset % 7 is -2 or -4))) continue;
            var day = today.AddDays(dayOffset);
            int reqs = dayOffset == 0 ? 18 : 10 + Math.Abs((dayOffset * 7) % 24);
            for (int r = 0; r < reqs; r++)
            {
                idCounter++;
                string model = models[(idCounter + Math.Abs(dayOffset)) % models.Length];
                if (homeOnly && dayOffset == -2) model = "codex-auto-review";
                string proj = projects[(idCounter / 3) % projects.Length];
                bool isChild = r % 4 == 3;
                string threadId = isChild ? $"child-{dayOffset + 30}-{r / 4}" : $"main-{dayOffset + 30}-{r / 6}";
                string? parentId = isChild ? $"main-{dayOffset + 30}-{r / 6}" : null;
                string agent = model == "codex-auto-review" ? "自动审查" : isChild ? "子智能体" : "主会话";
                long at = new DateTimeOffset(day.AddHours(9 + (r % 13)).AddMinutes((r * 17) % 60), TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
                long input = (180_000L + (idCounter * 73_123L) % 950_000L) * (model.Contains("astra") ? 2 : 1);
                long cached = (long)(input * (0.72 + (r % 5) * 0.05));
                long output = 4_200L + (idCounter * 1_913L) % 22_000L;
                long reasoning = (long)(output * 0.35);
                entries.Add(new($"syn-{idCounter}", threadId, parentId, agent, at, model, proj, input, cached, output, reasoning, "逐请求记录")
                {
                    Context = model == "gemini-4-neon" ? new(CodexTokenMonitor.Core.AntigravityDbReader.ProviderName)
                        : new("openai", true, model == "codex-auto-review" ? "guardian" : ""),
                    ResponseId = $"resp-{idCounter}", TurnId = $"turn-{idCounter}"
                });
                if (homeOnly && model != "gemini-4-neon" && r % 4 != 0)
                    speedEvidence.Add(new(threadId, $"turn-{idCounter}", r % 4 == 1 ? RequestedSpeed.Fast : RequestedSpeed.Standard));
            }
        }
        using (var store = new UsageStore(data))
        {
            store.ReplaceFile("synthetic-review.jsonl", "synthetic", new(entries.ToArray(), new()));
            if (homeOnly) store.ApplySpeedEvidence(speedEvidence);
            var quota = new List<QuotaObservation>();
            var end = clock.GetUtcNow();
            foreach (var (tool, pool) in new[] { ("Codex", "codex"), ("Antigravity", "Gemini"), ("Antigravity", "Claude / GPT") })
            {
                for (int i = 0; i < 42; i++)
                    quota.Add(new(tool, "demo", pool, 10080, 99 - 1.4 * i, end.AddHours((i - 41) * 4), end.AddHours(4)));
                if (!homeOnly || tool != "Codex")
                    quota.Add(new(tool, "demo", pool, 300, homeOnly && pool == "Gemini" ? 0 : 86, end, end.AddHours(3)));
            }
            store.AppendQuotaObservations(quota);
        }

        var demoSettings = new HistorySettings { Subscriptions = [
            new("demo-codex", "ChatGPT Plus", 20m, "2026-10-29", ToolScope: "Codex"),
            new("demo-google", "Google AI Pro", 19.99m, "2026-10-29", ToolScope: "Antigravity")] };
        demoSettings.Save(data);

        RunOnDesktopOnce(() =>
        {
            void SaveShot(Form form, string name)
            {
                if (form is UsageDashboard dash) DashboardTests.Settle(dash);
                var wait = Stopwatch.StartNew();
                while (UiMotion.ActiveTransitions > 0 && wait.Elapsed < TimeSpan.FromSeconds(3)) { Application.DoEvents(); Thread.Sleep(10); }
                Application.DoEvents();
                form.Refresh();
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(Path.Combine(outDir, $"{label}-{name}.png"));
            }

            ThemeService.Configure(false);
            using var window = new UsageDashboard(home, data, clock: clock, antigravityHome: Path.Combine(scratch, "cap-ag")) { MaximumSize = new Size(3840, 2160) };
            window.Show();
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(15); }
            DashboardTests.Settle(window);

            if (homeOnly)
            {
                VerifyAndCaptureHome(window, DateOnly.FromDateTime(today), outDir, entries, speedEvidence);
                window.Close();
                Application.DoEvents();
                return;
            }
            var controls = Descendants(window).ToArray();
            var search = controls.OfType<TextBox>().Single(c => c.AccessibleName == "搜索");
            var moreFilters = controls.OfType<Button>().Single(b => b.AccessibleName == "展开来源与角色筛选");
            var cumulative = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token");
            var cumulativeCost = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计API估算");

            Button ButtonNamed(string name) => controls.OfType<Button>().Single(b => b.AccessibleName == name);
            var moreTools = ButtonNamed("更多工具");
            var theme = ButtonNamed("切换深浅主题");
            void Page(string name) => ButtonNamed("导航：" + name).PerformClick();
            void CapturePages(string mode)
            {
                var wide = window.LogicalToDeviceUnits(new Size(1440, 940));
                window.ClientSize = wide;
                Page("用量总览");
                SaveShot(window, $"1440-overview-{mode}");
                window.OpenDailyDetails();
                DashboardTests.Settle(window);
                if (!Descendants(window).OfType<DataGridView>().Any(g => g.Visible && g.Rows.Count > 0))
                    throw new InvalidOperationException("Opening daily details must show the cached daily records.");
                SaveShot(window, $"1440-daily-{mode}");
                Page("项目分析");
                SaveShot(window, $"1440-projects-{mode}");
                Page("模型分析");
                if (!Descendants(window).OfType<UsageTrend>().Single().Visible)
                    throw new InvalidOperationException("The wide model view must display its usage chart.");
                SaveShot(window, $"1440-models-{mode}");
                window.ClientSize = new Size(1440, 940);
                SaveShot(window, $"medium-models-{mode}");
                window.Size = window.MinimumSize;
                SaveShot(window, $"1060-minimum-{mode}");
                window.ClientSize = wide;
                moreTools.PerformClick();
                Page("会话与子任务");
                moreTools.PerformClick();
                SaveShot(window, $"1440-sessions-{mode}");
                Page("额度记录");
                var until = Stopwatch.StartNew();
                while (!Descendants(window).OfType<QuotaTrendChart>().Any(c => c.Visible) && until.Elapsed < TimeSpan.FromSeconds(5))
                { Application.DoEvents(); Thread.Sleep(10); }
                if (!Descendants(window).OfType<QuotaTrendChart>().Any(c => c.Visible))
                    throw new InvalidOperationException("Quota chart did not appear.");
                SaveShot(window, $"1440-quota-{mode}");
                using var subscription = new SubscriptionDialog(entries.ToArray(), demoSettings, DateOnly.FromDateTime(today));
                subscription.Show(window);
                SaveShot(subscription, $"subscription-{mode}");
                var cycles = Descendants(subscription).OfType<DataGridView>().Single();
                if (cycles.Controls.OfType<HScrollBar>().Any(s => s.Visible) ||
                    cycles.Rows[0].Cells[^1].PreferredSize.Width > cycles.Columns[^1].Width)
                    throw new InvalidOperationException("The default subscription view must show the full net value without horizontal scrolling.");
                subscription.Close();
            }

            CapturePages("light");
            window.OpenDailyDetails();
            bool originalTokens = cumulative.Checked, originalCost = cumulativeCost.Checked;

            // 2. 1440x940 Light Overview with Cumulative Token + Cost curves & expanded filters
            cumulative.Checked = true;
            cumulativeCost.Checked = true;
            moreFilters.PerformClick();
            SaveShot(window, "1440-overview-cumulative-expanded");
            moreFilters.PerformClick();
            cumulative.Checked = originalTokens;
            cumulativeCost.Checked = originalCost;

            moreTools.PerformClick(); theme.PerformClick(); moreTools.PerformClick();
            CapturePages("dark");
            moreTools.PerformClick(); theme.PerformClick(); moreTools.PerformClick();
            window.OpenDailyDetails();
            search.Text = "nonexistent-filter-keyword-xyz";
            SaveShot(window, "1440-empty-light");

            window.Close();
            Application.DoEvents();
        });
    }
}
