using CodexTokenMonitor.History;
using CodexTokenMonitor;

internal static class SourceRoleTests
{
    public static void Run(string root)
    {
        UiMotion.TestEnabled = false;
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Source/role: " + why); }
        string area = Path.Combine(root, "artifacts/tests/sources-" + Guid.NewGuid().ToString("N"));
        using var store = new UsageStore(area);
        long at = DateTimeOffset.Parse("2026-10-27T12:00:00+08:00").ToUnixTimeMilliseconds();
        var logs = new[] {
            new UsageEntry("main", "parent", null, "主会话", at, "gpt-6.1-sol", @"D:\demo", 1000, 800, 100, 20, "逐请求记录"),
            new UsageEntry("child", "child", "parent", "子智能体", at, "gpt-6.1-sol", @"D:\demo", 2000, 1800, 200, 30, "逐请求记录") };
        store.ReplaceFile("synthetic.jsonl", "synthetic", new(logs, new()));
        store.AppendRealtime([
            new("live-main", "no-log", at, "gpt-6.1-sol", 3000, 2500, 300, 40, "chatgpt"),
            new("live-review", "review", at, "codex-auto-review", 4000, 3500, 40, 10, "chatgpt"),
            new("duplicate", "parent", at, "gpt-6.1-sol", 9999, 9990, 999, 0, "chatgpt") ]);
        var all = store.ReadAll();
        Check(all.Length == 4 && UsageTotals.Of(all).Total == 10640, "Separating dimensions does not change totals or re-add a log-backed thread's telemetry");
        Check(all.Count(e => e.Source == UsageSource.Logs) == 2 && all.Count(e => e.Source == UsageSource.Realtime) == 2, "Origin comes from the storage branch, not a translated evidence label");
        var live = HistoryQuery.Apply(all, new(Source: UsageSource.Realtime), new());
        Check(live.Length == 2 && live.Any(e => e.Agent == "自动审查"), "Live capture includes its review records as well as records with unknown role");
        Check(live.Single(e => e.Id == "live-main").Agent == "实时补采" && live.All(e => e.Agent != "主会话"), "A missing role is retained without guessing main or child");
        Check(HistoryQuery.Apply(all, new(Agent: "自动审查", Source: UsageSource.Realtime), new()).Single().Id == "live-review", "Source and role filters combine independently");
        Check(HistoryQuery.Apply(all, new(Agent: "主会话", Source: UsageSource.Realtime), new()).Length == 0, "Unknown live role does not silently match main");
        Check(HistoryQuery.Apply(all, new(Agent: "子智能体", Source: UsageSource.Logs), new()).Single().Id == "child", "Own child usage remains individually selectable");
        Check(ApiPricing.Estimate(all, new()).FreeReviews == 1, "Guardian's existing pricing policy remains intact after origin tagging");
        Check(HistoryQuery.Apply(all, new(), new()).SequenceEqual(all), "All-source all-role filter retains the original record set");
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        string home = Path.Combine(area, "home"); Directory.CreateDirectory(Path.Combine(home, "sessions"));
        using var window = new UsageDashboard(home, area);
        var reset = Descendants(window).OfType<Button>().Single(c => c.AccessibleName == "清除筛选");
        window.Show(); var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(10); }
        Check(window.LoadedHistory, "The source/role fixture loads in the real dashboard");
        var controls = Descendants(window).ToArray();
        controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
        DashboardTests.Settle(window);
        var source = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "数据来源");
        var roles = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会话类别");
        var metrics = controls.OfType<MetricsStrip>().Single();
        controls.OfType<Button>().Single(c => c.AccessibleName == "展开来源与角色筛选").PerformClick();
        source.SelectedIndex = 2; DashboardTests.Settle(window);
        Check(metrics.Totals.Requests == 2 && metrics.Totals.Total == 7340, "Live source selection changes the actual summary without losing its Guardian record");
        roles.SelectedItem = roles.Items.Single(item => item.ToString() == "未识别"); DashboardTests.Settle(window);
        Check(metrics.Totals.Requests == 1 && metrics.Totals.Total == 3300, "The unknown role and live source combine in the actual UI");
        var tabs = controls.OfType<TabControl>().Single(); tabs.SelectedIndex = 3; Application.DoEvents();
        var sessionGrid = Descendants(tabs.SelectedTab!).OfType<DataGridView>().Single();
        Check(sessionGrid.Rows.Count == 1 && sessionGrid.Rows[0].Cells[1].Value?.ToString() == "未识别", "The session table names the role consistently instead of displaying its source");
        string captures = Path.Combine(root, "artifacts/verification/v0.8.1"); Directory.CreateDirectory(captures);
        using (var bitmap = new Bitmap(window.Width, window.Height)) { window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(Path.Combine(captures, "dashboard-session-role.png")); }
        reset.PerformClick();
        controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
        DashboardTests.Settle(window);
        Check(source.SelectedIndex == 0 && roles.SelectedIndex == 0 && metrics.Totals.Total == 10640,
            "Reset restores all sources and roles and their original summary");
        window.Size = new Size(1280, 885); tabs.SelectedIndex = 2; Application.DoEvents();
        var modelGrid = Descendants(tabs.SelectedTab!).OfType<DataGridView>().Single();
        int required = modelGrid.ColumnHeadersHeight + 3 * modelGrid.RowTemplate.Height + SystemInformation.HorizontalScrollBarHeight;
        Check(modelGrid.Height >= required, $"Wrapped model controls preserve three full table rows ({modelGrid.Height} >= {required})");
        controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "自定义"; Application.DoEvents();
        Check(modelGrid.Height >= required, "Custom-date controls also preserve the table's row budget");
        window.Close(); Application.DoEvents();
        Console.WriteLine($"PASS: {checks} source/role assertions (independent dimensions, unknown role, Guardian and log-priority deduplication).");
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var item in Descendants(child)) yield return item; } }
}
