using System.Diagnostics;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

internal static class ThemeTests
{
    private static IEnumerable<Control> Children(Control c)
    { foreach (Control child in c.Controls) { yield return child; foreach (var nested in Children(child)) yield return nested; } }
    internal static void Run(string root)
    {
        string area = Path.Combine(root, "artifacts/tests/themes-" + Guid.NewGuid().ToString("N"));
        try { Verify(root, area); }
        finally { if (Directory.Exists(area)) Directory.Delete(area, recursive: true); }
    }
    private static void Verify(string root, string area)
    {
        int checks = 0;
        void Check(bool value, string why) { checks++; if (!value) throw new InvalidOperationException("Themes: " + why); }
        void Pump(Func<bool> ready, int ms = 1200)
        { var s = Stopwatch.StartNew(); while (!ready() && s.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(4); } Application.DoEvents(); }
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var sync = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(sync);
        ThemeService.Configure(false);
        string home = Path.Combine(area, "home"); Directory.CreateDirectory(Path.Combine(home, "sessions"));
        string agHome = Path.Combine(area, "antigravity");
        string output = Path.Combine(area, "render"); Directory.CreateDirectory(output);
        var today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
        string cycleStart = today.AddDays(-7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var settings = new HistorySettings { Subscriptions = [
            new("plus", "ChatGPT Plus", 20m, cycleStart, ToolScope: "Codex"),
            new("google", "Google AI Pro", 19.99m, cycleStart, ToolScope: "Antigravity")] };
        settings.Save(area);
        var rows = Enumerable.Range(0, 720).Select(i => new UsageEntry("r" + i, "t" + i % 2, null, i % 2 == 0 ? "主会话" : "子智能体",
            new DateTimeOffset(today.AddDays(-29).AddHours(i), TimeSpan.FromHours(8)).ToUnixTimeMilliseconds(),
            i % 3 == 0 ? "gemini-4-neon" : "gpt-6.1-sol", @"D:\合成项目", 300_000 + i * 1000, 200_000, 10_000 + i * 100, 2000, "synthetic")
            { Context = i % 3 == 0 ? new(AntigravityDbReader.ProviderName) : UsageContext.Unknown }).ToArray();
        using (var store = new UsageStore(area)) store.ReplaceFile("fixture", "synthetic", new(rows, new()));
        Check(!HistorySettings.Load(area).DarkMode, "Existing settings default to the original light appearance");
        using var window = new UsageDashboard(home, area, antigravityHome: agHome); window.Show(); Pump(() => window.LoadedHistory, 20000);
        var homeView = Children(window).OfType<HomeOverviewSurface>().Single();
        Check(window.ViewingHome && homeView.Visible && homeView.CurrentData is not null, "Launch displays populated HomeOverviewSurface");
        using (var homeLight = new Bitmap(window.Width, window.Height))
        {
            window.DrawToBitmap(homeLight, new Rectangle(Point.Empty, window.Size));
            homeLight.Save(Path.Combine(output, "home-light.png"));
        }
        window.OpenDailyDetails(); Application.DoEvents();
        var controls = Children(window).ToArray(); var metrics = controls.OfType<MetricsStrip>().Single();
        var chart = controls.OfType<UsageTrend>().Single(); var toggle = controls.OfType<Button>().Single(c => c.AccessibleName == "切换深浅主题");
        var moreTools = controls.OfType<Button>().Single(c => c.AccessibleName == "更多工具");
        Check(!toggle.Visible, "The default navigation collapses secondary tools");
        moreTools.PerformClick();
        Check(toggle.Visible, "More tools exposes the appearance control");
        var total = metrics.Totals; var starts = chart.DisplayedStarts; var schedule = window.RefreshRemaining;
        var picker = controls.OfType<SearchableComboBox>().Single(c => c.AccessibleName == "项目");
        var bounds = picker.Bounds; int index = picker.SelectedIndex;
        using var grid = new PricesDialog(["gpt-6.1-sol"], HistorySettings.Load(area)); grid.Show(window); Application.DoEvents();
        for (int i = 0; i < 4; i++)
        {
            picker.OpenPicker(); Application.DoEvents(); var popup = picker.ActivePicker!;
            toggle.PerformClick(); Application.DoEvents();
            bool dark = i % 2 == 0;
            Check(DashboardStyle.IsDark == dark && HistorySettings.Load(area).DarkMode == dark, "The button switches and persists the selected theme");
            Check(metrics.SubscriptionBadgeText is string badges && badges.Contains("GPT plus ") && badges.Contains("Google pro "),
                "Both existing subscription names remain recognizable on the themed dashboard");
            Check(!popup.Visible && !popup.IsDisposed && picker.Bounds == bounds && picker.SelectedIndex == index, "Theme changes close menus without changing their ownership, selection or geometry");
            Check(metrics.Totals == total && chart.DisplayedStarts.SequenceEqual(starts) && window.RefreshRemaining > schedule - TimeSpan.FromSeconds(15), "Theme switches preserve scope, totals, bins and refresh schedule");
            var priceGrid = Children(grid).OfType<DataGridView>().Single();
            Check(priceGrid.BackgroundColor == DashboardStyle.Surface && priceGrid.DefaultCellStyle.ForeColor == DashboardStyle.Ink, $"An already-open dialog follows the theme: dark={dark}, background={priceGrid.BackgroundColor}, foreground={priceGrid.DefaultCellStyle.ForeColor}, expected={DashboardStyle.Surface}/{DashboardStyle.Ink}");
            Check(DashboardStyle.Canvas.ToArgb() == (dark ? Color.FromArgb(21, 22, 25) : Color.FromArgb(245, 244, 240)).ToArgb()
                && DashboardStyle.Rail.ToArgb() == (dark ? Color.FromArgb(26, 27, 31) : Color.FromArgb(239, 238, 233)).ToArgb()
                && homeView.BackColor == window.BackColor && window.BackColor == DashboardStyle.Canvas,
                "Home and the surrounding shell share the specified warm canvas on every switch");
            Check(ChoiceSegments.TrackFill.ToArgb() == (dark ? Color.FromArgb(37, 39, 46) : Color.FromArgb(234, 232, 225)).ToArgb()
                && DashboardStyle.PillActive.ToArgb() == (dark ? Color.FromArgb(52, 56, 68) : Color.White).ToArgb(),
                "Segment controls use the home track and selected thumb materials");
            Check(priceGrid.Parent is WarmIsland && grid.BackColor == DashboardStyle.Canvas
                && priceGrid.Parent.BackColor == DashboardStyle.Surface && priceGrid.GridColor == DashboardStyle.Hairline,
                "An already-open native editor keeps a canvas, island and matching grid separators");
            if (i == 0 && !SystemInformation.HighContrast)
            {
                using var dateWindow = new ThemedForm { ClientSize = new Size(240, 74) };
                var date = new WheelSafeDateTimePicker { Location = new(8, 8), Width = 160,
                    Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Value = new DateTime(2026, 4, 19) };
                var other = new Button { Location = new(8, 42), Text = "关闭" };
                dateWindow.Controls.AddRange([date, other]);
                dateWindow.Show(grid); other.Focus(); Application.DoEvents();
                using var caption = new Bitmap(date.Width, date.Height);
                date.DrawToBitmap(caption, date.ClientRectangle);
                int surface = 0;
                for (int y = 0; y < caption.Height; y++)
                    for (int x = 0; x < caption.Width; x++)
                        if (caption.GetPixel(x, y).ToArgb() == DashboardStyle.Surface.ToArgb()) surface++;
                Check(!date.ContainsFocus && surface > caption.Width * caption.Height / 2,
                    "The unfocused date entry actually paints a dark surface instead of the white common-control field");
                dateWindow.Close();
            }
            Check(priceGrid.Rows[1].Cells[0].InheritedStyle.BackColor == DashboardStyle.Alternate && priceGrid.Rows[0].Cells[0].InheritedStyle.BackColor == DashboardStyle.Surface,
                "Unselected rows restore their own surface colors after each round trip");
            Check(priceGrid.ColumnHeadersDefaultCellStyle.SelectionBackColor == DashboardStyle.Header
                && priceGrid.ColumnHeadersDefaultCellStyle.BackColor == DashboardStyle.Header,
                "Selecting a cell preserves the continuous table header in either theme");
            Check(Contrast(DashboardStyle.Muted, DashboardStyle.Header) >= 4.5
                && Contrast(DashboardStyle.Subtle, DashboardStyle.Rail) >= 4.5
                && Contrast(Color.White, DashboardStyle.PrimaryFill) >= 4.5,
                "Header labels, sidebar metadata and primary actions remain legible in both themes");
            foreach (Color on in new[] { DashboardStyle.Surface, DashboardStyle.Canvas, DashboardStyle.PillTrack, DashboardStyle.PillActive })
                Check(new[] { DashboardStyle.Ink, DashboardStyle.Muted, DashboardStyle.Subtle }.All(ink => Contrast(ink, on) >= 4.5),
                    $"Body, secondary and small text contrast on {on} in the active theme");
            picker.OpenPicker(); Application.DoEvents();
            Check(picker.ActivePicker!.BackColor == DashboardStyle.Surface && picker.ActivePicker.Width == picker.Width, "Reopened menus use the selected theme and retain exact anchor width");
            picker.ActivePicker.Close();
        }
        grid.Close();
        var granularity = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "时间粒度");
        var cumulative = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token");
        var cumulativeCost = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计API估算");
        bool initialCumulative = cumulative.Checked, initialCost = cumulativeCost.Checked;
        foreach (bool dark in new[] { false, true })
        {
            if (DashboardStyle.IsDark != dark) toggle.PerformClick();
            moreTools.PerformClick();
            granularity.SelectedIndex = 0; cumulative.Checked = initialCumulative; cumulativeCost.Checked = initialCost;
            DashboardTests.Settle(window); Pump(() => !chart.AnimationRunning);
            using (var image = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(image, new Rectangle(Point.Empty, window.Size));
                image.Save(Path.Combine(output, dark ? "dark.png" : "light.png"));
            }
            moreTools.PerformClick();
            granularity.SelectedIndex = 2; cumulative.Checked = true; cumulativeCost.Checked = true;
            DashboardTests.Settle(window); Pump(() => !chart.AnimationRunning);
            using var plot = new Bitmap(chart.Width, chart.Height); chart.DrawToBitmap(plot, chart.ClientRectangle);
            int blue = 0, purple = 0; var plotBox = Rectangle.Round(chart.PlotRectangle);
            for (int y = plotBox.Top; y < plotBox.Bottom; y++) for (int x = plotBox.Left; x < plotBox.Right; x++)
            { Color pixel = plot.GetPixel(x,y); if (pixel.ToArgb() == DashboardStyle.Input.ToArgb()) blue++; if (pixel.ToArgb() == DashboardStyle.Output.ToArgb()) purple++; }
            Check(blue > 100 && purple > 20, "Hourly usage retains filled input/output bars in both themes");
            Check(chart.CumulativeTotals()[^1] == total.Total, "Cumulative endpoints remain exact");
        }
        controls.OfType<Button>().Single(b => b.AccessibleName == "导航：模型分析").PerformClick(); Application.DoEvents();
        Check(chart.ModelStyle == ModelChartStyle.Stacked, "The original stacked-model default is preserved");
        UiMotion.TestEnabled = false; Pump(() => UiMotion.ActiveTransitions == 0);
        using var frame = new Bitmap(chart.Width, chart.Height);
        for (int i = 0; i < 8; i++) chart.DrawToBitmap(frame, chart.ClientRectangle);
        var times = new List<double>();
        for (int i = 0; i < 80; i++) { var watch = Stopwatch.StartNew(); chart.DrawToBitmap(frame, chart.ClientRectangle); times.Add(watch.Elapsed.TotalMilliseconds); }
        times.Sort(); Check(!chart.AnimationRunning && UiMotion.ActiveTransitions == 0, "Settled UI runs no animation timers");
        window.Close();
        using (var reopened = new UsageDashboard(home, area, antigravityHome: agHome))
        {
            reopened.Show(); Pump(() => reopened.LoadedHistory, 20000);
            Check(DashboardStyle.IsDark && reopened.BackColor == DashboardStyle.Ground && reopened.ViewingHome, "A reopened dashboard restores its saved dark theme on the home view");
            using (var homeDark = new Bitmap(reopened.Width, reopened.Height))
            {
                reopened.DrawToBitmap(homeDark, new Rectangle(Point.Empty, reopened.Size));
                homeDark.Save(Path.Combine(output, "home-dark.png"));
            }
            reopened.Close();
        }
        UiMotion.TestEnabled = null; ThemeService.Configure(false);
        File.WriteAllText(Path.Combine(output,"theme-verification.json"), JsonSerializer.Serialize(new {checks, synthetic=true, medianMs=times[40],p95Ms=times[76],frames=80,
            method="Warmed native DrawToBitmap, hourly stacked bars and cumulative curves; not display cadence",designerRoundTrip=false},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"PASS: {checks} theme assertions; cached paint median {times[40]:F2}ms / p95 {times[76]:F2}ms.");
    }

    private static double Contrast(Color a, Color b)
    {
        static double Linear(byte channel) => channel / 255d <= .04045
            ? channel / 255d / 12.92 : Math.Pow((channel / 255d + .055) / 1.055, 2.4);
        static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        double first = Luminance(a), second = Luminance(b);
        return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }
}
