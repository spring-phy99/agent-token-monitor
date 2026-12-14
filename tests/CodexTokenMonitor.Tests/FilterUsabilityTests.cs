using CodexTokenMonitor;
using CodexTokenMonitor.History;
using System.Runtime.InteropServices;

internal static class FilterUsabilityTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    public static void Run(string root)
    {
        string area = Path.Combine(root, "artifacts/tests/filters-" + Guid.NewGuid().ToString("N"));
        try { RunCases(root, area); }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(area)) Directory.Delete(area, true);
        }
    }

    private static void RunCases(string root, string area)
    {
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Filter usability: " + why); }
        string home = Path.Combine(area, "home"); Directory.CreateDirectory(Path.Combine(home, "sessions"));
        var settings = new HistorySettings { Projects = [new(@"D:\First", "Merged"), new(@"D:\Second", "Merged")] };
        settings.Save(area);
        long today = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using (var store = new UsageStore(area))
        {
            UsageEntry Entry(string name, string project, long age) => new(name, name, null, "主会话", today - age,
                "gpt-6.1-sol", project, 1000, 800, 100, 20, "逐请求记录");
            store.ReplaceFile("fixture.jsonl", "synthetic", new([
                Entry("old-alpha", @"D:\Alpha", 200_000), Entry("new-zulu", @"D:\Zulu", 20_000),
                Entry("older-merged", @"D:\First", 300_000), Entry("latest-merged", @"D:\Second", 1_000)
            ], new()));
        }
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        using var window = new UsageDashboard(home, area);
        window.Show(); var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(10); }
        Check(window.LoadedHistory, "The isolated fixture loads");
        var controls = Descendants(window).ToArray();
        var range = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
        var first = controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "起始日期");
        var last = controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "结束日期");
        Check(range.Items.Cast<string>().SequenceEqual(["今天", "昨天", "近 3 天", "近 7 天", "近 30 天", "全部历史", "自定义"]),
            "The date menu has exactly the seven requested presets in the requested order");
        Check(Equals(range.SelectedItem, "近 30 天"), "Reordering does not silently change the initial default range");
        var day = DateTimeOffset.FromUnixTimeMilliseconds(today).ToOffset(TimeSpan.FromHours(8)).Date;
        foreach (var preset in new[] { ("今天", 0, 0), ("昨天", -1, -1), ("近 3 天", -2, 0), ("近 7 天", -6, 0), ("近 30 天", -29, 0) })
        {
            range.SelectedItem = preset.Item1;
            Check(first.Value.Date == day.AddDays(preset.Item2) && last.Value.Date == day.AddDays(preset.Item3),
                "The native selection supplies correct inclusive Beijing dates: " + preset.Item1);
        }
        range.SelectedItem = "全部历史";
        Check(!first.Enabled && !last.Enabled, "All history retains its unbounded range behavior at the new menu position");
        var trend = controls.OfType<UsageTrend>().Single(); var tabs = controls.OfType<TabControl>().Single();
        static Rectangle BoundsOnScreen(Control c) => c.RectangleToScreen(c.ClientRectangle);
        var datesChart = BoundsOnScreen(trend); var datesTable = BoundsOnScreen(tabs);
        range.SelectedItem = "自定义";
        Check(first.Visible && last.Visible && first.Enabled && last.Enabled, "Custom range exposes editable date fields at the new menu position");
        Check(BoundsOnScreen(trend) == datesChart && BoundsOnScreen(tabs) == datesTable,
            "Opening custom dates leaves the chart and table in place");
        var disclosure = controls.OfType<Button>().Single(c => c.AccessibleName == "展开来源与角色筛选");
        disclosure.PerformClick();
        Check(!first.Visible && disclosure.Text == "日期与筛选", "Closed custom dates retain a labeled editing entry");
        disclosure.PerformClick();
        Check(first.Visible && last.Visible, "The date editing entry reopens both controls");
        first.Focus();
        SendMessage(first.Handle, 0x0100, (IntPtr)Keys.F4, IntPtr.Zero);
        Application.DoEvents();
        var calendar = SendMessage(first.Handle, 0x1008, IntPtr.Zero, IntPtr.Zero); // DTM_GETMONTHCAL
        Check(calendar != IntPtr.Zero && first.Visible, "The native month calendar opens from the custom date flyout");
        var dateFlyout = controls.OfType<DashboardOptionsFlyout>().Single(c => c.Visible);
        var calendarEscape = Message.Create(calendar, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero);
        Check(!dateFlyout.PreFilterMessage(ref calendarEscape), "Escape is routed to the open calendar before the flyout");
        SendMessage(first.Handle, 0x100D, IntPtr.Zero, IntPtr.Zero); // DTM_CLOSEMONTHCAL
        Application.DoEvents();
        Check(first.Visible && last.Visible, "Closing the native calendar leaves both date editors available");
        first.Value = day.AddDays(-4); last.Value = day.AddDays(-1);
        Check(Equals(range.SelectedItem, "自定义") && first.Value.Date == day.AddDays(-4) && last.Value.Date == day.AddDays(-1),
            "Editing dates retains the custom range without resetting either endpoint");
        controls.OfType<Button>().Single(b => b.AccessibleName == "清除筛选").PerformClick();
        Check(Equals(range.SelectedItem, "近 30 天") && first.Value.Date == day.AddDays(-29) && last.Value.Date == day,
            "Reset returns to thirty days rather than the first reordered option");
        var project = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "项目");
        var labels = project.Items.Cast<object>().Select(item => item.ToString()!).ToArray();
        Check(labels.Length == 4 && labels[0] == "全部项目" && labels[1].StartsWith("Merged") && labels[2].StartsWith("Zulu") && labels[3].StartsWith("Alpha"),
            "Projects sort by latest usage, combining all directories in a named group");
        var recent = controls.OfType<FluentButton>().Single(b => b.AccessibleName == "最近项目：Merged");
        recent.PerformClick();
        Check(project.SelectedIndex == 1 && recent.Selected, "Recent project selects the matching combined project");
        recent.PerformClick();
        Check(project.SelectedIndex == 0 && !recent.Selected && Equals(range.SelectedItem, "近 30 天"),
            "Clicking the same recent project restores all projects and keeps the date filter");
        var chartOptions = controls.OfType<Button>().Single(c => c.AccessibleName == "图表选项");
        var sources = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "数据来源");
        var roles = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "会话类别");
        foreach (int width in new[] { 1440, 1280, 1060 })
        {
            window.ClientSize = new Size(width, 900); Application.DoEvents();
            var fields = new Control[] { controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期"), project,
                controls.OfType<ComboBox>().Single(c => c.AccessibleName == "模型"),
                controls.OfType<TextBox>().Single(c => c.AccessibleName == "搜索").Parent!,
                controls.OfType<Button>().Single(c => c.AccessibleName == "清除筛选") };
            var bounds = fields.Select(c => new Rectangle(c.PointToScreen(Point.Empty), c.Size)).ToArray();
            Check(bounds.Select(b => b.Top).Distinct().Count() == 1 && bounds.Select(b => b.Height).Distinct().Count() == 1,
                $"All five primary filters have the same top and height at width {width}: {string.Join(';', bounds)}");
            var chartBounds = BoundsOnScreen(trend); var tableBounds = BoundsOnScreen(tabs);
            disclosure.PerformClick(); Application.DoEvents();
            var flyout = controls.OfType<DashboardOptionsFlyout>().Single(c => c.Visible);
            Check(sources.Visible && roles.Visible && BoundsOnScreen(window).Contains(BoundsOnScreen(flyout))
                && BoundsOnScreen(flyout).Contains(BoundsOnScreen(sources)) && BoundsOnScreen(flyout).Contains(BoundsOnScreen(roles)),
                $"Expanded filter options are usable inside the window at {width}");
            Check(chartBounds == BoundsOnScreen(trend) && tableBounds == BoundsOnScreen(tabs),
                $"Opening the filters leaves chart and table bounds stable at {width}");
            var escape = Message.Create(flyout.Handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero);
            Check(flyout.PreFilterMessage(ref escape) && !flyout.Visible && disclosure.Focused,
                "Escape closes the filter flyout and returns focus to its disclosure");
            chartOptions.PerformClick(); Application.DoEvents();
            var chartFlyout = controls.OfType<DashboardOptionsFlyout>().Single(c => c.Visible);
            Check(chartBounds == BoundsOnScreen(trend) && tableBounds == BoundsOnScreen(tabs),
                $"Chart options preserve chart and table bounds at {width}");
            var outside = Message.Create(tabs.Handle, 0x0201, IntPtr.Zero, IntPtr.Zero);
            Check(!chartFlyout.PreFilterMessage(ref outside) && !chartFlyout.Visible,
                "An outside click dismisses the flyout and continues to its target");
        }
        var input = controls.OfType<TextBox>().Single(c => c.AccessibleName == "搜索");
        Check(Math.Abs(input.Top - (input.Parent!.Height - input.Height) / 2) <= 1, "Search text is vertically centered");
        project.SelectedIndex = 2; input.Text = "does not match"; Application.DoEvents();
        controls.OfType<Button>().Single(c => c.AccessibleName == "清除筛选").PerformClick(); Application.DoEvents();
        Check(project.SelectedIndex == 0 && input.Text.Length == 0 && project.Items[1]!.ToString()!.StartsWith("Merged"),
            "Reset preserves recency order while clearing the active filter");
        string captures = Path.Combine(root, "artifacts/verification/v0.7.1"); Directory.CreateDirectory(captures);
        window.ClientSize = new Size(1280, 900); Application.DoEvents();
        using (var bitmap = new Bitmap(window.Width, window.Height)) { window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(Path.Combine(captures, "filter-alignment.png")); }
        window.Close(); Application.DoEvents();
        Console.WriteLine($"PASS: {checks} filter usability assertions (recent grouped usage, aligned native controls, reset).");
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var item in Descendants(child)) yield return item; } }
}
