using System.Text.Json;
using System.Runtime.InteropServices;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class DashboardTests
{
    [DllImport("user32.dll")] private static extern nint SendMessage(nint handle, uint message, nint wParam, nint lParam);
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-10-19T23:59:00+08:00");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static void Settle(UsageDashboard window)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!window.PendingPresentation.IsCompleted || !window.PendingTrend.IsCompleted)
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Dashboard query did not settle.");
            Application.DoEvents();
            Thread.Sleep(10);
        }
        window.PendingPresentation.GetAwaiter().GetResult();
        window.PendingTrend.GetAwaiter().GetResult();
    }

    public static void Run(string root) => RunOnDesktop(() => RunChecks(root));

    internal static void RunOnDesktop(Action checks)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        Control.CheckForIllegalCrossThreadCalls = true;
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

    private static void RunChecks(string root)
    {
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Dashboard: " + why); }
        string area = Path.Combine(root, "artifacts/tests/dashboard-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), folder = Path.Combine(home, "sessions"); Directory.CreateDirectory(folder);
        try
        {
        const string timestamp = "2026-10-19T04:00:00Z";
        foreach (var (id, parent, modelName, count) in new[] { ("parent", (string?)null, "model-a", 2), ("child", "parent", "model-b", 1) })
        {
            var lines = new List<string> { JsonSerializer.Serialize(new { timestamp, type = "session_meta", payload = new
            { id, cwd = @"D:\demo", account_scoped = true, creator_account_id = "synthetic-account", source = parent is null ? (object)"vscode" : new { subagent = new { thread_spawn = new { parent_thread_id = parent } } } } }),
                JsonSerializer.Serialize(new { timestamp, type = "turn_context", payload = new { model = modelName, turn_id = id + "-turn" } }) };
            lines.Add(JsonSerializer.Serialize(new { timestamp, type = "event_msg", payload = new
                { type = "token_count", rate_limits = new { limit_id = "codex", primary = new { used_percent = 42, window_minutes = 10080 },
                    credits = new { balance = "17.25", unlimited = false } } } }));
            for (int i = 0; i < count; i++) lines.Add(JsonSerializer.Serialize(new { timestamp, type = "token_usage_record", payload = new
            { response_id = id + i, thread_id = id, usage = new { input_tokens = 1000, cached_input_tokens = 500, output_tokens = 100, reasoning_output_tokens = 20 } } }));
            File.WriteAllLines(Path.Combine(folder, id + ".jsonl"), lines);
        }
        using (var store = new UsageStore(data))
        {
            var sampleAt = DateTimeOffset.Parse(timestamp);
            var quotaStart = DateTimeOffset.Parse("2026-04-19T00:00:00+08:00");
            string accountKey = UsageEntry.Hash($"codex-credits:{"synthetic-account".Length}:synthetic-account:");
            store.AppendQuotaObservations([new("Codex", accountKey, "codex", 10080, 47, quotaStart.AddMinutes(1), null),
                new("Codex", accountKey, "codex", 300, 37, quotaStart, null),
                new("Codex", accountKey, "model_pool", 300, 93, sampleAt, null),
                new("Codex", accountKey, "model_pool", 10080, 62, sampleAt, sampleAt.AddDays(2)),
                new("Codex", accountKey, "expired_pool", 10080, 28, sampleAt, sampleAt.AddHours(1)),
                new("Antigravity", "", "Gemini", 300, 93, sampleAt, null)]);
            store.ApplySpeedEvidence([new("parent", "parent-turn", RequestedSpeed.Fast)]);
            store.AppendRealtime([new RealtimeUsage("live-parent", "parent", DateTimeOffset.Parse(timestamp).ToUnixTimeMilliseconds(),
                "model-a", 1000, 500, 100, 20, "api") { ResponseId = "parent0" }]);
        }
        var clock = new Clock();
        using var window = new UsageDashboard(home, data, clock: clock);
        window.Show(); var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
        Check(window.LoadedHistory, "Initial indexing finishes while UI pumps");
        window.OpenDailyDetails();
        Settle(window);
        var controls = Descendants(window).ToArray();
        var refreshButton = controls.OfType<FluentButton>().Single(c => c.AccessibleName == "更新统计");
        using (var g = refreshButton.CreateGraphics())
        {
            int labelWidth = TextRenderer.MeasureText(g, "更新统计 59:59", refreshButton.Font, Size.Empty, TextFormatFlags.SingleLine).Width;
            int occupied = Math.Max(12, refreshButton.LogicalToDeviceUnits(14)) + Math.Clamp(refreshButton.LogicalToDeviceUnits(16), 14, 28) + 18;
            Check(refreshButton.ClientSize.Width >= labelWidth + occupied, "Refresh button fits the complete countdown beside its icon");
        }
        var granularity = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "时间粒度");
        using (var g = granularity.CreateGraphics())
            Check(granularity.Items.Cast<string>().All(label => TextRenderer.MeasureText(g, label, granularity.Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width <= granularity.ClientSize.Width - 39),
                "Every time granularity fits the closed picker alongside its dropdown arrow");
        controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
        Settle(window);
        var metrics = controls.OfType<MetricsStrip>().Single(); Check(metrics.Totals.Requests == 3 && metrics.Totals.Total == 3300, "Initial numeric summary");
        Check(window.StatisticsDescription().Contains("已识别 2 / 3 次 Codex 请求"), "Statistics details report only evidenced request tiers");
        string? detailsText = null;
        using (var closer = new System.Windows.Forms.Timer { Interval = 20 })
        {
            var quotaWait = new System.Diagnostics.Stopwatch();
            closer.Tick += (_, _) =>
            {
                if (Application.OpenForms.OfType<StatisticsDetailsDialog>().FirstOrDefault() is not { } dialog) return;
                var pages = Descendants(dialog).OfType<ChoiceSegments>().Single(c => c.AccessibleName == "统计详情分页");
                var body = Descendants(dialog).OfType<TextBox>().Single();
                if (!quotaWait.IsRunning)
                {
                    detailsText = body.Text;
                    pages.SelectedIndex = 1;
                    quotaWait.Start();
                }
                if (!Descendants(dialog).OfType<QuotaTrendView>().Any() && quotaWait.Elapsed < TimeSpan.FromSeconds(5)) return;
                try
                {
                    var grid = Descendants(dialog).OfType<DataGridView>().Single(c => c.AccessibleName == "额度摘要");
                    var chart = Descendants(dialog).OfType<QuotaTrendChart>().Single();
                    var windowKind = Descendants(dialog).OfType<ChoiceSegments>().Single(c => c.AccessibleName == "额度窗口");
                    var period = Descendants(dialog).OfType<ChoiceSegments>().Single(c => c.AccessibleName == "额度趋势范围");
                    Check(chart.Visible && !body.Visible && grid.Rows.Count == 3 && Equals(grid.Rows[0].Cells[2].Value, "58%")
                        && Equals(grid.Rows[1].Cells[2].Value, "待刷新"), "Quota overview separates account credits, live quota, and expired readings");
                    Check(chart.AccessibleDescription?.Contains("58%") == true && period.SelectedIndex == 1,
                        "Weekly chart uses the selected pool and opens with seven days");
                    var bounds = chart.Bounds;
                    grid.CurrentCell = grid.Rows[2].Cells[0];
                    Check(chart.AccessibleDescription?.Contains("62%") == true, "Selecting second Codex pool replaces the chart data");
                    windowKind.SelectedIndex = 1;
                    Check(period.SelectedIndex == 0 && chart.AccessibleDescription?.Contains("93%") == true,
                        "Five-hour chart opens with 24 hours for the selected Codex pool");
                    period.SelectedIndex = 2;
                    Check(chart.Bounds == bounds && chart.AccessibleDescription?.Contains("30 天") == true,
                        "Changing window and time horizon preserves chart geometry");
                    var fresh = QuotaTrendData.Empty(clock.Now);
                    var sample = new QuotaTrendPoint(clock.Now, 89, null, null, true);
                    var extraPool = new QuotaPoolTrend("Codex", "model_pool", "Codex · model_pool", new QuotaWindowTrend(sample, [sample]), QuotaWindowTrend.Empty);
                    var pools = new[] { fresh.Pools[0], extraPool };
                    Descendants(dialog).OfType<QuotaTrendView>().Single().UpdateSnapshot(fresh with { Pools = pools }, null);
                    Check(grid.CurrentRow?.Index == 1 && Equals(grid.Rows[1].Cells[1].Value, "89%")
                        && windowKind.SelectedIndex == 1 && period.SelectedIndex == 2 && chart.AccessibleDescription?.Contains("89%") == true,
                        "Refreshing quota records advances the live chart and retains its pool, window, and range");
                    dialog.Size = dialog.MinimumSize;
                    Check(chart.Width >= chart.LogicalToDeviceUnits(400) &&
                        chart.Height >= chart.Font.Height * 3 + chart.LogicalToDeviceUnits(70) &&
                        grid.Rows.Cast<DataGridViewRow>().All(row => row.Height >= grid.DefaultCellStyle.Font!.Height + 2),
                        "The smallest quota dialog keeps its rows, axes, and trend visible at the current DPI");
                    pages.SelectedIndex = 0;
                    Check(body.Visible && !chart.Visible && body.Text == detailsText, "Returning to collection details restores the original text");
                }
                finally { dialog.Close(); }
            };
            closer.Start();
            controls.OfType<Button>().Single(c => c.AccessibleName == "统计详情").PerformClick();
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (detailsText is null && wait.Elapsed < TimeSpan.FromSeconds(5)) { Application.DoEvents(); Thread.Sleep(5); }
        }
        Check(detailsText is not null && detailsText.Contains("17.25") && detailsText.Contains("API Key　1 次")
            && detailsText.Contains("渠道未知　2 次"), "The details dialog shows account credits and reconciled request channels separately");
        Check(metrics.AccessibleDescription?.Contains("3,300") == true, "Expose numeric summary to accessibility clients");
        Check(metrics.AccessibleDescription?.Contains("未计价 3") == true, "Unknown model coverage is exposed with the summary");
        var dailyTab = controls.OfType<TabControl>().Single().TabPages[0];
        var dailyGrid = dailyTab.Controls.OfType<DataGridView>().Single();
        Check(controls.OfType<DataGridView>().All(grid => !grid.AllowUserToResizeRows && !grid.AllowUserToResizeColumns),
            "Dashboard table row heights and column dividers cannot be dragged");
        var columnDetail = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示表格详细列");
        Check(dailyGrid.Columns.GetColumnCount(DataGridViewElementStates.Visible) == 6 && dailyGrid.Columns[9].Visible,
            "Overview shows six essential columns including cache hit rate by default");
        columnDetail.Checked = true;
        Check(dailyGrid.Columns.GetColumnCount(DataGridViewElementStates.Visible) == 10, "The table disclosure restores every daily column");
        columnDetail.Checked = false;
        Check(dailyGrid.Rows[0].Cells[3].FormattedValue?.ToString() == "未计价", "Unknown-only day does not show zero dollars");
        Check(dailyGrid.Rows[0].Cells[9].FormattedValue?.ToString() == "50.00%", "Daily cache rate is formatted as a percentage");
        dailyGrid.Rows[0].Cells[2].Value = 4517482m;
        Check(dailyGrid.Rows[0].Cells[2].FormattedValue?.ToString() == "451.75 万" && dailyGrid.Rows[0].Cells[2].ToolTipText == "451.75 万 Token\n精确：4,517,482", "Compact cell hover leads with Wan and retains the exact integer on a secondary line");
        var exact = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示精确数字"); exact.Checked = true;
        dailyGrid.Rows[0].Cells[2].Value = 4517482m;
        Check(dailyGrid.Rows[0].Cells[2].FormattedValue?.ToString() == "4,517,482", "Exact-number toggle changes presentation");
        exact.Checked = false;
        var model = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "模型");
        model.SelectedIndex = 1; Settle(window); Check(metrics.Totals.Requests == 2, "Model filter works");
        Check(window.StatisticsDescription().Contains("已识别 2 / 2 次 Codex 请求"), "Speed statistics follow the applied model filter");
        Check(window.StatisticsDescription().Contains("渠道未知　1 次"), "Channel counts follow the applied model filter");
        CheckQuotaNavigation(window, model, data, clock.Now, Check);
        window.OpenDailyDetails();
        model.SelectedIndex = 0;
        var agents = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会话类别");
        agents.SelectedItem = agents.Items.Cast<object>().Single(x => x.ToString() == "子智能体"); Settle(window);
        Check(metrics.Totals.Requests == 1, "Subagent filter works"); agents.SelectedIndex = 0;
        var tabs = controls.OfType<TabControl>().Single(); tabs.SelectedIndex = 3; Settle(window);
        var grid = tabs.SelectedTab!.Controls.OfType<Panel>().Single().Controls.OfType<DataGridView>().Single();
        var sessionRows = grid.Rows.Cast<DataGridViewRow>().ToArray();
        var parentRow = sessionRows.FirstOrDefault(row => row.Tag is CodexTokenMonitor.History.SessionUsage s && s.Id == "parent");
        var status = typeof(UsageDashboard).GetField("statusDetail", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Check(sessionRows.Length == 2 && parentRow is not null && Convert.ToDecimal(parentRow.Cells[3].Value) == 3300,
            $"Parent tree shows own plus subtree totals ({metrics.Totals.Requests} requests, {sessionRows.Length} rows, parent total {parentRow?.Cells[3].Value}, status {status?.GetValue(window)})");
        controls.OfType<Button>().Single(b => b.Text == "收起子任务").PerformClick(); Check(grid.Rows.Count == 1, "Collapse children");
        controls.OfType<Button>().Single(b => b.Text == "展开全部").PerformClick(); Check(grid.Rows.Count == 2, "Expand children");
        grid.CurrentCell = grid.Rows[1].Cells[0]; exact.Checked = true;
        Check(grid.CurrentRow?.Tag is CodexTokenMonitor.History.SessionUsage current && current.Id == "child", "Numeric format change preserves the selected child session");
        exact.Checked = false;
        controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "起始日期").Value = new DateTime(2026, 10, 20);
        controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "结束日期").Value = new DateTime(2026, 10, 19);
        exact.Checked = true;
        Check(controls.OfType<Label>().Any(l => l.Text == "起始日期应早于或等于结束日期。"), "Numeric format change preserves invalid-date feedback");
        exact.Checked = false; controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
        window.Size = new Size(1060, 720); Application.DoEvents();
        Check(exact.Visible, "Precision toggle remains available while the compact window hides its chart controls");
        var clippedFilters = controls.OfType<ComboBox>().Where(c => c.Visible && !c.Parent!.ClientRectangle.Contains(c.Bounds)).ToArray();
        Check(clippedFilters.Length == 0, "Visible filters fit at minimum width: " +
            string.Join(", ", clippedFilters.Select(c => $"{c.AccessibleName} {c.Bounds} in {c.Parent!.ClientRectangle}")));
        int threeRowsWithHeader = grid.ColumnHeadersHeight + 3 * grid.RowTemplate.Height;
        if (grid.Height < threeRowsWithHeader)
            Console.WriteLine("Layout diagnostic: " + string.Join(" | ", Descendants(window).OfType<TableLayoutPanel>().Select(p => $"{p.Size}: {string.Join(',', p.GetRowHeights())}")));
        Check(metrics.Width > 730 && grid.Height >= threeRowsWithHeader, $"Navigation and metrics fit with three detail rows (metrics {metrics.Width}, grid {grid.Height}, required {threeRowsWithHeader})");
        string screenshot = Path.Combine(root, "artifacts/verification/dashboard-minimum.png"); Directory.CreateDirectory(Path.GetDirectoryName(screenshot)!);
        using (var bitmap = new Bitmap(window.Width, window.Height)) { window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(screenshot); }
        window.Size = new Size(1920, 1080); Application.DoEvents();
        controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "起始日期").Value = new DateTime(2026, 10, 19);
        controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "结束日期").Value = new DateTime(2026, 10, 19);
        tabs.SelectedIndex = 2; Application.DoEvents();
        controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "模型图表").SelectedItem = "单个模型";
        Settle(window);
        var wideGrid = tabs.SelectedTab!.Controls.OfType<DataGridView>().Single();
        Check(wideGrid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible) >= wideGrid.ClientSize.Width - 24, "Maximized-width model table fills the available width");
        exact.Checked = true; columnDetail.Checked = true; Application.DoEvents();
        foreach (var page in tabs.TabPages.Cast<TabPage>())
        {
            tabs.SelectedTab = page; Settle(window);
            var expandedGrid = Descendants(page).OfType<DataGridView>().Single();
            if (page == tabs.TabPages[1])
            {
                var sample = expandedGrid.Rows[0].Cells[1];
                object? previous = sample.Value;
                sample.Value = 2_392_787_036m;
                Console.WriteLine($"Project 10-digit native width={sample.PreferredSize.Width}, font={sample.InheritedStyle.Font}, padding={sample.InheritedStyle.Padding}");
                sample.Value = previous;
            }
            int minWithScrollbar = expandedGrid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.MinimumWidth)
                + SystemInformation.VerticalScrollBarWidth;
            Check(expandedGrid.Controls.OfType<HScrollBar>().All(bar => !bar.Visible) &&
                expandedGrid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible) <= expandedGrid.ClientSize.Width &&
                minWithScrollbar <= expandedGrid.ClientSize.Width,
                $"Every detail column fits the wide {page.Text} table without a horizontal scrollbar " +
                $"({expandedGrid.ClientSize.Width}px, DPI {expandedGrid.DeviceDpi}; " +
                string.Join(", ", expandedGrid.Columns.Cast<DataGridViewColumn>().Select(c => $"{c.HeaderText}={c.Width}/{c.MinimumWidth}")) + ")");
            Console.WriteLine($"Wide detail {page.Text}: {expandedGrid.ClientSize.Width}px available, {minWithScrollbar}px minimum including vertical scroll, DPI {expandedGrid.DeviceDpi}");
        }
        tabs.SelectedIndex = 2; Settle(window);
        Check(wideGrid.Columns[0].Width < wideGrid.ClientSize.Width / 3,
            "The model name column leaves at least two thirds of the detailed table for the metrics");
        foreach (int i in new[] { 1, 4, 5, 6, 7 })
        {
            var cell = wideGrid.Rows[0].Cells[i];
            object? original = cell.Value;
            cell.Value = 2_392_787_036m;
            Check(cell.FormattedValue?.ToString() == "2,392,787,036" && cell.PreferredSize.Width <= wideGrid.Columns[i].Width,
                $"Wide exact-mode {wideGrid.Columns[i].HeaderText} fits all digits and separators");
            cell.Value = original;
        }
        exact.Checked = false; columnDetail.Checked = false; Settle(window);
        var trend = controls.OfType<UsageTrend>().Single();
        Check(trend.HoverText(12).Contains("2,200") && trend.HoverText(0).Contains("分时 0"), "Single-day chart uses the actual Beijing-hour distribution and compact tooltips");
        controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token").Checked = true;
        Check(trend.Cumulative && trend.CumulativeTotals().Last() == 2200 && trend.Scope.Contains("model-a"), "Model cumulative chart follows the selected model row");
        tabs.SelectedIndex = 1;
        controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "项目图表").SelectedItem = "单个项目";
        Settle(window);
        Check(trend.CumulativeTotals().Last() == 3300 && trend.Scope.StartsWith("项目"), "Project cumulative chart uses only its project");
        tabs.SelectedIndex = 3; Application.DoEvents(); grid.CurrentCell = grid.Rows[0].Cells[0]; Settle(window);
        Check(trend.CumulativeTotals().Last() == 3300, "Parent cumulative chart includes selected descendants by default");
        controls.OfType<CheckBox>().Single(c => c.Text == "含子任务").Checked = false;
        Settle(window);
        Check(trend.CumulativeTotals().Last() == 2200, "Own-session cumulative chart excludes descendants when requested");
        tabs.SelectedIndex = 0; Settle(window);
        Check(trend.CumulativeTotals().Last() == 3300, "Daily cumulative chart restores the entire current filter");
        controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "近 3 天";
        var today = clock.Now.Date;
        Check(controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "起始日期").Value.Date == today.AddDays(-2)
            && controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "结束日期").Value.Date == today, "Three-day preset includes today and the preceding two Beijing dates");
        var dateChoice = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
        dateChoice.SelectedItem = "今天"; Settle(window);
        Check(metrics.Totals.Requests == 3, "Today includes the fixture before Beijing midnight");
        clock.Now = clock.Now.AddMinutes(2);
        window.RefreshTickAsync().GetAwaiter().GetResult(); Settle(window);
        Check(metrics.Totals.Requests == 0 && controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "结束日期").Value.Date == today.AddDays(1),
            "A visible preset advances at Beijing midnight");
        using (var bitmap = new Bitmap(window.Width, window.Height)) { window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(Path.Combine(root, "artifacts/verification/dashboard-wide-single-v0.4.png")); }
        controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
        Settle(window);
        controls.OfType<Button>().Single(b => b.Text == "速度小窗").PerformClick(); Application.DoEvents();
        using (var mini = Application.OpenForms.OfType<SpeedWindow>().Single())
        {
            Check(mini.Owner is null, "Dashboard opens the speed widget without minimize-coupled ownership");
            window.WindowState = FormWindowState.Minimized; Application.DoEvents();
            Check(mini.Visible && mini.WindowState != FormWindowState.Minimized, "Speed widget stays visible when the dashboard is minimized");
            window.WindowState = FormWindowState.Normal; mini.Close(); Application.DoEvents(); window.Activate();
        }
        string absent = Path.GetFullPath(home + "-temporarily-missing");
        string boundary = Path.GetFullPath(Path.Combine(root, "artifacts/tests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(home).StartsWith(boundary, StringComparison.OrdinalIgnoreCase) || !absent.StartsWith(boundary, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Synthetic move target escaped test workspace.");
        Directory.Move(home, absent);
        var refresh = controls.OfType<Button>().Single(b => b.Text == "更新统计");
        refresh.PerformClick();
        deadline = DateTime.UtcNow.AddSeconds(8);
        while (!refresh.Enabled && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
        bool visibleFailure = controls.OfType<Button>().Any(b => b.AccessibleName == "统计详情" && b.Visible && b.Text.Contains("提示")
            && b.AccessibleDescription?.Contains("更新未完成") == true && b.AccessibleDescription.Contains("上次更新"));
        if (!visibleFailure) Console.WriteLine("Failure-state diagnostic: " + string.Join(" | ", controls.OfType<Label>().Select(l => l.Text)));
        Check(visibleFailure, "Refresh failure and saved timestamp remain visible");
        Check(metrics.Totals.Requests == 3, "Failed refresh preserves saved totals");
        var prices = new CodexTokenMonitor.History.HistorySettings();
        string customModel = "local-" + new string('x', 100);
        using (var dialog = new PricesDialog(["model-a", customModel], prices))
        {
            dialog.Show(); Application.DoEvents();
            using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
            { dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size)); bitmap.Save(Path.Combine(root, "artifacts/verification/prices-v0.4.png")); }
            var parts = Descendants(dialog).ToArray(); var priceGrid = parts.OfType<DataGridView>().Single();
            var row = priceGrid.Rows.Cast<DataGridViewRow>().Single(r => r.Cells[0].Value?.ToString() == customModel);
            dialog.Size = new Size(850, 480); Application.DoEvents();
            var note = parts.OfType<Label>().Single(l => l.Text.StartsWith("单位：USD"));
            Check(note.Height >= note.GetPreferredSize(new Size(note.Width, 0)).Height && note.Parent!.ClientRectangle.Contains(note.Bounds), "Pricing instructions wrap completely at minimum width");
            row.Cells[1].Value = "invalid"; row.Cells[2].Value = ".2"; row.Cells[3].Value = "10";
            parts.OfType<Button>().Single(b => b.Text == "保存单价").PerformClick();
            Check(prices.Prices.Count == 0 && dialog.DialogResult != DialogResult.OK, "Reject invalid prices before changing saved state");
            Check(priceGrid.CurrentCell == row.Cells[1] && priceGrid.IsCurrentCellInEditMode && priceGrid.ContainsFocus && row.Cells[1].ErrorText.Length > 0, "Invalid price moves keyboard focus to the first erroneous cell");
            var message = parts.OfType<Label>().Single(l => l.AccessibleName == "单价输入提示");
            Application.DoEvents();
            Check(message.Parent!.ClientRectangle.Contains(message.Bounds) && message.Height >= message.GetPreferredSize(new Size(message.Width, 0)).Height && priceGrid.Height > 100, "Long model validation message remains readable beside a usable grid");
            using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
            { dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size)); bitmap.Save(Path.Combine(root, "artifacts/verification/prices-minimum-v0.4.png")); }
            ((TextBox)priceGrid.EditingControl!).Text = "1000001";
            parts.OfType<Button>().Single(b => b.Text == "保存单价").PerformClick();
            Check(prices.Prices.Count == 0 && dialog.DialogResult != DialogResult.OK, "Reject rates above the documented upper bound");
            ((TextBox)priceGrid.EditingControl!).Text = "2"; parts.OfType<Button>().Single(b => b.Text == "保存单价").PerformClick();
            Check(dialog.DialogResult == DialogResult.OK && prices.Prices.Single().Model == customModel, "Save corrected local price through the actual cell editor");
            dialog.Close();
        }
        prices.Prices.Add(new("gpt-6.1-sol", 3m, 1m, 11m));
        using (var dialog = new PricesDialog([], prices))
        {
            dialog.Show(); Application.DoEvents();
            var parts = Descendants(dialog).ToArray();
            parts.OfType<CheckBox>().Single(c => c.AccessibleName == "自动审查参考估算").Checked = false;
            var row = parts.OfType<DataGridView>().Single().Rows.Cast<DataGridViewRow>().Single(r => r.Cells[0].Value?.ToString() == "gpt-6.1-sol");
            for (int i = 1; i <= 3; i++) row.Cells[i].Value = "";
            parts.OfType<Button>().Single(b => b.Text == "保存单价").PerformClick();
            Check(dialog.DialogResult == DialogResult.OK && CodexTokenMonitor.History.ApiPricing.Find("gpt-6.1-sol", prices)?.Input == 2m
                && prices.Prices.Single().Model == customModel, "Clearing all three rates restores the built-in price and preserves other overrides");
            Check(!prices.UseReviewReference, "Pricing dialog saves the review-reference opt-out");
        }
        tabs.SelectedIndex = 0; window.Close(); Application.DoEvents();

        // P2 regression: switching Overview -> Sessions -> Overview syncs cached table meta title & count while keeping row cache.
        string tabArea = Path.Combine(area, "cached-tab-meta");
        string tabHome = Path.Combine(tabArea, "home"), tabData = Path.Combine(tabArea, "data");
        Directory.CreateDirectory(Path.Combine(tabHome, "sessions"));
        long AtDay(int d, int h) => new DateTimeOffset(2026, 10, d, h, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        CodexTokenMonitor.History.UsageEntry[] tabEntries =
        [
            new("e1", "sess-1", null, "主会话", AtDay(17, 10), "gpt-6.1-sol", @"D:\demo\a", 1000, 200, 100, 20, "synthetic"),
            new("e2", "sess-2", null, "主会话", AtDay(17, 11), "gpt-6.1-sol", @"D:\demo\a", 1000, 200, 100, 20, "synthetic"),
            new("e3", "sess-3", null, "主会话", AtDay(18, 10), "gpt-6.1-sol", @"D:\demo\b", 1000, 200, 100, 20, "synthetic"),
            new("e4", "sess-4", null, "主会话", AtDay(18, 12), "gpt-6.1-sol", @"D:\demo\b", 1000, 200, 100, 20, "synthetic"),
            new("e5", "sess-5", null, "主会话", AtDay(19, 10), "gpt-6.1-sol", @"D:\demo\c", 1000, 200, 100, 20, "synthetic"),
            new("e6", "sess-6", null, "主会话", AtDay(19, 14), "gpt-6.1-sol", @"D:\demo\c", 1000, 200, 100, 20, "synthetic")
        ];
        using (var tabStore = new CodexTokenMonitor.History.UsageStore(tabData))
            tabStore.ReplaceFile("tab-meta.jsonl", "synthetic", new(tabEntries, new()));
        var tabClock = new Clock();
        using (var tabWindow = new UsageDashboard(tabHome, tabData, clock: tabClock))
        {
            tabWindow.Show();
            var tabDeadline = DateTime.UtcNow.AddSeconds(15);
            while (!tabWindow.LoadedHistory && DateTime.UtcNow < tabDeadline) { Application.DoEvents(); Thread.Sleep(20); }
            Check(tabWindow.LoadedHistory, "Cached-tab test dashboard loaded");
            tabWindow.OpenDailyDetails();
            var tc = Descendants(tabWindow).ToArray();
            tc.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
            Settle(tabWindow);

            var dirtyTabs = (bool[])typeof(UsageDashboard).GetField("dirtyTabs", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tabWindow)!;
            var tabCtrl = tc.OfType<TabControl>().Single();
            var tabDailyGrid = tabCtrl.TabPages[0].Controls.OfType<DataGridView>().Single();
            var tabSessionGrid = tabCtrl.TabPages[3].Controls.OfType<Panel>().Single().Controls.OfType<DataGridView>().Single();

            // Step 1: Overview (3 days, 3 active days)
            string? titleInitial = tabDailyGrid.AccessibleDescription;
            var cachedDailyRow0 = tabDailyGrid.Rows[0];
            Check(tabDailyGrid.Rows.Count == 3 && titleInitial == "每日明细 · 3 天" &&
                !tc.OfType<Label>().Any(label => label.Visible && label.Text.StartsWith("每日明细") && label.Text != "每日明细"),
                $"Overview retains the daily count for accessibility without a caption row (rows={tabDailyGrid.Rows.Count}, description='{titleInitial}')");

            // Step 2: Switch to Sessions (6 sessions)
            tabCtrl.SelectedIndex = 3; Settle(tabWindow);
            string? titleSessions = tabSessionGrid.AccessibleDescription;
            Check(tabSessionGrid.Rows.Count == 6 && titleSessions == "会话明细 · 6 个会话",
                $"Sessions tab shows 6 sessions and matching title (rows={tabSessionGrid.Rows.Count}, title='{titleSessions}')");
            Check(!dirtyTabs[0], "Overview tab remains cached while viewing Sessions");

            // Step 3: Return to cached Overview
            tabCtrl.SelectedIndex = 0; Settle(tabWindow);
            string? titleReturned = tabDailyGrid.AccessibleDescription;
            Check(ReferenceEquals(tabDailyGrid.Rows[0], cachedDailyRow0), "Returning to Overview preserves existing row cache");
            Check(tabDailyGrid.Rows.Count == 3 && titleReturned == "每日明细 · 3 天",
                $"Returning to cached Overview syncs table title & count (rows={tabDailyGrid.Rows.Count}, title='{titleReturned}')");
            Console.WriteLine($"P2 cached-tab meta verified: initial='{titleInitial}' -> sessions='{titleSessions}' -> returned='{titleReturned}'");

            tabWindow.Close();
            Application.DoEvents();
        }

        Console.WriteLine($"PASS: {checks} dashboard assertions (indexing, filtering, tree controls, minimum layout, cached-tab meta).");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(area)) { try { Directory.Delete(area, true); } catch { } }
        }
    }
    private static void CheckQuotaNavigation(UsageDashboard window, ComboBox model, string data, DateTimeOffset now, Action<bool, string> check)
    {
        var controls = Descendants(window).ToArray();
        var rail = controls.OfType<RailNavigationPanel>().Single();
        FluentButton Navigate(string name) => rail.Controls.OfType<FluentButton>().Single(b => b.AccessibleName == "导航：" + name);
        var overviewButton = Navigate("用量总览");
        var modelButton = Navigate("模型分析");
        var quotaButton = Navigate("额度记录");
        var export = controls.OfType<Button>().Single(b => b.Text == "导出 CSV");
        var tabs = controls.OfType<TabControl>().Single();
        var selectedModel = model.SelectedItem;
        modelButton.PerformClick(); Settle(window);
        check(tabs.SelectedIndex == 2 && model.Visible && export.Visible, "Model analysis opens with its filters and CSV export");

        quotaButton.PerformClick();
        WaitUntil(() => Descendants(window).OfType<QuotaTrendChart>().Any(chart => chart.Visible),
            "The main quota page did not render its chart.");
        var view = Descendants(window).OfType<QuotaTrendView>().Single(v => v.Visible);
        var grid = Descendants(view).OfType<DataGridView>().Single();
        var chart = Descendants(view).OfType<QuotaTrendChart>().Single();
        var windowKind = Descendants(view).OfType<ChoiceSegments>().Single(c => c.AccessibleName == "额度窗口");
        var period = Descendants(view).OfType<ChoiceSegments>().Single(c => c.AccessibleName == "额度趋势范围");
        check(view.FindForm() == window && quotaButton.Selected && !modelButton.Selected && !model.Visible && !export.Visible,
            "Quota is a selected primary page in the same window and hides unrelated usage actions");
        check(grid.Rows.Count == 3 && Equals(grid.Rows[0].Cells[2].Value, "58%") && Equals(grid.Rows[2].Cells[2].Value, "62%"),
            "The main quota page reads Codex allowances independently of the active model filter");
        var fullRangeButton = period.Controls.OfType<RadioButton>().Single(b => b.Text == "全部历史");
        fullRangeButton.PerformClick();
        WaitUntil(() => chart.AccessibleDescription?.Contains("全部历史 2026-04-19") == true
            && chart.AccessibleDescription.Contains("58%"), "The Codex weekly full-history range did not finish loading.");
        chart.Focus();
        SendMessage(chart.Handle, 0x0100, (nint)Keys.Home, 0);
        check(chart.AccessibleDescription?.Contains("47%") == true, "Full history includes a weekly observation older than thirty days");
        windowKind.SelectedIndex = 1;
        SendMessage(chart.Handle, 0x0100, (nint)Keys.Home, 0);
        check(period.SelectedItem?.ToString() == "全部历史" && chart.AccessibleDescription?.Contains("全部历史 2026-04-19") == true
            && chart.AccessibleDescription.Contains("37%"), "Codex five-hour full history starts on the same Shanghai date");
        period.SelectedIndex = 1;
        windowKind.SelectedIndex = 0;
        grid.CurrentCell = grid.Rows[2].Cells[0];
        windowKind.SelectedIndex = 1;
        period.SelectedIndex = 2;
        check(chart.AccessibleDescription?.Contains("93%") == true && chart.AccessibleDescription.Contains("30 天"),
            "The main-page chart shows the selected Codex model-pool five-hour series over thirty days");

        modelButton.PerformClick(); Settle(window);
        check(!view.Visible && modelButton.Selected && !quotaButton.Selected && tabs.SelectedIndex == 2 &&
            model.Visible && Equals(model.SelectedItem, selectedModel) && export.Visible,
            "Returning to model analysis restores its filter, table and actions");
        using (var store = new UsageStore(data))
            store.AppendQuotaObservations([new("Codex", UsageEntry.Hash($"codex-credits:{"synthetic-account".Length}:synthetic-account:"), "model_pool", 300, 81, now, null)]);
        quotaButton.PerformClick();
        string ReentryState()
        {
            var status = Descendants(window).OfType<Label>().Single(c => c.AccessibleName == "额度读取状态");
            return $"model_pool 5h={grid.Rows[2].Cells[1].Value}, row={grid.CurrentRow?.Index}, window={windowKind.SelectedIndex}, " +
                $"range={period.SelectedIndex}, chart='{chart.AccessibleDescription}', status='{(status.Visible ? status.Text : "hidden")}', " +
                $"viewVisible={view.Visible}, quotaSelected={quotaButton.Selected}, modelSelected={modelButton.Selected}";
        }
        WaitUntil(() => grid.Visible && Equals(grid.Rows[2].Cells[1].Value, "81%"),
            "Reopening the main quota page did not load the new five-hour allowance.", ReentryState);
        var reopened = Descendants(window).OfType<QuotaTrendView>().Single(v => v.Visible);
        check(Descendants(reopened).OfType<DataGridView>().Single().CurrentRow?.Index == 2 &&
            Descendants(reopened).OfType<ChoiceSegments>().Single(c => c.AccessibleName == "额度窗口").SelectedIndex == 1 &&
            Descendants(reopened).OfType<ChoiceSegments>().Single(c => c.AccessibleName == "额度趋势范围").SelectedIndex == 2,
            "Navigating away and back keeps the chosen quota pool, window and lookback while refreshing its data. " + ReentryState());
        chart.Focus();
        SendMessage(chart.Handle, 0x0100, (nint)Keys.End, 0);
        check(chart.AccessibleDescription?.Contains("81%") == true,
            "The chart's final keyboard-selectable observation matches the refreshed summary. " + ReentryState());
        overviewButton.PerformClick(); Settle(window);
    }

    private static void WaitUntil(Func<bool> ready, string message, Func<string>? diagnostic = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!ready())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException(message + " " + diagnostic?.Invoke());
            Application.DoEvents(); Thread.Sleep(10);
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
}

