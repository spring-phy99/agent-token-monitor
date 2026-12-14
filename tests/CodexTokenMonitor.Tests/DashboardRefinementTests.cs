using System.Runtime.InteropServices;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class DashboardRefinementTests
{
    private sealed class Clock : TimeProvider
    {
        private long stamp;
        private readonly DateTimeOffset start = new(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date.AddHours(9), TimeSpan.FromHours(8));
        public override DateTimeOffset GetUtcNow() => start.AddMilliseconds(stamp).ToUniversalTime();
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => stamp;
        public void Advance(TimeSpan elapsed) => stamp += (long)elapsed.TotalMilliseconds;
    }
    private sealed class WindowHandle(IntPtr handle) : IWin32Window { public IntPtr Handle => handle; }
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    private static bool TipVisible(HoverTip tip)
    {
        // Tooltips are owned native windows; EnumWindows can miss them. Check the
        // actual handle of this test's tooltip against the Windows visibility flag.
        var handle = (IntPtr)typeof(ToolTip).GetProperty("Handle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tip.Native)!;
        return IsWindowVisible(handle);
    }
    private static void PumpUntil(Func<bool> condition, int milliseconds = 6000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition() && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(15); }
        Application.DoEvents();
        if (!condition()) throw new InvalidOperationException("Refinement UI condition timed out");
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control c in parent.Controls) { yield return c; foreach (var nested in Descendants(c)) yield return nested; } }
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Refinements: " + why); }
        var clock = new Clock(); var schedule = new RefreshSchedule(clock); schedule.Reset();
        clock.Advance(TimeSpan.FromMinutes(59)); Check(!schedule.Due && schedule.Remaining == TimeSpan.FromMinutes(1), "Minute checks must not collect before one hour");
        schedule.Reset(); clock.Advance(TimeSpan.FromMinutes(59)); Check(!schedule.Due, "Manual reset starts a fresh complete hour");
        clock.Advance(TimeSpan.FromMinutes(1)); Check(schedule.Due, "The deadline becomes due at exactly one hour");
        schedule.Reset(); clock.Advance(TimeSpan.FromDays(2)); Check(schedule.Due && schedule.Remaining == TimeSpan.Zero, "A suspended app catches up once without a negative countdown");

        UsageEntry Entry(string day, string model, long input, long output) => new(day + model, "thread", null, "主会话",
            DateTimeOffset.Parse(day + "T12:00:00+08:00").ToUnixTimeMilliseconds(), model, @"D:\demo", input, input / 2, output, 20, "逐请求记录");
        var settings = new HistorySettings(); settings.Prices.Add(new("test-priced", 2, .5m, 4));
        var entries = new[] { Entry("2026-05-01", "test-priced", 1_000_000, 100), Entry("2026-10-15", "test-priced", 2_000_000, 200), Entry("2026-10-15", "unknown", 50, 10) };
        var days = HistoryQuery.Daily(entries, settings: settings);
        var original = UsageTimeline.Build(days, entries, 0, settings);
        var folded = UsageTimeline.Fold(original, true, new HashSet<string>());
        Check(original.Length == 168 && folded.Length == 3 && folded[1].FoldedDays == 166, "A generic 166-day gap occupies one display slot");
        Check(folded[0].Start.ToString("yyyy-MM-dd") == "2026-05-01" && folded[^1].Start.ToString("yyyy-MM-dd") == "2026-10-15", "Ordinary active dates remain separate; only the explicitly selected historical date is reassigned");
        Check(folded.Sum(b => b.Totals.Total) == 3_000_360 && folded.Sum(b => b.Cost.Usd) == 3.7512m, "Folding preserves independent token and currency expectations");
        Check(UsageTimeline.Fold(original, true, new HashSet<string> { folded[1].GapKey }).Length == original.Length, "Expanding restores all 166 original daily slots");
        var hourly = UsageTimeline.Build(days, entries, 3, settings);
        var foldedHourly = UsageTimeline.Fold(hourly, true, new HashSet<string>());
        Check(foldedHourly.Length == 17 && foldedHourly.Sum(b => b.Totals.Total) == 3_000_360, "Whole empty dates fold at hourly granularity, quiet hours on active dates stay intact");
        Check(hourly.Sum(b => b.Cost.Usd) == 3.7512m && hourly.Sum(b => b.Cost.Unpriced) == 1, "Hourly prices match hand-calculated daily prices and retain unknown coverage");

        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        Control.CheckForIllegalCrossThreadCalls = true;
        using (var trend = new UsageTrend { Size = new Size(1250, 300), BucketHours = 0, Cumulative = true, CumulativeCost = true })
        {
            trend.SetDays(days, entries, settings); trend.SetFolding(true, new HashSet<string>());
            Check(trend.DisplayedBuckets == 3 && trend.FoldedDates == 166 && trend.HoverText(1).Contains("点击展开"), "Chart projection actually uses folded slots with an expansion affordance");
            Check(trend.CumulativeTotals()[^1] == 3_000_360 && trend.CumulativeCosts()[^1] is { Usd: 3.7512m, Priced: 2, Unpriced: 1 }, "Both cumulative series preserve totals and unpriced requests");
            decimal fullScale = trend.ScaleMaxima().Distribution; trend.Series = UsageSeries.Output;
            Check(trend.ScaleMaxima().Distribution < fullScale / 100 && trend.CumulativeTotals()[^1] == 3_000_360, "Output focus magnifies its own honest scale without changing the cumulative total");
            using var bitmap = new Bitmap(trend.Width, trend.Height); trend.DrawToBitmap(bitmap, trend.ClientRectangle);
            int purple = 0, amber = 0;
            var plotBounds = trend.PlotRectangle;
            for (int x = (int)Math.Ceiling(plotBounds.Left); x < (int)Math.Floor(plotBounds.Right); x++)
            for (int y = (int)Math.Ceiling(plotBounds.Top); y < (int)Math.Floor(plotBounds.Bottom); y++)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.R is > 120 and < 155 && c.G is > 80 and < 115 && c.B > 165) purple++;
                if (c.R > 100 && c.G > 55 && c.G < c.R && c.B < 65) amber++;
            }
            Check(purple > 2000 && amber > 50, "Native bitmap contains legible purple output bars plus the amber API curve");
            Check(trend.AccessibleDescription!.Contains("未计价 1") && trend.HoverText(2).Split('\n').Length == 3, "Combined view keeps unknown coverage and concise hover");
            settings.Prices[0] = new("test-priced", 4, 1, 4);
            trend.SetDays(HistoryQuery.Daily(entries, settings: settings), entries, settings);
            Check(trend.CumulativeCosts()[^1].Usd == 7.5012m, "A local price edit recomputes history without a stale cost curve");
        }

        string area = Path.Combine(root, "artifacts/tests/refinements-" + Guid.NewGuid().ToString("N"));
        try { CheckAutomaticRefresh(area, context, Check); }
        finally { if (Directory.Exists(area)) Directory.Delete(area, recursive: true); }

        CheckNativeTooltips(Check);
        Console.WriteLine($"PASS: {checks} dashboard refinement assertions (folding, pricing, automatic chart refresh and native tooltip lifetime).");
    }

    private static void CheckAutomaticRefresh(string area, SynchronizationContext context, Action<bool, string> Check)
    {
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), folder = Path.Combine(home, "sessions"); Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "session.jsonl");
        var uiClock = new Clock();
        string at = uiClock.GetUtcNow().ToString("o");
        string Request(int id) => JsonSerializer.Serialize(new { timestamp = at, type = "token_usage_record", payload = new { thread_id = "hourly-refresh", response_id = "response-" + id, usage = new { input_tokens = 1000, cached_input_tokens = 800, output_tokens = 100, reasoning_output_tokens = 20 } } });
        File.WriteAllLines(file, [JsonSerializer.Serialize(new { timestamp = at, type = "session_meta", payload = new { id = "hourly-refresh", cwd = @"D:\demo", source = "vscode" } }), JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = "gpt-6.1-sol" } }), Request(1)]);
        string agHome = Path.Combine(area, "ag");
        using (var window = new UsageDashboard(home, data, clock: uiClock, antigravityHome: agHome))
        {
            void Settle() => PumpUntil(() => window.PendingStorePoll.IsCompleted && window.PendingPresentation.IsCompleted && window.PendingTrend.IsCompleted);
            void Tick()
            {
                SynchronizationContext.SetSynchronizationContext(context);
                var tick = window.RefreshTickAsync();
                PumpUntil(() => tick.IsCompleted);
                tick.GetAwaiter().GetResult();
                Settle();
            }
            window.Show(); PumpUntil(() => window.LoadedHistory);
            var controls = Descendants(window).ToArray(); var metrics = controls.OfType<MetricsStrip>().Single();
            var chart = controls.OfType<UsageTrend>().Single();
            var refresh = controls.OfType<Button>().Single(c => c.Text == "更新统计");
            Check(metrics.Totals.Requests == 1 && window.RefreshRemaining == TimeSpan.FromHours(1), "Opening performs exactly one scan then starts a one-hour deadline");
            File.AppendAllText(file, Request(2) + "\n"); uiClock.Advance(TimeSpan.FromMinutes(59));
            Tick();
            Check(metrics.Totals.Requests == 1, "Foreground timer checks do not import newly appended records before the hour");
            SynchronizationContext.SetSynchronizationContext(context);
            refresh.PerformClick(); PumpUntil(() => refresh.Enabled);
            Check(metrics.Totals.Requests == 2 && window.RefreshRemaining == TimeSpan.FromHours(1), "The actual manual button updates data and resets the one-hour countdown");
            Check(refresh.AccessibleDescription?.Contains("60:00") == true && window.StatisticsDescription().Contains("60:00"),
                "Statistics details and the refresh action expose a full-hour countdown as 60:00");
            File.AppendAllText(file, Request(3) + "\n"); uiClock.Advance(TimeSpan.FromHours(1));
            Tick();
            Check(metrics.Totals.Requests == 3 && chart.CumulativeTotals()[^1] == 3300 && window.RefreshRemaining == TimeSpan.FromHours(1),
                "The hourly scan updates the already-open overview chart and starts a new interval");

            var tools = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "工具筛选");
            tools.SelectedIndex = 1;
            controls.OfType<TabControl>().Single().SelectedIndex = 2;
            Settle();
            const string addedModel = "gpt-6.2-astra";
            bool ModelBarVisible()
            {
                using var image = new Bitmap(chart.Width, chart.Height);
                chart.DrawToBitmap(image, chart.ClientRectangle);
                var plot = chart.PlotRectangle;
                var x = (int)(plot.Right - plot.Width / (2 * chart.DisplayedBuckets));
                var color = ModelPalette.For(addedModel).ToArgb();
                for (int y = (int)plot.Top + 1; y < (int)plot.Bottom; y++)
                    if (image.GetPixel(x, y).ToArgb() == color) return true;
                return false;
            }
            Check(!ModelBarVisible(), "The previously rendered stack has no bar for the second model");
            string modelContext = JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = addedModel } });
            File.AppendAllText(file, modelContext + "\n" + Request(4) + "\n");
            HistoryCollector.Collect(home, data, antigravityHome: agHome);
            string speedLog = Path.Combine(home, "logs_2.sqlite");
            FastTierIntegrationTests.WriteFastTag(speedLog, Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
            using var fixtureDb = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(data, "usage.sqlite"), Pooling = false }.ToString());
            fixtureDb.Open();
            using var fixtureSql = fixtureDb.CreateCommand();
            fixtureSql.CommandText = "CREATE TRIGGER reject_speed_write BEFORE INSERT ON turn_speed_evidence BEGIN SELECT RAISE(ABORT,'fixture'); END;";
            fixtureSql.ExecuteNonQuery();
            uiClock.Advance(TimeSpan.FromMinutes(1)); Tick();
            PumpUntil(() => ModelBarVisible());
            Check(metrics.Totals.Requests == 4 && chart.AlignedModels.Single(m => m.Name == addedModel).Buckets.Sum(b => b.Total) == 1100
                && window.RefreshRemaining == TimeSpan.FromMinutes(59), "An independent collection updates the open stack, legend and totals even while optional speed writes fail");
            fixtureSql.CommandText = "DROP TRIGGER reject_speed_write";
            fixtureSql.ExecuteNonQuery();
            File.Delete(speedLog);
            var settledSeries = chart.AlignedModels;
            var settledSpans = chart.RenderedSpans;
            uiClock.Advance(TimeSpan.FromMinutes(1)); Tick();
            Check(ReferenceEquals(settledSeries, chart.AlignedModels) && ReferenceEquals(settledSpans, chart.RenderedSpans),
                "A minute poll with the same committed revision keeps the rendered chart");

            controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "模型图表").SelectedIndex = 2;
            var grid = controls.OfType<DataGridView>().Single(g => g.Columns[0].HeaderText.StartsWith("模型", StringComparison.Ordinal));
            grid.CurrentCell = grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[0].Value, "gpt-6.1-sol")).Cells[0];
            Settle();
            window.Hide();
            File.AppendAllText(file, Request(5) + "\n");
            HistoryCollector.Collect(home, data, antigravityHome: agHome);
            uiClock.Advance(TimeSpan.FromMinutes(1)); Tick();
            window.Show(); Application.DoEvents();
            Check(tools.SelectedIndex == 1 && Equals(grid.CurrentRow?.Cells[0].Value, "gpt-6.1-sol")
                && chart.CumulativeTotals()[^1] == 3300 && metrics.Totals.Requests == 5,
                "A tray refresh preserves the tool and selected single model when another model gains a request");
            window.Close(); Application.DoEvents();
        }
    }

    private static void CheckNativeTooltips(Action<bool, string> Check)
    {
        using (var owner = new Form())
        using (var other = new Form())
        using (var hover = new HoverTip())
        {
            owner.Text = "Tooltip lifetime fixture"; owner.StartPosition = FormStartPosition.Manual; owner.Location = new Point(50, 50);
            var target = new ComboBox { Width = 200 }; target.Items.Add("item"); target.SelectedIndex = 0; owner.Controls.Add(target);
            owner.Show(); owner.Activate(); Application.DoEvents(); hover.SetToolTip(target, "bounded tooltip");
            // Explicit IWin32Window hosting lets this native-popup fixture run on a
            // background desktop without depending on global foreground permission.
            // Production tips continue to use normal Control hover, ShowAlways=false.
            hover.Native.ShowAlways = true;
            SendMessage(owner.Handle, 0x0006, (IntPtr)1, IntPtr.Zero);
            var host = new WindowHandle(target.Handle);
            Point savedCursor = Cursor.Position;
            try
            {
            Cursor.Position = target.PointToScreen(new Point(25, 10)); Application.DoEvents();
            hover.Native.Show("bounded tooltip", host, 5, 25, 15000);
            Application.DoEvents();
            Check(TipVisible(hover), "Native tooltip is genuinely visible before dismissal checks");
            other.Show(); SendMessage(owner.Handle, 0x0006, IntPtr.Zero, other.Handle); PumpUntil(() => !TipVisible(hover));
            Check(!hover.Native.Active, "Switching to another window dismisses and disables the original tooltip");
            other.Close(); SendMessage(owner.Handle, 0x0006, (IntPtr)1, IntPtr.Zero); Application.DoEvents();
            hover.Native.Show("dropdown tooltip", host, 5, 25, 15000); Application.DoEvents();
            Check(TipVisible(hover), "Dropdown check starts with a visible popup");
            target.DroppedDown = true; PumpUntil(() => !TipVisible(hover)); target.DroppedDown = false;
            Check(!TipVisible(hover), "Opening the native dropdown removes its hover popup");
            hover.Native.Show("timeout tooltip", host, 5, 25, 15000); Application.DoEvents();
            Check(TipVisible(hover), "Watchdog check starts with a visible popup");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            PumpUntil(() => !TipVisible(hover), 5000);
            Check(!TipVisible(hover) && watch.Elapsed.TotalSeconds >= 3, "Watchdog removes a genuinely retained popup after 3.5 seconds, ahead of its native 15-second duration");
            }
            finally { Cursor.Position = savedCursor; }
            owner.Close(); Application.DoEvents();
        }
    }
}
