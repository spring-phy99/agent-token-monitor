using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

// Actual Application.Run/WM_PAINT observations. No DrawToBitmap in the measured path;
// these callback intervals are not DWM presentation times or an FPS guarantee.
internal static class MotionRecoveryTests
{
    private static T Field<T>(object owner, string name) => (T)owner.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
    private static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        { yield return child; foreach (var nested in Children(child)) yield return nested; }
    }
    private static async Task Until(Func<bool> condition, string reason)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < 5000) await Task.Delay(8);
        if (!condition()) throw new InvalidOperationException("Motion recovery timeout: " + reason);
    }
    private static UsageEntry[] Entries(int count, bool reverse) => Enumerable.Range(0, count).Select(i =>
    {
        long input = (reverse ? count - i + 3 : i + 1) * 1000L;
        return new UsageEntry("r" + i, "thread" + i % 2, null, "主会话",
            new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.FromHours(8)).AddDays(i).ToUnixTimeMilliseconds(),
            i % 2 == 0 ? "gpt-6.1-sol" : "gpt-6.1-terra", "D:/synthetic/project" + i % 2,
            input, input / 2, 100 + i, 20, "synthetic");
    }).ToArray();
    internal static void Run(string root)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var dispatcher = new Form { Opacity = 0, ShowInTaskbar = false, Size = new(1, 1) };
        Exception? failure = null;
        dispatcher.Shown += async (_, _) =>
        {
            try { await RunAsync(root); }
            catch (Exception error) { failure = error; }
            finally { dispatcher.Close(); }
        };
        Application.Run(dispatcher);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    private static async Task RunAsync(string root)
    {
        string output = Path.Combine(root, "artifacts", "tests", "motion-recovery-" + Guid.NewGuid().ToString("N"));
        bool? policy = UiMotion.TestEnabled; bool keyboard = UiMotion.InputIsKeyboard;
        int checks = 0; var observations = new List<object>();
        void Check(bool value, string reason) { checks++; if (!value) throw new InvalidOperationException("Motion recovery: " + reason); }
        UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
        try
        {
            using (var host = new Form { Text = "Motion recovery: synthetic charts", ClientSize = new(1100, 420) })
            using (var chart = new UsageTrend { Dock = DockStyle.Fill, Professional = true, BucketHours = 0, Cumulative = true, CumulativeCost = true })
            {
                host.Controls.Add(chart); host.Show(); await Task.Delay(40);
                var unmerged = new HistorySettings { UseHistoricalDateMerge = false };
                foreach (int count in new[] { 30, 360, 1000 })
                {
                    var initial = Entries(count, false); var target = Entries(count, true);
                    var initialDays = HistoryQuery.Daily(initial, settings: unmerged);
                    var targetDays = HistoryQuery.Daily(target, settings: unmerged);
                    chart.SetDays(initialDays, initial, unmerged); host.Refresh();
                    await Until(() => !chart.AnimationRunning, "initial chart settles");
                    int intermediate = 0; bool exactDuringPaint = true; var stamps = new List<long>();
                    decimal expected = target.Sum(e => e.Total);
                    void Painted(object? sender, PaintEventArgs e)
                    {
                        stamps.Add(Stopwatch.GetTimestamp());
                        if (chart.SceneValue is > .01 and < .99) intermediate++;
                        exactDuringPaint &= chart.CumulativeTotals().Last() == expected;
                    }
                    chart.Paint += Painted;
                    try
                    {
                        UiMotion.InputIsKeyboard = false; chart.SetDays(targetDays, target, unmerged);
                        Check(chart.SceneRunning, "Cumulative scene starts for " + count + " buckets");
                        Check(chart.CumulativeTotals().Last() == expected, "Target total is exact before the first animated paint");
                        await Until(() => !chart.AnimationRunning, "cumulative scene settles");
                        Check(intermediate > 0 && stamps.Count >= 3, "Native message loop draws intermediate scene frames for " + count + " buckets");
                        Check(exactDuringPaint && chart.TotalBuckets == count, "Animated presentation retains exact total and full range");
                    }
                    finally { chart.Paint -= Painted; }
                    observations.Add(new { scenario = "cumulative", buckets = count, paints = stamps.Count, intermediatePaints = intermediate,
                        intervalsMs = stamps.Zip(stamps.Skip(1), (a, b) => (b - a) * 1000d / Stopwatch.Frequency).ToArray() });
                }
                var a = Entries(30, false); var b = Entries(30, true);
                var da = HistoryQuery.Daily(a, null, null); var db = HistoryQuery.Daily(b, null, null);
                chart.SetDays(da, a); await Until(() => !chart.AnimationRunning, "reverse baseline");
                host.Refresh();
                chart.Scope = "新筛选范围";
                chart.BeginSceneChange();
                chart.SetDays(db, b);
                chart.CommitSceneChange();
                Check(chart.SceneRunning && chart.SceneValue == 0 && chart.CumulativeTotals().Last() == b.Sum(e => e.Total),
                    "A scope binding followed by navigation before WM_PAINT retains the complete visible raster and exact new data");
                await Until(() => !chart.AnimationRunning, "binding before first paint settles");
                chart.SetDays(da, a); await Until(() => !chart.AnimationRunning, "return to reverse baseline");
                chart.SetDays(db, b);
                await Until(() => chart.SceneValue is > .03 and < .9, "first transition reaches an intermediate value");
                chart.SetDays(da, a);
                Check(chart.SceneRunning && chart.SceneValue == 0, "Reversal captures the visible scene and starts at that frame");
                Check(chart.CumulativeTotals().Last() == a.Sum(e => e.Total), "Reversal immediately selects exact target data");
                await Until(() => !chart.AnimationRunning, "reversed scene settles");
                chart.SetDays(db, b); host.Refresh(); host.Hide();
                await Task.Delay(30);
                Check(!chart.AnimationRunning && UiMotion.ActiveTransitions == 0, "Hiding stops all chart transitions");
                host.Show(); await Task.Delay(30); UiMotion.TestEnabled = false;
                chart.SetDays(da, a);
                Check(!chart.AnimationRunning && chart.CumulativeTotals().Last() == a.Sum(e => e.Total), "Reduced motion applies exact target immediately");
                host.Close(); await Task.Delay(20);
                Check(UiMotion.ActiveTransitions == 0, "Chart disposal releases timers");
            }
            UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
            string area = Path.Combine(output, "dashboard"), home = Path.Combine(area, "empty-home");
            Directory.CreateDirectory(home); var records = Entries(30, false);
            using (var store = new UsageStore(area)) store.ReplaceFile("synthetic", "fixture", new(records, new()));
            using (var window = new UsageDashboard(home, area, antigravityHome: Path.Combine(area, "empty-antigravity")))
            {
                window.Show(); await Until(() => window.LoadedHistory, "isolated dashboard loads");
                window.OpenDailyDetails(); // The B-v2 landing page has a heatmap. The daily workspace owns the trend.
                Field<ComboBox>(window, "range").SelectedItem = "全部历史";
                Field<ComboBox>(window, "granularity").SelectedIndex = 1;
                Field<ChoiceSegments>(window, "projectView").SelectedItem = "单个项目";
                await window.PendingPresentation.WaitAsync(TimeSpan.FromSeconds(10));
                await window.PendingTrend.WaitAsync(TimeSpan.FromSeconds(10));
                var chart = Field<UsageTrend>(window, "trend");
                chart.Cumulative = false; chart.CumulativeCost = false;
                window.Refresh(); await Until(() => !chart.AnimationRunning, "dashboard baseline settles");
                Check(chart.Visible, "Navigation test uses a visible chart");
                var buttons = Children(window).OfType<Button>().Where(b => b.AccessibleName?.StartsWith("导航：") == true)
                    .ToDictionary(b => b.AccessibleName![3..]);
                UiMotion.InputIsKeyboard = false;
                buttons["项目分析"].PerformClick();
                Check(!chart.SceneRunning, "Navigation waits for the asynchronous target before starting its scene");
                await window.PendingTrend.WaitAsync(TimeSpan.FromSeconds(10));
                var options = HistorySettings.Load(area);
                var row = Field<DataGridView>(window, "projectGrid").CurrentRow!;
                string project = (string)row.Tag!;
                decimal targetTotal = records.Where(e => options.ProjectKey(e.Project) == project).Sum(e => e.Total);
                Check(chart.Scope == "项目：" + row.Cells[0].Value && chart.CumulativeTotals().Last() == targetTotal && targetTotal < records.Sum(e => e.Total),
                    "The new project data has committed before checking motion");
                Check(chart.SceneRunning, "The new asynchronous target still has a scene transition");
                int navIntermediate = 0, navPaints = 0;
                void NavigationPaint(object? sender, PaintEventArgs e)
                { navPaints++; if (chart.SceneValue is > .01 and < .99) navIntermediate++; }
                chart.Paint += NavigationPaint;
                try { await Until(() => !chart.AnimationRunning, "new navigation scene settles"); }
                finally { chart.Paint -= NavigationPaint; }
                Check(navIntermediate > 0, "The new project target has actual intermediate native paints");
                UiMotion.InputIsKeyboard = false;
                int previousPaints = chart.IntermediateScenePaints;
                buttons["模型分析"].PerformClick(); Task obsolete = window.PendingTrend;
                window.OpenDailyDetails(); Task newest = window.PendingTrend;
                await Task.WhenAll(obsolete, newest).WaitAsync(TimeSpan.FromSeconds(10));
                Check(Field<TabControl>(window, "tabs").SelectedIndex == 0 && Field<ModelChartStyle>(chart, "modelStyle") == ModelChartStyle.Single
                    && chart.CumulativeTotals().Last() == records.Sum(e => e.Total), "A cancelled model target cannot replace the latest daily trend");
                await Until(() => !chart.AnimationRunning, "latest overview settles");
                int overviewPaints = chart.IntermediateScenePaints - previousPaints;
                Check(overviewPaints > 0, $"Latest navigation paints its own intermediate scene after cancellation (visible={chart.Visible}, frames={chart.SceneFrames}, value={chart.SceneValue}, allowed={UiMotion.Allowed})");
                observations.Add(new { scenario = "async-navigation", targetTotal, paints = navPaints, intermediatePaints = navIntermediate, overviewPaints });
                buttons["用量总览"].PerformClick();
                Check(window.ViewingHome && !chart.Visible && !chart.AnimationRunning, "Returning home hides and settles the analysis chart");
                window.Close(); await Task.Delay(30);
                Check(UiMotion.ActiveTransitions == 0, "Closing dashboard releases transition timers");
            }
            Console.WriteLine(JsonSerializer.Serialize(new { status = "passed", checks,
                measurement = "Real WinForms paint callbacks, not DWM presentation FPS", observations }));
            Console.WriteLine($"PASS: {checks} motion recovery assertions");
        }
        finally
        {
            UiMotion.TestEnabled = policy; UiMotion.InputIsKeyboard = keyboard;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(output)) Directory.Delete(output, true);
        }
    }
}
