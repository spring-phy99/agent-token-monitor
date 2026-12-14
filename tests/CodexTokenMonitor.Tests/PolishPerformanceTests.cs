using System.Text.Json;
using System.Text.Json.Nodes;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class PolishPerformanceTests
{
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control c in parent.Controls) { yield return c; foreach (var nested in Descendants(c)) yield return nested; } }
    public static void Run(string root) => DashboardTests.RunOnDesktop(() => RunChecks(root));

    private static void RunChecks(string root)
    {
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Polish/performance: " + why); }
        string area = Path.Combine(root, "artifacts/tests/polish-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), folder = Path.Combine(home, "sessions"); Directory.CreateDirectory(folder);
        string empty = Path.Combine(folder, "placeholder.jsonl"); File.WriteAllBytes(empty, []);
        var first = HistoryCollector.Collect(home, data);
        Check(first is { Failed: 0, EmptyFiles: 1, Records: 0 } && first.EmptyPaths.SequenceEqual([empty]), "Zero-byte placeholders are reported without a false read failure");
        Check(new FileInfo(empty).Length == 0, "Collection leaves the original empty source unchanged");
        string[] Lines(string id, bool child = false, int requests = 1) => new[]
        {
            JsonSerializer.Serialize(new { timestamp = "2026-10-23T00:00:00Z", type = "session_meta", payload = new { id, cwd = @"D:\demo", source = child ? (object)new { subagent = new { thread_spawn = new { parent_thread_id = "parent" } } } : "vscode" } }),
            JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = child ? "gpt-6-luna" : "gpt-6.1-sol" } })
        }.Concat(Enumerable.Range(0, requests).Select(i => JsonSerializer.Serialize(new { timestamp = "2026-10-23T00:00:00Z", type = "token_usage_record", payload = new { thread_id = id, response_id = id + i, usage = new { input_tokens = 1000, cached_input_tokens = 800, output_tokens = 100, reasoning_output_tokens = 20 } } }))).ToArray();
        File.WriteAllLines(empty, Lines("filled"));
        var filled = HistoryCollector.Collect(home, data);
        Check(filled is { Failed: 0, EmptyFiles: 0, Records: 1 }, "A placeholder with later content is automatically retried and indexed");
        File.WriteAllBytes(empty, []); var truncated = HistoryCollector.Collect(home, data);
        using (var store = new UsageStore(data)) Check(truncated.EmptyFiles == 1 && store.ReadAll().Single().Total == 1100, "Temporarily empty sources do not erase saved usage");
        string bad = Path.Combine(folder, "corrupt.jsonl.zst"); File.WriteAllBytes(bad, [0, 1, 2, 3]);
        var failure = HistoryCollector.Collect(home, data);
        Check(failure.Failed == 1 && failure.Failures.Single().Path == bad && failure.Failures[0].Reason.Length > 0, "Nonempty corrupt files retain their real error and exact path");
        using (var store = new UsageStore(data)) Check(store.LastReport()!.Failures[0] == failure.Failures[0], "Failure details survive report persistence");
        var old = JsonNode.Parse(JsonSerializer.Serialize(failure))!.AsObject();
        old.Remove("EmptyFiles"); old.Remove("EmptyPaths"); old.Remove("Failures");
        var legacy = JsonSerializer.Deserialize<ScanReport>(old.ToJsonString())!;
        Check(legacy.EmptyPaths.Length == 0 && legacy.Failures.Length == 0 && legacy.Failed == 1, "Reports from old scheduled collectors remain readable");
        using (var numberFont = Presentation.NumberFont(20)) using (var textFont = Presentation.TextFont())
            Check(numberFont.FontFamily.Name == textFont.FontFamily.Name && numberFont.Style == FontStyle.Regular, "Chinese and numbers share a family without synthetic bold");
        var chartRows = new[] { new UsageEntry("r", "t", null, "主会话", DateTimeOffset.Parse("2026-10-23T12:00:00+08:00").ToUnixTimeMilliseconds(), "gpt-6.1-sol", @"D:\demo", 4_500_000_000, 4_000_000_000, 17_780_000, 1_000_000, "synthetic") };
        using (var chart = new UsageTrend { Size = new Size(1720, 270), BucketHours = 1 })
        {
            chart.SetDays(HistoryQuery.Daily(chartRows, "2026-09-24", "2026-10-23"), chartRows);
            float original = chart.PlotRectangle.Width; chart.Cumulative = chart.CumulativeCost = true;
            Check(original - chart.PlotRectangle.Width is > 0 and <= 110, "Two cumulative scales consume at most 110 extra pixels for the reported data range");
            decimal tokens = chart.CumulativeTotals()[^1], usd = chart.CumulativeCosts()[^1].Usd;
            chart.Series = UsageSeries.Output; chart.Cumulative = false; chart.CumulativeCost = false; chart.Cumulative = chart.CumulativeCost = true;
            Check(chart.CumulativeTotals()[^1] == tokens && chart.CumulativeCosts()[^1].Usd == usd, "Presentation switches preserve complete cumulative quantities");
            chart.HoverText(0); long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) GC.KeepAlive(chart.HoverText(i));
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(bytes < 2_000_000, $"200 hourly hovers have bounded allocation independent of 720 cumulative points ({bytes:N0} bytes)");
            chart.BucketHours = 0;
            Check(chart.CumulativeTotals()[^1] == tokens && chart.CumulativeCosts()[^1].Usd == usd, "A real granularity change rebuilds data without changing totals");
        }
        string uiHome = Path.Combine(area, "ui-home"), uiData = Path.Combine(area, "ui-data"), uiFolder = Path.Combine(uiHome, "sessions"); Directory.CreateDirectory(uiFolder);
        File.WriteAllLines(Path.Combine(uiFolder, "parent.jsonl"), Lines("parent"));
        File.WriteAllLines(Path.Combine(uiFolder, "child.jsonl"), Lines("child", true, 2));
        File.WriteAllBytes(Path.Combine(uiFolder, "empty.jsonl"), []);
        string uiBad = Path.Combine(uiFolder, "bad.jsonl.zst"); File.WriteAllBytes(uiBad, [0, 1, 2, 3]);
        using var window = new UsageDashboard(uiHome, uiData); window.Show(); var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(15); }
        Check(window.LoadedHistory, "Window indexes the fixture including failure and empty-source diagnostics");
        var controls = Descendants(window).ToArray(); var tabs = controls.OfType<TabControl>().Single();
        controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
        DashboardTests.Settle(window);
        var daily = tabs.TabPages[0].Controls.OfType<DataGridView>().Single(); var modelGrid = tabs.TabPages[2].Controls.OfType<DataGridView>().Single();
        Check(Convert.ToInt32(daily.Rows[0].Cells[1].Value) == 3 && modelGrid.Rows.Count == 0, "Only the visible ledger is materialized, with correct initial totals");
        tabs.SelectedIndex = 2; Application.DoEvents(); Check(modelGrid.Rows.Count == 2, "First navigation materializes the correct model ledger");
        var models = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "模型");
        models.SelectedItem = models.Items.Cast<object>().Single(o => o.ToString() == "gpt-6.1-sol");
        tabs.SelectedIndex = 0; DashboardTests.Settle(window);
        Check(Convert.ToInt32(daily.Rows[0].Cells[1].Value) == 1, "A previously hidden ledger is refreshed for the latest filter on navigation");
        models.SelectedIndex = 0; tabs.SelectedIndex = 3; DashboardTests.Settle(window);
        var sessionGrid = Descendants(tabs.TabPages[3]).OfType<DataGridView>().Single();
        var rootRow = sessionGrid.Rows.Cast<DataGridViewRow>().Single(r => r.Tag is SessionUsage { Id: "parent" });
        Check(rootRow.Tag is SessionUsage { Own.Total: 1100, Subtree.Total: 3300 }, "Lazy rendering retains root own/subtree attribution exactly");
        var detailButton = controls.OfType<Button>().Single(b => b.AccessibleName == "统计详情");
        Check(detailButton.Visible && detailButton.Text.Contains("提示") && !controls.OfType<Label>().Any(l => l.Text.StartsWith("已索引")), "The footer is absent and actual diagnostics have a visible on-demand entry");
        string description = window.StatisticsDescription();
        Check(description.Contains(uiBad) && description.Contains("空文件：1") && description.Contains("真正读取失败：1"), "Details distinguish the empty source and identify the actual corrupt file");
        using (var dialog = new StatisticsDetailsDialog(description))
        {
            dialog.Show(window); Application.DoEvents();
            var body = Descendants(dialog).OfType<TextBox>().Single();
            Check(body.ReadOnly && body.Text.Contains(uiBad) && body.Text.Contains("费用口径"), "The actual details window exposes selectable read-only diagnostics and full pricing basis");
            string captures = Path.Combine(root, "artifacts/verification/v0.6.3"); Directory.CreateDirectory(captures);
            using var bitmap = new Bitmap(dialog.Width, dialog.Height); dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size)); bitmap.Save(Path.Combine(captures, "statistics-details.png"));
            dialog.Close();
        }
        window.Close(); Application.DoEvents();
        Console.WriteLine($"PASS: {checks} polish/performance assertions (compact scales, preserved accounting, source diagnostics, lazy ledgers and hover allocations).");
    }
}
