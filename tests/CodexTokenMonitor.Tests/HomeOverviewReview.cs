using System.Diagnostics;
using System.Reflection;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static partial class ReviewHarness
{
    // Exercise the real dashboard, the native grid, and the same hit targets used by the pointer.
    private static void VerifyAndCaptureHome(UsageDashboard window, DateOnly today, string output,
        IReadOnlyList<UsageEntry> fixture, IReadOnlyList<TurnSpeedEvidence> markers)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("B-v2: " + message);
        }
        static void WaitUntil(Func<bool> predicate, string description)
        {
            var elapsed = Stopwatch.StartNew();
            while (!predicate() && elapsed.Elapsed < TimeSpan.FromSeconds(10))
            { Application.DoEvents(); Thread.Sleep(8); }
            Require(predicate(), description);
        }
        T Named<T>(string name) where T : Control =>
            Descendants(window).OfType<T>().Single(c => c.AccessibleName == name);

        var grid = Named<DataGridView>("每日明细");
        var home = Descendants(window).OfType<HomeOverviewSurface>().Single();
        var hero = Descendants(window).OfType<HomeHeroBand>().Single();
        var heat = Descendants(window).OfType<HomeHeatmap>().Single();
        var quota = Descendants(window).OfType<HomeQuotaCard>().Single();
        var range = Named<ChoiceSegments>("主页时间范围");
        var tools = Named<ChoiceSegments>("主页工具筛选");
        var topBar = window.Controls.Find("homeTopBar", true).Single();
        var dailyIsland = window.Controls.Find("homeDailyIsland", true).Single();
        (Rectangle TopBar, Rectangle Overview, Rectangle Quota, Rectangle Heatmap, Rectangle Table) Layout() =>
            (topBar.Bounds, home.Bounds, quota.Bounds, heat.Bounds, dailyIsland.Bounds);
        void Settle()
        {
            DashboardTests.Settle(window);
            Application.DoEvents();
            window.Refresh();
        }
        void Select(string label, ChoiceSegments segments)
        {
            segments.SelectedItem = label;
            Settle();
            Require(Equals(segments.SelectedItem, label), "Could not select " + label);
        }
        void ClickDay(DateOnly day)
        {
            var rect = heat.CellBounds(day);
            Require(!rect.IsEmpty && heat.ClientRectangle.Contains(rect), $"No visible heatmap cell for {day}");
            var click = new MouseEventArgs(MouseButtons.Left, 1, rect.Left + rect.Width / 2, rect.Top + rect.Height / 2, 0);
            typeof(Control).GetMethod("OnMouseClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(heat, [click]);
            Settle();
            WaitUntil(() => grid.CurrentRow?.Cells[0].Value?.ToString() == day.ToString("yyyy-MM-dd"), "Click did not locate the matching daily row");
            Require(window.ViewingHome && grid.Visible && grid.CurrentRow!.Displayed && heat.SelectedDay == day,
                $"The selected cell and visible native row must agree for {day}");
        }
        void CheckGeometry(Control c)
        {
            Require(c.Visible && !c.ClientSize.IsEmpty, $"{c.AccessibleName} is hidden or empty");
            var content = c.RectangleToScreen(c.ClientRectangle);
            for (var parent = c.Parent; parent is not null; parent = parent.Parent)
                Require(parent.RectangleToScreen(parent.ClientRectangle).Contains(content),
                    $"{c.AccessibleName} {content} is clipped at {window.Size} by {parent.Name}/{parent.GetType().Name} {parent.RectangleToScreen(parent.ClientRectangle)}");
        }
        var zone = TimeSpan.FromHours(8);
        var todayEntries = fixture.Where(e => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(e.At!.Value).ToOffset(zone).DateTime) == today).ToArray();
        var byTurn = markers.ToDictionary(e => e.TurnId, e => e.Speed, StringComparer.Ordinal);
        var codex = todayEntries.Where(e => !e.IsAntigravity).ToArray();
        int fast = codex.Count(e => byTurn.GetValueOrDefault(e.TurnId!) == RequestedSpeed.Fast);
        int standard = codex.Count(e => byTurn.GetValueOrDefault(e.TurnId!) == RequestedSpeed.Standard);
        Require(fast > 0 && standard > 0 && fast + standard < codex.Length && todayEntries.Length > codex.Length, "Incomplete test fixture");
        Require(range.Items.Cast<string>().SequenceEqual(["今天", "近 7 天", "会员本周期", "近 30 天", "自定义"]), "Five home date choices must match the active plan");
        Select("今天", range);
        var speed = home.CurrentData!.SpeedTiers;
        Require(speed.TotalRequests == codex.Length && speed.Fast.Requests == fast && speed.Standard.Requests == standard &&
            speed.Unknown.Requests == codex.Length - fast - standard && speed.PremiumUsd > 0,
            "Speed band must retain Fast, observed Standard and unknown on the selected Codex denominator");
        Require(speed.EstimatedStandard.Requests == codex.Length - fast &&
            hero.AccessibleDescription?.Contains($"Fast {100m * fast / codex.Length:0.#}% · 标准 {100m * (codex.Length - fast) / codex.Length:0.#}%") == true,
            "The home band must present unclassified requests in Standard using the full Codex denominator");
        var metric = Named<ChoiceSegments>("热力图指标");
        var weeks = Named<SearchableComboBox>("热力图周数");
        var initialDay = heat.SelectedDay;
        var history = home.CurrentData!.HeatmapDays;
        var phase = Field<SpringValue>(heat, "costMix");
        var transition = Field<UiSpring>(heat, "metricMotion");
        var savedPolicy = UiMotion.TestEnabled;
        bool savedKeyboard = UiMotion.InputIsKeyboard;
        Color[] TileColors()
        {
            using var image = new Bitmap(heat.Width, heat.Height);
            heat.DrawToBitmap(image, heat.ClientRectangle);
            return history.Select(d => heat.CellBounds(d.Day)).Where(r => !r.IsEmpty)
                .Select(r => image.GetPixel(r.Left + r.Width / 2, r.Top + r.Height / 2)).ToArray();
        }
        try
        {
            UiMotion.TestEnabled = true;
            UiMotion.InputIsKeyboard = false;
            var start = TileColors();
            metric.SelectedItem = "按费用";
            Require(transition.Running && phase.Value == 0 && heat.ByCost, "Metric selection applies before its tint changes");
            phase.Advance(.045); // One deterministic elapsed-time sample; the UI thread has not pumped another frame.
            double value = phase.Value, velocity = phase.Velocity;
            var intermediate = TileColors();
            metric.SelectedItem = "按 Token";
            Require(phase.Target == 0 && phase.Value == value && phase.Velocity == velocity,
                "Reversing the metric preserves the tint and its velocity");
            UiMotion.InputIsKeyboard = true;
            metric.SelectedItem = "按费用";
            var final = TileColors();
            Require(phase.Value == 1 && !transition.Running && start.Length == final.Length &&
                Enumerable.Range(0, start.Length).Any(i => intermediate[i] != start[i] && intermediate[i] != final[i]),
                "The rendered colors interpolate, and keyboard selection immediately shows the final colors");
            UiMotion.InputIsKeyboard = false;
            UiMotion.TestEnabled = false;
            metric.SelectedItem = "按 Token";
            Require(phase.Value == 0 && !transition.Running, "Reduced-motion metric selection is immediate");
        }
        finally
        {
            UiMotion.TestEnabled = savedPolicy;
            UiMotion.InputIsKeyboard = savedKeyboard;
        }
        Select("按费用", metric);
        Require(heat.ByCost && heat.SelectedDay == initialDay && history.Length == 24 * 7 && heat.DisplayWeeks == 12,
            "The cost toggle preserves the selected day and the default twelve-week range");
        foreach (var (item, count) in new[] { ("近 24 周", 24), ("近 8 周", 8), ("近 12 周", 12) })
        {
            weeks.SelectedItem = item;
            Settle();
            var visible = history.TakeLast(count * 7).ToArray();
            Require(heat.DisplayWeeks == count && heat.SelectedDay == initialDay && !heat.CellBounds(visible[0].Day).IsEmpty &&
                heat.CellBounds(visible[0].Day.AddDays(-1)).IsEmpty && heat.CellBounds(today.AddDays(1)).IsEmpty &&
                heat.AccessibleDescription!.StartsWith($"近 {count} 周活跃 {visible.Count(d => d.Requests > 0)} 天", StringComparison.Ordinal),
                $"Expected only the selected {count} weeks to be counted and selectable");
        }
        Select("按 Token", metric);
        Select("Antigravity", tools);
        Require(home.CurrentData!.SpeedTiers.TotalRequests == 0 && home.CurrentData.PeriodTotals.Requests == todayEntries.Length - codex.Length,
            "Antigravity-only period must remove Codex speed shares");
        WaitUntil(() => quota.AccessibleDescription?.Contains("Antigravity 不采集额度") == true,
            "Quota card did not show Codex-only notice for Antigravity scope");
        Select("全部工具", tools);
        Select("会员本周期", range);
        WaitUntil(() => quota.AccessibleDescription?.Contains("41.6%") == true, "Latest quota observations did not arrive");
        string description = quota.AccessibleDescription!;
        Require(description.Contains("Codex") && description.Contains("5 小时 —") && !description.Contains("Gemini") && !description.Contains("Claude / GPT"),
            "Quota presentation must show only Codex allowances and keep absent 5-hour observations distinct: " + description);
        var noUsage = grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[0].Value, today.AddDays(-1).ToString("yyyy-MM-dd")));
        var free = grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[0].Value, today.AddDays(-2).ToString("yyyy-MM-dd")));
        static string Cell(DataGridViewRow row, int index) => row.Cells[index].FormattedValue?.ToString() ?? "";
        Require(Cell(noUsage, 1) == "0" && Cell(noUsage, 2) == "0" && Cell(noUsage, 3) == "—" && Cell(noUsage, 9) == "—",
            "A local gap shows zero observed requests/tokens and no observed price or cache ratio");
        Require(Cell(free, 3).Contains("$0.00") && Cell(free, 3).Contains("免费"), "An entirely confirmed-free day must be distinguishable from a missing estimate");
        ClickDay(today.AddDays(-1));
        Require(Equals(range.SelectedItem, "会员本周期"), "Picking an in-period day must preserve the active period");
        ClickDay(today);
        var theme = Named<Button>("切换深浅主题");
        var more = Named<Button>("更多工具");
        foreach (var mode in new[] { "light", "dark" })
        {
            if (mode == "dark") { more.PerformClick(); theme.PerformClick(); more.PerformClick(); Settle(); }
            Require(DashboardStyle.IsDark == (mode == "dark"), "Screenshot theme did not switch");
            Size?[] sizes = [new Size(1440, 940), new Size(1920, 1080), new Size(1060, 720), null];
            foreach (var requested in sizes)
            {
                var layoutBefore = Layout();
                var sizeBefore = window.Size;
                if (requested is { } restoredSize) window.Size = restoredSize;
                else window.WindowState = FormWindowState.Maximized;
                Settle();
                var size = window.Size;
                Require(requested.HasValue ? size == requested.Value : window.WindowState == FormWindowState.Maximized,
                    $"Requested {requested?.ToString() ?? "maximized"}, got {size} ({window.WindowState})");
                using var bmp = new Bitmap(size.Width, size.Height);
                window.DrawToBitmap(bmp, new Rectangle(Point.Empty, size));
                string captureSize = requested.HasValue ? size.Width.ToString() : "maximized";
                bmp.Save(Path.Combine(output, $"home-{captureSize}-{mode}.png"));
                CheckGeometry(hero); CheckGeometry(quota); CheckGeometry(heat); CheckGeometry(grid);
                var page = home.Parent!.DisplayRectangle;
                Require(topBar.Left == home.Left && home.Left == dailyIsland.Left &&
                    topBar.Right == home.Right && home.Right == dailyIsland.Right &&
                    hero.Left == quota.Left && hero.Right == heat.Right && quota.Right < heat.Left &&
                    quota.Top == heat.Top && quota.Height == heat.Height,
                    $"Home toolbar, summary, middle cards and daily table must share their outer edges at {size}");
                if (page.Width >= window.LogicalToDeviceUnits(1450))
                {
                    int leftMargin = home.Left - page.Left, rightMargin = page.Right - home.Right;
                    Require(home.Width <= window.LogicalToDeviceUnits(1420) &&
                        leftMargin >= window.LogicalToDeviceUnits(24) && Math.Abs(leftMargin - rightMargin) <= 2,
                        $"Wide content must have balanced margins inside the page (left={leftMargin}, right={rightMargin})");
                }
                if (page.Width >= window.LogicalToDeviceUnits(1320))
                {
                    Require(quota.Height <= window.LogicalToDeviceUnits(310) &&
                        quota.PaintedRows.All(r => r.Bounds.Height <= window.LogicalToDeviceUnits(130)) &&
                        heat.CellBounds(today).Height <= window.LogicalToDeviceUnits(40),
                        $"The quota rows and daily heat tiles grew too tall at {size}");
                }
                Require(quota.PaintedRows.Count == 2, "Both Codex quota windows must paint at " + size);
                foreach (var row in quota.PaintedRows)
                {
                    Require(quota.ClientRectangle.Contains(row.Bounds) && row.Bounds.Contains(row.Title) &&
                        row.Bounds.Contains(row.Reset) && row.Bounds.Contains(row.MeterLabels) && row.Bounds.Contains(row.Tracks),
                        $"Quota row content leaves its card at {size}: {row}");
                    Require(!row.Title.IntersectsWith(row.Reset) && !row.Title.IntersectsWith(row.MeterLabels) &&
                        !row.Reset.IntersectsWith(row.MeterLabels) && row.MeterLabels.Bottom <= row.Tracks.Top,
                        $"Title, reset, labels and bars must not overlap in a {quota.Height}px quota card at {size}: {row}");
                }
                var displayedDays = home.CurrentData!.HeatmapDays.TakeLast(heat.DisplayWeeks * 7).ToArray();
                var firstWeek = displayedDays.Take(7).Select(day => heat.CellBounds(day.Day)).ToArray();
                Require(firstWeek.All(r => heat.ClientRectangle.Contains(r) && r.Height >= heat.LogicalToDeviceUnits(8)) &&
                    firstWeek.Zip(firstWeek.Skip(1)).All(pair => pair.First.Bottom < pair.Second.Top) &&
                    firstWeek.All(r => r.Size == firstWeek[0].Size && r.Width <= Math.Ceiling(r.Height * 1.65)),
                    $"The heatmap must show seven distinct readable rows at {size}: {string.Join(", ", firstWeek.Select(r => r.Height))}");
                int tableBottom = grid.Controls.OfType<HScrollBar>().FirstOrDefault(s => s.Visible)?.Top ?? grid.ClientSize.Height;
                Require(grid.Rows.Cast<DataGridViewRow>().Where(r => r.Displayed).Any(row =>
                {
                    var bounds = grid.GetRowDisplayRectangle(row.Index, false);
                    return bounds.Top >= grid.ColumnHeadersHeight && bounds.Bottom <= tableBottom && bounds.Height == row.Height;
                }),
                    "Daily detail needs at least one entire row below its header at " + size);
                CheckGeometry(range); CheckGeometry(tools); CheckGeometry(metric); CheckGeometry(weeks); CheckGeometry(Named<Button>("更新统计"));
                Require(weeks.Right < metric.Left, "The heatmap range and metric controls must remain separate");
                using var tiles = new Bitmap(heat.Width, heat.Height);
                heat.DrawToBitmap(tiles, heat.ClientRectangle);
                var shades = displayedDays.Where(d => d.Requests > 0).Select(d => heat.CellBounds(d.Day))
                    .Select(r => tiles.GetPixel(r.Left + r.Width / 2, r.Top + r.Height / 2).ToArgb()).Distinct().Count();
                Require(shades > 8, $"Expected a continuous range of emerald intensities, found {shades} colors");
                Require(grid.CurrentRow is { Displayed: true } && heat.SelectedDay == today,
                    "Resizing must keep the selected heatmap day in view in the daily table");
                var badges = Descendants(hero).OfType<Button>().Where(b => b.Visible).ToArray();
                Require(badges.Any(b => b.Text.Contains("GPT plus")) && badges.Any(b => b.Text.Contains("Google pro")),
                    "Both membership badges must remain individually visible at " + size);
                foreach (Button badge in badges) CheckGeometry(badge);
                Require(grid.DisplayedRowCount(includePartialRow: false) >= 1 && !Descendants(window).OfType<UsageTrend>().Any(t => t.Visible),
                    "Home shows native daily rows below the quota and heatmap with no analysis workbench chart");
                if (!requested.HasValue)
                {
                    var day = today.AddDays(-1);
                    ClickDay(day);
                    foreach (var span in new[] { "近 8 周", "近 24 周", "近 12 周" })
                    {
                        weeks.SelectedItem = span;
                        Settle();
                        var cells = home.CurrentData!.HeatmapDays.TakeLast(heat.DisplayWeeks * 7).Where(d => !d.IsFuture);
                        Require(cells.All(d => !heat.CellBounds(d.Day).IsEmpty && heat.ClientRectangle.Contains(heat.CellBounds(d.Day)))
                            && heat.SelectedDay == day && heat.AccessibleDescription!.Contains(day.ToString("yyyy-MM-dd")),
                            $"Maximized heatmap {span} must keep all days and the selected summary visible");
                    }
                    window.WindowState = FormWindowState.Normal;
                    Settle();
                    Require(window.Size == sizeBefore && Layout() == layoutBefore,
                        "Restoring the maximized window must recover its original toolbar, cards and table geometry");
                    Require(grid.CurrentRow is { Displayed: true } selected && Equals(selected.Cells[0].Value, day.ToString("yyyy-MM-dd"))
                        && heat.SelectedDay == day, "A date selected while maximized must remain visible after restoring");
                    ClickDay(today);
                }
            }
        }
        Select("今天", range);
        ClickDay(today.AddDays(-8));
        Require(Equals(range.SelectedItem, "自定义") && grid.Rows.Count == 1, "Out-of-period hit must navigate to the corresponding custom day");
    }
}
