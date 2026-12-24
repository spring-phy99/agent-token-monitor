using System.Text;
using System.Text.Json;
using CodexTokenMonitor.Core;

internal static class Program
{
    private static int checks;
    private static readonly string Root = FindRoot();
    private static string FindRoot()
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path is not null && !File.Exists(Path.Combine(path.FullName, "global.json"))) path = path.Parent;
        return path?.FullName ?? throw new InvalidOperationException("Project root not found.");
    }
    private static void Check(bool condition, string message)
    { checks++; if (!condition) throw new InvalidOperationException(message); }
    [STAThread]
    public static int Main(string[] args)
    {
        // UI regressions must fail the test process, never leave a modal .NET error dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        try
        {
            if (args is ["--policy-optimization"]) { PolicyOptimizationTests.Run(); return 0; }
            if (args is ["--antigravity"]) { AntigravityTests.Run(Root); return 0; }
            if (args is ["--workbuddy"]) { WorkBuddyTests.Run(Root); return 0; }
            if (args is ["--subscription"]) { SubscriptionTests.Run(Root); return 0; }
            if (args is ["--subscription-capture", var subOut]) { SubscriptionTests.Capture(subOut); return 0; }
            if (args is ["--store-optimization"]) { StoreOptimizationTests.Run(Root); return 0; }
            if (args is ["--core-optimization"]) { CoreOptimizationTests.Run(Root); return 0; }
            if (args is ["--dashboard-optimization"]) { DashboardOptimizationTests.Run(Root); return 0; }
            if (args is ["--motion-recovery"]) { MotionRecoveryTests.Run(Root); return 0; }
            if (args is ["--detail-polish"]) { DetailPolishTests.Run(Root); return 0; }
            if (args is ["--caption-hover", var hoverMode]) { CaptionHoverTests.Run(Root, hoverMode); return 0; }
            if (args is ["--dense-navigation"]) { DenseChartTests.Run(Root); return 0; }
            if (args is ["--chart-profile", var profileLabel]) { DenseChartTests.Profile(Root, profileLabel); return 0; }
            if (args is ["--themes"]) { ThemeTests.Run(Root); return 0; }
            if (args is ["--parity", var manifest]) { Console.WriteLine(JsonSerializer.Serialize(Parity(manifest))); return 0; }
            if (args is ["--real-readonly"]) { RealReadOnly(); return 0; }
            if (args is ["--benchmark"]) { Benchmark(); return 0; }
            if (args is ["--gui"]) { GuiTests(); return 0; }
            if (args is ["--history"]) { HistoryTests.Run(Root); return 0; }
            if (args is ["--history-incremental"]) { HistoryIncrementalTests.Run(Root); return 0; }
            if (args is ["--credit-history"]) { CreditHistoryTests.Run(Root); return 0; }
            if (args is ["--quota-trends"])
            {
                QuotaTrendTests.Run(Root);
                return 0;
            }
            if (args is ["--quota-history"])
            {
                CodexQuotaTests.Run(Root);
                QuotaHistoryTests.Run(Root);
                return 0;
            }
            if (args is ["--profile-history", var historyHome, var historyData, var historyOutput]) { HistoryScanBenchmark.Run(Root, historyHome, historyData, historyOutput); return 0; }
            if (args is ["--audit-history-projection", var projectionHome, var projectionOutput]) { HistoryScanBenchmark.VerifyProjection(projectionHome, projectionOutput); return 0; }
            if (args is ["--capture-fluent-ui"]) { FluentUiCaptures.Run(Root); return 0; }
            if (args is ["--timeline"]) { TimelineTests.Run(); return 0; }
            if (args is ["--presentation"]) { PresentationTests.Run(); return 0; }
            if (args is ["--dashboard-refinements"]) { DashboardRefinementTests.Run(Root); return 0; }
            if (args is ["--polish-performance"]) { PolishPerformanceTests.Run(Root); return 0; }
            if (args is ["--enhancements"]) { EnhancementTests.Run(Root); return 0; }
            if (args is ["--speed-widget"]) { SpeedWidgetTests.Run(Root); return 0; }
            if (args is ["--choice-gui"]) { ChoiceControlTests.Run(Root); return 0; }
            if (args is ["--classic-refinements"]) { ClassicRefinementsTests.Run(Root); return 0; }
            if (args is ["--sources"]) { SourceRoleTests.Run(Root); return 0; }
            if (args is ["--filter-usability"]) { FilterUsabilityTests.Run(Root); return 0; }
            if (args is ["--professional-ui"]) { ProfessionalUiTests.Run(Root); return 0; }
            if (args is ["--apple-motion"]) { AppleMotionTests.Run(Root); return 0; }
            if (args is ["--feel-curve"]) { FeelCurveTests.Run(); return 0; }
            if (args is ["--native-motion-perf", var motionMode]) { NativeMotionPerformanceTests.Run(Root, motionMode); return 0; }
            if (args is ["--dashboard-gui"]) { DashboardTests.Run(Root); return 0; }
            if (args is ["--capture-history-ui", var home, var data, var captures]) { HistoryUiCaptures.Run(home, data, captures); return 0; }
            if (args is ["--pricing"]) { PricingTests.Run(Root); return 0; }
            if (args is ["--speed-tier"]) { FastTierIntegrationTests.Run(Root); return 0; }
            if (args is ["--accounting"]) { AccountingTests.Run(Root); return 0; }
            if (args is ["--live-capture"]) { LiveCaptureTests.Run(Root); return 0; }
            if (args is ["--live-capture-data"]) { LiveCaptureTests.Run(Root, loopback: false); return 0; }
            if (args is ["--live-capture-gui"]) { LiveCaptureGuiTests.Run(Root); return 0; }
            if (args is ["--accounting-gui"]) { AccountingTests.Gui(Root); return 0; }
            if (args is ["--audit-accounting", var databasePath, var accountingOutput]) { AccountingTests.Audit(databasePath, accountingOutput); return 0; }
            if (args is ["--history-query"]) { HistoryQueryTests.Run(); return 0; }
            if (args is ["--historical-merge"]) { HistoricalMergeTests.Run(Root); return 0; }
            if (args is ["--tray"]) { TrayTests.Run(Root); return 0; }
            if (args is ["--updates"]) { UpdateTests.Run(Root); return 0; }
            if (args is ["--release-handoff"]) { TrayTests.RunReleaseHandoff(Root); return 0; }
            if (args is ["--model-charts"]) { ModelChartTests.Run(Root); return 0; }
            if (args is ["--audit-historical-merge", var database, var mergeAudit]) { HistoricalMergeTests.Audit(database, mergeAudit); return 0; }
            if (args is ["--benchmark-history", var output]) { HistoryBenchmark.Run(output); return 0; }
            if (args is ["--benchmark-dashboard", var outputPath]) { DashboardBenchmark.Run(Root, outputPath); return 0; }
            if (args is ["--audit-logs", var logHome, var usageData, var auditOutput]) { DashboardBenchmark.Audit(logHome, usageData, auditOutput); return 0; }
            if (args is ["--review-harness", var reviewOut, var reviewLabel]) { ReviewHarness.Run(Root, reviewOut, reviewLabel); return 0; }
            if (args is ["--review-capture", var capOut, var capLabel]) { ReviewHarness.Run(Root, capOut, capLabel, captureOnly: true); return 0; }
            if (args is ["--home-overview", var homeOutput]) { ReviewHarness.Run(Root, homeOutput, "home", captureOnly: true, homeOnly: true); return 0; }
            if (args is ["--profile-gui"]) { ProfileGui(); return 0; }
            if (args.Length > 0) { Console.Error.WriteLine("Unrecognized test command: " + args[0]); return 2; }
            Parity(Path.Combine(Root, "tests/fixtures/cases.json"));
            ReaderTests();
            Console.WriteLine($"PASS: {checks} C# assertions (fixtures, intervals, incremental I/O, rotation, catalog, robustness).");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static object Normalized(Statistics r) => new
    {
        sample_count = r.SampleCount, output_tokens = r.OutputTokens, timed_samples = r.TimedSamples,
        reasoning_tokens = r.ReasoningTokens,
        duration_seconds = r.DurationSeconds, rate = r.Rate, cache_percent = r.CachePercent,
        cache_samples = r.CacheSamples, input_tokens = r.InputTokens, cached_input_tokens = r.CachedInputTokens
    };
    private static Dictionary<string, object> Parity(string manifest)
    {
        using var cases = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var result = new Dictionary<string, object>();
        foreach (var c in cases.RootElement.EnumerateArray())
        {
            using var reader = new SessionReader();
            reader.Update(c.GetProperty("paths").EnumerateArray().Select(p => Path.Combine(Root, p.GetString()!)));
            var m = reader.Measurements;
            var s = c.GetProperty("selection");
            string mode = s.GetProperty("mode").GetString()!;
            var selection = mode == "messages"
                ? new Selection(mode, FirstId: m.Messages[s.GetProperty("first_index").GetInt32()].Id, LastId: m.Messages[s.GetProperty("last_index").GetInt32()].Id)
                : new Selection(mode, LogEvent.Timestamp(s.GetProperty("start").GetString()), LogEvent.Timestamp(s.GetProperty("end").GetString()));
            var statistics = Statistics.Calculate(m.Samples, m.Messages, selection);
            var normalized = Normalized(statistics);
            using var actual = JsonDocument.Parse(JsonSerializer.Serialize(normalized));
            foreach (var expected in c.GetProperty("expected").EnumerateObject())
            {
                var value = actual.RootElement.GetProperty(expected.Name);
                Check(expected.Value.ValueKind == JsonValueKind.Null ? value.ValueKind == JsonValueKind.Null
                    : value.ValueKind == JsonValueKind.Number && Math.Abs(value.GetDouble() - expected.Value.GetDouble()) < 1e-7,
                    $"{c.GetProperty("name").GetString()}: {expected.Name}: {value} != {expected.Value}");
            }
            double?[] durations = m.Samples.Select(s => s.DurationMs).ToArray();
            var expectedDurations = c.GetProperty("expected_durations_ms").EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? (double?)null : v.GetDouble()).ToArray();
            Check(durations.Length == expectedDurations.Length && durations.Zip(expectedDurations).All(pair =>
                pair.First is null ? pair.Second is null : pair.Second.HasValue && Math.Abs(pair.First.Value - pair.Second.Value) < 0.01), "Independent per-response durations");
            var row = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(normalized))!;
            row["durations_ms"] = durations;
            row["start_ms"] = statistics.Start;
            row["end_ms"] = statistics.End;
            result[c.GetProperty("name").GetString()!] = row;
        }
        return result;
    }
    private static readonly string Start = "{\"timestamp\":\"2026-01-01T00:00:00Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n";
    private static string Record(string id = "r", int second = 5, string? extra = null) =>
        JsonSerializer.Serialize(new { timestamp = $"2026-01-01T00:00:{second:00}Z", type = "token_usage_record", payload = new
        { response_id = id, usage = new { input_tokens = 1000, cached_input_tokens = 750, output_tokens = 100, reasoning_output_tokens = 30 }, ignored = extra } }) + "\n";
    private static void ReaderTests()
    {
        string dir = Path.Combine(Root, "artifacts/tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "rollout.jsonl");
        File.WriteAllText(path, Start, new UTF8Encoding(false));
        using var reader = new SessionReader();
        reader.Update([path]);
        byte[] bytes = Encoding.UTF8.GetBytes(Record(extra: "中文"));
        int split = Array.IndexOf(bytes, (byte)0xE4) + 1;
        // Default serializer escapes Chinese; explicitly place it into ignored field for UTF-8 split.
        bytes = Encoding.UTF8.GetBytes(Record(extra: "中文").Replace("\\u4E2D\\u6587", "中文"));
        split = Array.IndexOf(bytes, (byte)0xE4) + 1;
        Check(split > 0, "UTF8 split fixture");
        using (var file = new FileStream(path, FileMode.Append)) file.Write(bytes, 0, split);
        reader.Update([path]);
        Check(reader.Measurements.Samples.Count == 0, "Partial UTF8 must wait");
        using (var file = new FileStream(path, FileMode.Append)) file.Write(bytes, split, bytes.Length - split);
        reader.Update([path]);
        Check(reader.Measurements.Samples.Single().Rate == 20, "Append rate");
        long before = reader.BytesRead;
        reader.Update([path]);
        Check(reader.BytesRead == before, "Unchanged poll does not reparse bytes");
        File.AppendAllText(path, Record("b", 10)); reader.Update([path]);
        Check(reader.BytesRead - before == Encoding.UTF8.GetByteCount(Record("b", 10)), "Only new bytes parsed");
        Check(reader.Measurements.Samples.Count == 2, "Append no replay");
        File.WriteAllText(path, Start + Record("z", 6)); reader.Update([path]);
        Check(reader.Measurements.Samples.Single().Rate == 100d / 6, "Truncation resets");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
        File.WriteAllText(path, Start + Record("y", 8)); reader.Update([path]);
        Check(reader.Measurements.Samples.Single().Rate == 12.5, "Same-length rewrite resets");
        string replacement = Path.Combine(dir, "replacement.jsonl");
        File.WriteAllText(replacement, Start + Record("replacement", 9) + Record("replacement2", 12));
        File.Move(replacement, path, true); reader.Update([path]);
        Check(reader.Measurements.Samples.Count == 2 && reader.Measurements.Samples[0].ResponseId == "replacement", "Larger replacement resets");
        File.WriteAllText(path, Start + "{bad}\n[]\n{\"type\":\"event_msg\",\"payload\":42}\n" + Record());
        using var malformed = new SessionReader(); malformed.Update([path]);
        Check(malformed.MalformedLines == 1 && malformed.Measurements.Samples.Count == 1, "Malformed lines isolated");
        File.WriteAllText(path, Start + Record().TrimEnd());
        using var eof = new SessionReader(); eof.Update([path]); eof.Update([path]);
        Check(eof.Measurements.Samples.Count == 1, "Complete EOF accepted once");
        File.AppendAllText(path, "\n" + Record("b", 10)); eof.Update([path]);
        Check(eof.Measurements.Samples.Count == 2, "EOF newline append");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        bool canceled = false;
        try { using var c = new SessionReader(); c.Update([path], cancelled.Token); } catch (OperationCanceledException) { canceled = true; }
        Check(canceled, "Reader cancellation");
        File.Delete(path); eof.Update([path]);
        Check(eof.Unreadable > 0, "Missing file visible");
        File.WriteAllText(path, Start + Record("restored")); eof.Update([path]);
        Check(eof.Measurements.Samples.Single().ResponseId == "restored", "Missing file recovers");
        bool rejected = false;
        try { using var forbidden = new JsonlTail(Path.Combine(dir, "auth.json")); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "Credential path rejected");
        var m = new Measurements();
        m.Feed(new(null, "token_usage_record", "", Id: "unknown", Usage: new(null, null, 25, null)));
        Check(m.Samples.Count == 1 && m.Samples[0].Rate is null && m.MissingTimestamps == 1, "Missing timestamp usage retained without timing");
        Check(Statistics.Calculate(m.Samples, m.Messages, new("time", 0, 1)).SampleCount == 0, "Unlocated sample excluded from range");
        Check(Statistics.Calculate(m.Samples, m.Messages, new()).OutputTokens == 25, "Session retains unlocated sample");
        bool reversed = false;
        try { Statistics.Calculate(m.Samples, m.Messages, new("time", 2, 1)); } catch (ArgumentException) { reversed = true; }
        Check(reversed, "Invalid time rejected");
        // Discovery only visits whitelisted session roots. A deliberately invalid auth file is never read.
        Directory.CreateDirectory(Path.Combine(dir, "sessions"));
        File.WriteAllText(Path.Combine(dir, "auth.json"), "never read");
        string meta = "{\"timestamp\":\"2026-01-01T00:00:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"same-id\",\"originator\":\"vscode\"}}\n";
        File.WriteAllText(Path.Combine(dir, "sessions/a.jsonl"), meta + Start + Record());
        File.WriteAllText(Path.Combine(dir, "sessions/b.jsonl"), meta + Start + Record());
        File.WriteAllText(Path.Combine(dir, "session_index.jsonl"), "{\"id\":\"same-id\",\"thread_name\":\"fixture title\"}\n");
        var catalog = new SessionCatalog(dir); var sessions = catalog.Refresh();
        Check(sessions.Length == 1 && sessions[0].Paths.Length == 2 && sessions[0].Title == "fixture title", "Metadata grouping and title index");
        using var overlap = new SessionReader(); overlap.Update(sessions[0].Paths);
        Check(overlap.Measurements.Samples.Count == 1, "Exact overlap dedup");
        var items = new Measurements();
        items.Feed(new(0, "event_msg", "user_message", MessageHash: "1234567890ABCDEF", Preview: "same"));
        items.Feed(new(500, "response_item", "message", Role: "user", MessageHash: "1234567890ABCDEF", Preview: "same"));
        Check(items.Messages.Count == 1, "Canonical and fallback user message merge");
        var parallel = new Measurements();
        parallel.Feed(new(0, "event_msg", "task_started"));
        parallel.Feed(new(1000, "response_item", "function_call", CallId: "a"));
        parallel.Feed(new(2000, "response_item", "custom_tool_call", CallId: "b"));
        parallel.Feed(new(3000, "token_usage_record", "", Id: "first", Usage: new(1000, 750, 100, 30)));
        parallel.Feed(new(10000, "response_item", "function_call_output", CallId: "a"));
        parallel.Feed(new(20000, "response_item", "custom_tool_call_output", CallId: "b"));
        parallel.Feed(new(25000, "token_usage_record", "", Id: "second", Usage: new(1000, 750, 100, 30)));
        Check(parallel.Samples[0].DurationMs == 1000 && parallel.Samples[1].DurationMs == 5000, "Parallel tool wait fully excluded");
        parallel.Feed(new(30000, "response_item", "function_call_output", CallId: "orphan"));
        parallel.Feed(new(35000, "token_usage_record", "", Id: "third", Usage: new(1000, 750, 100, 30)));
        Check(parallel.Samples[2].Rate is null, "Orphan output cannot time an unknown tool gap");
        string emptyTotals = "{\"timestamp\":\"2026-01-01T00:00:05Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"output_tokens\":100},\"total_token_usage\":{}}}}";
        var noTotals = new Measurements(); noTotals.Feed(new(0,"event_msg","task_started"));
        noTotals.Feed(LogEvent.Parse(Encoding.UTF8.GetBytes(emptyTotals))!);
        noTotals.Feed(LogEvent.Parse(Encoding.UTF8.GetBytes(emptyTotals.Replace("00:00:05", "00:00:10")))!);
        Check(noTotals.Samples.Count == 2, "Empty cumulative object is not a repeat counter");
        var invalid = LogEvent.Parse(Encoding.UTF8.GetBytes("{\"type\":\"token_usage_record\",\"payload\":{\"usage\":{\"input_tokens\":-1,\"cached_input_tokens\":\"12\",\"output_tokens\":10000000000000000000000,\"reasoning_output_tokens\":1.5}}}"));
        Check(invalid?.Usage == new Usage(null,null,null,null), "Negative, string, overflow and fractional counts remain unknown");
        Check(LogEvent.Timestamp("2026-01-01T00:00:00") is null, "Unspecified timestamp timezone rejected");
        foreach (string origin in new[] { "codex_desktop", "codex_cli_rs", "codex_vscode" })
        {
            string clientFile = Path.Combine(dir, "sessions/" + origin + ".jsonl");
            File.WriteAllText(clientFile, meta.Replace("\"same-id\"", JsonSerializer.Serialize(origin)).Replace("\"vscode\"", JsonSerializer.Serialize(origin)) + Start + Record());
        }
        var clients = new SessionCatalog(dir).Refresh();
        Check(clients.Length == 4 && clients.All(s => s.Paths.Length > 0), "Desktop CLI VS Code shared schema discovery");
        // Large tool records are streamed, not subject to an 8 MiB history tail cutoff.
        File.WriteAllText(path, Start + Record("a") + JsonSerializer.Serialize(new { type = "response_item", payload = new { type = "function_call_output", output = new string('x', 9 * 1024 * 1024) } }) + "\n" + Record("b", 10));
        using var large = new SessionReader(); large.Update([path]);
        Check(large.Measurements.Samples.Count == 2, "History > 8 MiB complete");
        File.WriteAllText(path, Start + new string('x', JsonlTail.MaximumLineBytes + 1) + "\n" + Record());
        using var oversized = new SessionReader(); oversized.Update([path]);
        Check(oversized.OversizedLines == 1 && oversized.Measurements.Samples.Count == 1, "Oversized line bounded and recovers");
    }
    private static void RealReadOnly()
    {
        var catalog = new SessionCatalog(SessionCatalog.DefaultHome);
        var sessions = catalog.Refresh();
        // Only numeric/schema summaries leave this method. Never serialize IDs, text, paths, or titles.
        var candidates = sessions.Take(3).ToArray();
        var summaries = new List<object>();
        foreach (var session in candidates)
        {
            var before = session.Paths.Select(p => (new FileInfo(p).Length, File.GetLastWriteTimeUtc(p))).ToArray();
            using var reader = new SessionReader(); reader.Update(session.Paths);
            var m = reader.Measurements;
            var after = session.Paths.Select(p => (new FileInfo(p).Length, File.GetLastWriteTimeUtc(p))).ToArray();
            summaries.Add(new { segments = session.Paths.Length, samples = m.Samples.Count, timed = m.Samples.Count(s => s.Rate.HasValue),
                cache = m.Samples.Count(s => s.Usage.CacheValid), response = m.Samples.Count(s => s.Source != "legacy"),
                legacy = m.Samples.Count(s => s.Source == "legacy"), malformed = reader.MalformedLines, invalid = m.InvalidUsage,
                bytesRead = reader.BytesRead, sourceStableDuringRead = before.SequenceEqual(after),
                modelsPresent = m.Samples.Count(s => s.Model is not null) });
        }
        string report = JsonSerializer.Serialize(new { sessionCount = sessions.Length, inspected = summaries.Count, summaries });
        File.WriteAllText(Path.Combine(Root, "artifacts/verification/real-readonly.json"), report);
        Console.WriteLine(report);
    }
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void GuiTests()
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string dir = Path.Combine(Root, "artifacts/tests/gui", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sessions"));
        string log = Path.Combine(dir, "sessions/rollout-messages.jsonl");
        File.Copy(Path.Combine(Root, "tests/fixtures/messages-0.jsonl"), log);
        File.Copy(Path.Combine(Root, "tests/fixtures/model-switch-0.jsonl"), Path.Combine(dir, "sessions/rollout-model.jsonl"));
        using var window = new CodexTokenMonitor.MainWindow(home: dir);
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        var deadline = DateTime.UtcNow.AddSeconds(30);
        Exception? error = null;
        int phase = 0, beats = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        window.Shown += (_, _) => timer.Start();
        timer.Tick += (_, _) =>
        {
            try
            {
                beats++;
                if (DateTime.UtcNow > deadline) throw new TimeoutException($"GUI phase {phase}");
                var picker = Find<ComboBox>(window, "Sessions");
                var mode = Find<ComboBox>(window, "Mode");
                var summary = Find<Label>(window, "Summary");
                var status = Find<Label>(window, "Status");
                var grid = Find<DataGridView>(window, "Responses");
                var apply = Find<Button>(window, "Apply");
                switch (phase)
                {
                    case 0 when picker.Items.Count == 2:
                        picker.SelectedIndex = picker.Items.Cast<SessionInfo>().ToList().FindIndex(s => s.Id == "messages"); phase++; break;
                    case 1 when grid.RowCount == 3:
                        Check(summary.Text.Contains("输出：100"), "GUI latest response");
                        mode.SelectedIndex = 1; apply.PerformClick(); phase++; break;
                    case 2 when summary.Text.Contains("输出：300"):
                        Check(summary.Text.Contains("计时覆盖：3/3"), "GUI session coverage");
                        mode.SelectedIndex = 3;
                        Find<ComboBox>(window, "FirstMessage").SelectedIndex = 0;
                        Find<ComboBox>(window, "LastMessage").SelectedIndex = 1;
                        apply.PerformClick(); phase++; break;
                    case 3 when summary.Text.Contains("输出：200"):
                        Check(summary.Text.Contains("响应：2"), "GUI message range");
                        mode.SelectedIndex = 4; grid.CurrentCell = grid[0, 1]; apply.PerformClick(); phase++; break;
                    case 4 when summary.Text.Contains("响应：1"):
                        Check(summary.Text.Contains("输出：100"), "GUI selected response");
                        mode.SelectedIndex = 2;
                        Find<DateTimePicker>(window, "From").Value = new DateTime(2026, 1, 2);
                        Find<DateTimePicker>(window, "To").Value = new DateTime(2026, 1, 1);
                        apply.PerformClick(); phase++; break;
                    case 5 when status.Text.Contains("时间区间无效"):
                        Check(summary.Text.Contains("统计范围无效"), "GUI invalid range visible");
                        // Exact completion bounds are inclusive in local time.
                        var at = new DateTimeOffset(2026, 1, 1, 0, 0, 5, TimeSpan.Zero).LocalDateTime;
                        Find<DateTimePicker>(window, "From").Value = at;
                        Find<DateTimePicker>(window, "To").Value = at;
                        apply.PerformClick(); phase++; break;
                    case 6 when summary.Text.Contains("响应：1") && !status.Text.Contains("时间区间无效"):
                        Check(summary.Text.Contains("输出：100"), "GUI exact time range");
                        File.AppendAllText(log, Record("new-response", 30));
                        mode.SelectedIndex = 1; apply.PerformClick(); phase++; break;
                    case 7 when grid.RowCount == 4 && summary.Text.Contains("输出：400"):
                        Check(true, "GUI live append");
                        picker.SelectedIndex = picker.Items.Cast<SessionInfo>().ToList().FindIndex(s => s.Id == "model-switch");
                        phase++; break;
                    case 8 when grid.RowCount == 2 && summary.Text.Contains("model-b"):
                        Check(summary.Text.Contains("输出：100"), "GUI session switch/model");
                        Check(window.PointToClient(grid.PointToScreen(new Point(grid.Width, 0))).X <= window.ClientSize.Width,
                            "GUI response table stays inside client width");
                        using (var bitmap = new Bitmap(window.Width, window.Height))
                        {
                            window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                            bitmap.Save(Path.Combine(Root, "artifacts/verification/gui-synthetic.png"));
                        }
                        timer.Stop(); window.Close(); break;
                }
            }
            catch (Exception ex) { error = ex; timer.Stop(); window.Close(); }
        };
        Application.Run(window);
        if (error is not null) throw error;
        Check(phase == 8 && window.IsDisposed && beats > 10, "GUI responsive and disposed");
        Console.WriteLine($"PASS: GUI {checks} assertions; {beats} UI heartbeats; {clock.Elapsed.TotalSeconds:F2} seconds.");
    }
    private static void ProfileGui()
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles();
        string path = Path.Combine(Root, "artifacts/tests/profile.jsonl");
        File.Copy(Path.Combine(Root, "artifacts/tests/benchmark.jsonl"), path, true);
        using var window = new CodexTokenMonitor.MainWindow(logs: [path]);
        using var timer = new System.Windows.Forms.Timer { Interval = 3000 };
        int tick = 0;
        window.Shown += (_, _) => timer.Start();
        timer.Tick += (_, _) =>
        {
            if (++tick == 5) { timer.Stop(); window.Close(); return; }
            string at = DateTimeOffset.UtcNow.ToString("o");
            File.AppendAllText(path, JsonSerializer.Serialize(new {timestamp=at,type="token_usage_record",payload=new {response_id="profile"+tick,usage=new {input_tokens=1000,cached_input_tokens=750,output_tokens=100}}})+"\n");
        };
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime; var clock = System.Diagnostics.Stopwatch.StartNew();
        Application.Run(window); process.Refresh();
        double Ms(long ticks) => 1000d * ticks / System.Diagnostics.Stopwatch.Frequency;
        Console.WriteLine(JsonSerializer.Serialize(new {elapsed=clock.Elapsed.TotalSeconds,cpuMs=(process.TotalProcessorTime-cpu).TotalMilliseconds,
            discoveryMs=Ms(window.DiscoveryTicks),readMs=Ms(window.ReadTicks),statsMs=Ms(window.StatisticsTicks),renderMs=Ms(window.RenderTicks),
            renders=window.Renders,bytes=window.ParsedBytes,replays=window.Replays,layouts=window.Layouts,
            threads=process.Threads.Cast<System.Diagnostics.ProcessThread>().Select(t=>new {id=t.Id,cpuMs=t.TotalProcessorTime.TotalMilliseconds}).OrderByDescending(t=>t.cpuMs).Take(5)}));
    }
    private static void Benchmark()
    {
        string path = Path.Combine(Root, "artifacts/tests/benchmark.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = new StreamWriter(path, false, new UTF8Encoding(false)))
        {
            file.Write(Start);
            for (int i = 0; i < 10000; i++) file.Write(Record("bench" + i, i % 60));
        }
        using var reader = new SessionReader();
        var timer = System.Diagnostics.Stopwatch.StartNew(); reader.Update([path]); timer.Stop();
        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        long bytes = reader.BytesRead;
        TimeSpan cpu = proc.TotalProcessorTime;
        var idle = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) { reader.Update([path]); Thread.Sleep(500); }
        idle.Stop(); proc.Refresh();
        var result = new { samples = reader.Measurements.Samples.Count, loadMs = timer.Elapsed.TotalMilliseconds,
            fileBytes = new FileInfo(path).Length, parsedIdleBytes = reader.BytesRead - bytes,
            sampleSeconds = idle.Elapsed.TotalSeconds, cpuMs = (proc.TotalProcessorTime - cpu).TotalMilliseconds,
            workingSetMiB = proc.WorkingSet64 / 1048576d, privateMiB = proc.PrivateMemorySize64 / 1048576d };
        string report = JsonSerializer.Serialize(result);
        File.WriteAllText(Path.Combine(Root, "artifacts/verification/benchmark.json"), report);
        Console.WriteLine(report);
    }
}

