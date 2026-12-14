using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class ProfessionalUiTests
{
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var item in Descendants(child)) yield return item; } }
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Professional UI: " + why); }
        void Pump(Func<bool> done, int timeout = 1200)
        { var until = DateTime.UtcNow.AddMilliseconds(timeout); while (!done() && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(4); } Application.DoEvents(); }
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        bool? savedPolicy = UiMotion.TestEnabled; bool savedInput = UiMotion.InputIsKeyboard;
        UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
        string area = Path.Combine(root, "artifacts/tests/professional-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (int dpi in new[] { 96, 120, 144 })
            {
                float scale = dpi / 96f;
                var track = new RectangleF(4, 4, 96 * scale, 6 * scale);
                using var bitmap = new Bitmap((int)track.Right + 4, (int)track.Bottom + 4);
                bitmap.SetResolution(dpi, dpi);
                using var g = Graphics.FromImage(bitmap);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int centerY = (int)(track.Top + track.Height / 2);
                foreach (float pct in new[] { 0f, .005f, .2f, 6.6f, 50.7f, 100f })
                {
                    g.Clear(Color.Black);
                    FluentGeometry.FillShare(g, Brushes.White, track, pct);
                    // Sum fractional pixel coverage so antialiasing does not change the width assertion.
                    double painted = Enumerable.Range(0, bitmap.Width).Sum(x => bitmap.GetPixel(x, centerY).R / 255d);
                    double target = pct == 0 ? 0 : Math.Max(1, track.Width * pct / 100);
                    Check(pct == 0 ? painted == 0 : painted > 0 && Math.Abs(painted - target) <= 1.25,
                        $"Rendered {pct}% share at {dpi} DPI has {painted:F2}px of fill (expected {target:F2}px)");
                }
            }
            UsageEntry[] Entries(long factor) => Enumerable.Range(0, 7).Select(i => new UsageEntry("r" + i, "main", null, "主会话",
                DateTimeOffset.Parse("2026-10-22T12:00:00+08:00").AddDays(i).ToUnixTimeMilliseconds(),
                "gpt-6.1-sol", @"D:\demo", factor * (i + 1), factor * i, factor * (8 - i) / 10, 0, "synthetic")).ToArray();
            var first = Entries(10_000); var second = Entries(30_000);
            var firstDays = HistoryQuery.Daily(first, "2026-10-22", "2026-10-28");
            var secondDays = HistoryQuery.Daily(second, "2026-10-22", "2026-10-28");
            using (var form = new Form { ClientSize = new Size(950, 430) })
            using (var chart = new UsageTrend { Dock = DockStyle.Fill, Professional = true, BucketHours = 0 })
            {
                chart.SetDays(firstDays, first); form.Controls.Add(chart); form.Show(); Application.DoEvents(); form.Refresh();
                Check(!chart.AnimationRunning, "The first visible dataset appears immediately");
                chart.SetDays(secondDays, second);
                Check(chart.AnimationRunning, "A changed visible dataset starts a bounded transition");
                int beats = 0; using var heartbeat = new System.Windows.Forms.Timer { Interval = 10 };
                heartbeat.Tick += (_, _) => beats++; heartbeat.Start();
                Pump(() => !chart.AnimationRunning);
                Check(chart.MotionFrames >= 2 && beats >= 2, "Real intermediate frames and UI messages occur during the transition");
                Check(chart.CumulativeTotals()[^1] == UsageTotals.Of(second).Total, "Animation never changes scoped accounting");
                for (int i = 0; i < 8; i++) chart.SetDays(i % 2 == 0 ? firstDays : secondDays, i % 2 == 0 ? first : second);
                Pump(() => !chart.AnimationRunning);
                Check(!chart.AnimationRunning && chart.CumulativeTotals()[^1] == UsageTotals.Of(second).Total, "Rapid changes replace the target instead of queuing animations");
                int settled = chart.MotionFrames; Pump(() => false, 70);
                Check(chart.MotionFrames == settled && UiMotion.ActiveTransitions == 0, "A settled chart has no active animation timer");
                UiMotion.InputIsKeyboard = true; chart.SetDays(firstDays, first);
                Check(!chart.AnimationRunning, "Keyboard-initiated changes are immediate");
                UiMotion.InputIsKeyboard = false; UiMotion.TestEnabled = false; chart.SetDays(secondDays, second);
                Check(!chart.AnimationRunning, "Reduced-motion policy settles immediately");
                UiMotion.TestEnabled = true; chart.SetDays(firstDays, first); form.Hide(); Application.DoEvents();
                Check(!chart.AnimationRunning && UiMotion.ActiveTransitions == 0, $"Hiding the owner stops its transition (running={chart.AnimationRunning}, active={UiMotion.ActiveTransitions}, visible={chart.Visible})");
                form.Show(); Application.DoEvents(); chart.SetDays(secondDays, second);
                form.WindowState = FormWindowState.Minimized; Application.DoEvents();
                Check(!chart.AnimationRunning && UiMotion.ActiveTransitions == 0, "Minimizing a still-visible native form stops its transitions");
                form.WindowState = FormWindowState.Normal; Application.DoEvents(); form.Refresh(); chart.SetDays(firstDays, first);
                Check(chart.AnimationRunning, "A restored native form can animate new data again");
                chart.Cumulative = true; form.Refresh();
                chart.SetDays(secondDays, second);
                chart.SetDays(firstDays, first);
                Check(chart.SceneRunning && chart.SceneValue == 0 && chart.CumulativeTotals()[^1] == UsageTotals.Of(first).Total,
                    "Two commits before the first paint preserve the last visible frame and expose the latest totals immediately");
                form.Hide();
                Check(!chart.SceneRunning && UiMotion.ActiveTransitions == 0, "Hiding before the first paint releases the pending scene");
                form.Show(); Application.DoEvents(); form.Refresh(); chart.SetDays(secondDays, second);
                Check(chart.SceneRunning, "A restored cumulative chart retains an unpainted transition origin");
                form.WindowState = FormWindowState.Minimized;
                Check(!chart.SceneRunning && UiMotion.ActiveTransitions == 0, "Minimizing before the first paint releases the pending scene");
                form.WindowState = FormWindowState.Normal;
                form.Show(); Application.DoEvents(); form.Refresh(); chart.SetDays(secondDays, second); form.Refresh();
                chart.Dispose(); Application.DoEvents();
                Check(UiMotion.ActiveTransitions == 0, "Disposing an animating chart releases its timer");
                form.Close();
            }
            using (var host = new Form { ClientSize = new Size(460, 260) })
            using (var motionPane = new UsageInspector())
            {
                host.Controls.Add(motionPane); host.Show(); host.Refresh();
                UiMotion.InputIsKeyboard = false;
                var total = new UsageTotals(2, 100, 0, 0, 0, 0);
                motionPane.SetPreparedData(total, [("A", 80), ("B", 20)], true, "");
                motionPane.SetPreparedData(total, [("B", 60), ("A", 40)], true, "");
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var field = typeof(UsageInspector).GetField("shares", flags)!;
                var shares = (SpringValue[])field.GetValue(motionPane)!;
                Check(shares[0].Value == 20 && shares[0].Target == 60 && shares[1].Value == 80 && shares[1].Target == 40,
                    "A model that changes rank starts at its own rendered share");
                Pump(() => shares[0].Velocity > 0);
                double shown = shares[0].Value, speed = shares[0].Velocity;
                motionPane.SetPreparedData(total, [("B", 55), ("A", 45)], true, "");
                var next = (SpringValue[])field.GetValue(motionPane)!;
                Check(next[0].Value == shown && next[0].Velocity == speed && speed > 0 && next[0].Target == 55,
                    "A new filter retargets the moving bar without resetting its position or velocity");
                motionPane.SetFormat(false);
                Check(!motionPane.BarsAnimating && next[0].Value == 55, "A formatting-only action snaps exact shares");
                host.Close();
            }
            using (var form = new Form { ClientSize = new Size(500, 330) })
            using (var picker = new SearchableComboBox { Location = new Point(20, 20), Width = 300, DropDownStyle = ComboBoxStyle.DropDownList })
            {
                picker.Items.AddRange(Enumerable.Range(0, 30).Select(i => (object)("项目 " + i)).ToArray()); picker.SelectedIndex = 0;
                form.Controls.Add(picker); form.Show(); Application.DoEvents(); UiMotion.InputIsKeyboard = false;
                picker.OpenPicker(); var popup = picker.ActivePicker!;
                var openedBounds = popup.Bounds;
                Check(popup.Opacity == 1 && popup.Visible && !popup.AllowTransparency && !popup.DropShadowEnabled, "A mouse-opened searchable picker appears as one opaque surface without a separate shadow");
                Pump(() => false, 70);
                Check(popup.Bounds == openedBounds && UiMotion.ActiveTransitions == 0, "The open picker keeps fixed native bounds and schedules no idle reveal work");
                popup.Close(); picker.OpenPicker(false);
                Check(popup.Opacity == 1, "A keyboard-opened picker is fully visible immediately");
                popup.Close(); picker.OpenPicker(); picker.Dispose(); Application.DoEvents();
                Check(popup.IsDisposed && UiMotion.ActiveTransitions == 0, "Disposing an open picker preserves safe native ownership");
                form.Close();
            }
            using (var sidebar = new MetricsStrip { Professional = true, CardGrid = true, Size = new Size(310, 145) })
            {
                var total = UsageTotals.Of(first);
                var plan = new SubscriptionPlan("one", "Plus", 20m, "2026-10-01", 1, null, true, "Codex");
                var cycle = SubscriptionTracker.CurrentCycle(plan, new DateOnly(2026, 10, 22));
                sidebar.Totals = total;
                sidebar.SetPresentation(false, CostSummary.Empty);
                sidebar.SetSubscriptions([new(plan, cycle, total, CostSummary.Empty, 22, 9),
                    new(plan with { Name = "AI Pro" }, cycle, total, CostSummary.Empty, 22, 9)], false);
                using var frame = new Bitmap(sidebar.Width, sidebar.Height);
                sidebar.DrawToBitmap(frame, sidebar.ClientRectangle);
                int ground = DashboardStyle.Ground.ToArgb();
                Check(Enumerable.Range(0, frame.Height).All(y => frame.GetPixel(0, y).ToArgb() == ground
                    && frame.GetPixel(frame.Width - 1, y).ToArgb() == ground), "Sidebar paints an open summary with clear text margins");
                int badgeInk = DashboardStyle.AccentTint.ToArgb();
                var badgePixels = Enumerable.Range(0, frame.Width).Where(x =>
                    Enumerable.Range(72, 24).Any(y => frame.GetPixel(x, y).ToArgb() == badgeInk)).ToArray();
                Check(badgePixels.Length > 40, "The subscription badges are visibly painted between fee and cache rows");
                int clicks = 0;
                sidebar.CostCardClicked += () => clicks++;
                var click = typeof(Control).GetMethod("OnMouseClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                void ClickAt(int x, int y) => click.Invoke(sidebar, [new MouseEventArgs(MouseButtons.Left, 1, x, y, 0)]);
                ClickAt(14, 55); ClickAt(badgePixels[^1], 85);
                Check(clicks == 2, "Both the fee label and its badge line open the subscription detail");
                ClickAt(295, 15); ClickAt(295, 110); ClickAt(295, 135);
                Check(clicks == 2, "Token, cache and request rows retain their own hit targets");

                sidebar.Size = sidebar.LogicalToDeviceUnits(new Size(380, 182));
                ClickAt(sidebar.Width / 4, sidebar.Height / 4);
                ClickAt(sidebar.Width / 4, 3 * sidebar.Height / 4);
                ClickAt(3 * sidebar.Width / 4, 3 * sidebar.Height / 4);
                Check(clicks == 2, "The three non-fee cells in the wide summary keep their own hit targets");
                ClickAt(3 * sidebar.Width / 4, sidebar.Height / 4);
                Check(clicks == 3, "The upper-right fee cell opens subscription details in the wide two-column summary");

                foreach (int dpi in new[] { 96, 120, 144 })
                {
                    float scale = dpi / 96f;
                    using var wide = new Bitmap((int)(380 * scale), (int)(182 * scale));
                    wide.SetResolution(dpi, dpi);
                    using var graphics = Graphics.FromImage(wide);
                    ProfessionalSummary.PaintSidebar(graphics, new Rectangle(Point.Empty, wide.Size), total, CostSummary.Empty, false,
                        -1, null, 1, [1, 1, 1, 1], [("GPT Plus 1.2×", true)], DashboardStyle.Surface);
                    int badgeSamples = 0;
                    bool feeCellOnly = true;
                    for (int y = 0; y < wide.Height; y += 2)
                    for (int x = 0; x < wide.Width; x += 2)
                    {
                        if (wide.GetPixel(x, y).ToArgb() != DashboardStyle.SuccessTint.ToArgb()) continue;
                        badgeSamples++;
                        feeCellOnly &= x > wide.Width / 2 && y < wide.Height * .58;
                    }
                    Check(badgeSamples > 30 && feeCellOnly && wide.GetPixel(0, 0).ToArgb() == DashboardStyle.Surface.ToArgb(),
                        $"The fee badge fits inside the upper-right cell on the shared island at {dpi} DPI");
                }
            }
            string home = Path.Combine(area, "home"); Directory.CreateDirectory(Path.Combine(home, "sessions"));
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            UsageEntry[] rows = [new("one", "one", null, "主会话", now, "gpt-6.1-sol", @"D:\demo", 8_718_517_498, 8_289_348_608, 33_065_641, 11_292_253, "synthetic"),
                new("two", "two", null, "子智能体", now, "gpt-6-astra", @"D:\second", 120_000, 110_000, 800, 300, "synthetic")];
            using (var pane = new UsageInspector { EmbeddedInCard = true })
            {
                pane.SetPreparedData(UsageTotals.Of(rows), [("gpt-6.1-sol", 6_000_000_000m), ("gemini-4-neon", 2_000_000_000m),
                    ("gpt-6-astra", 500_000_000m), ("其他模型", 251_703_939m)], false, "筛选范围");
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                foreach (var (width, height, dpi) in new[] { (378, 330, 96), (378, 150, 96), (378, 230, 144) })
                {
                    pane.Size = new Size(width, height);
                    using var frame = new Bitmap(width, height); frame.SetResolution(dpi, dpi);
                    using var g = Graphics.FromImage(frame);
                    using var paint = new PaintEventArgs(g, pane.ClientRectangle);
                    typeof(UsageInspector).GetMethod("OnPaint", flags)!.Invoke(pane, [paint]);
                    var areas = (List<(RectangleF Bounds, string Tip)>)typeof(UsageInspector).GetField("hitAreas", flags)!.GetValue(pane)!;
                    Check(areas.Count == 8 && areas.All(a => ((RectangleF)pane.ClientRectangle).Contains(a.Bounds))
                        && areas.SelectMany((a, i) => areas.Skip(i + 1).Select(b => RectangleF.Intersect(a.Bounds, b.Bounds)))
                            .All(overlap => overlap.Width <= .01f || overlap.Height <= .01f),
                        $"All 4 model shares and 4 token details have separate visible hover rows at {width}×{height}/{dpi} DPI");
                    if (height == 330)
                    {
                        Check(areas.Take(4).All(a => a.Bounds.Width > width * .80f && a.Bounds.Height >= 30)
                            && areas[7].Bounds.Bottom > height * .80f && areas[4].Tip.Contains("8,718,637,498"),
                            "A tall sidebar uses its full width and height for model ranks and retains the exact input value");
                    }
                }
            }
            using (var store = new UsageStore(area)) store.ReplaceFile("fixture.jsonl", "synthetic", new(rows, new()));
            using var window = new UsageDashboard(home, area); window.Show(); Pump(() => window.LoadedHistory, 20_000);
            Check(window.LoadedHistory, "The native professional dashboard loads retained records");
            Check(window.ViewingHome && Descendants(window).OfType<HomeOverviewSurface>().Single().Visible,
                "Default launch opens on the minimalist Warm Stone home overview");
            window.OpenDailyDetails(); Application.DoEvents();
            var controls = Descendants(window).ToArray(); var metrics = controls.OfType<MetricsStrip>().Single(); var inspector = controls.OfType<UsageInspector>().Single();
            var chartOptions = controls.OfType<Button>().Single(b => b.AccessibleName == "图表选项");
            var composition = controls.OfType<CheckBox>().Single(c => c.Text == "用量构成");
            var cumulative = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token");
            var cumulativeCost = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计API估算");
            Check(composition.Checked && cumulative.Checked && cumulativeCost.Checked && !composition.Visible,
                "Cumulative curves and composition are enabled by default while secondary option toggles stay collapsed");
            window.Size = new Size(1440, 940); Application.DoEvents();
            Check(metrics.Professional && inspector.Visible && inspector.EmbeddedInCard && inspector.DisplayedTotal == metrics.Totals.Total && inspector.ModelCount == 2,
                "Wide screen shows the unified card inspector by default using the same filtered scope as the primary summary");
            chartOptions.PerformClick(); Application.DoEvents();
            Check(composition.Visible, "The chart disclosure exposes composition");
            composition.Checked = false; Application.DoEvents();
            Check(!inspector.Visible, "Unchecking composition hides the inspector");
            composition.Checked = true;
            chartOptions.PerformClick(); Application.DoEvents();
            Check(inspector.Visible, "Re-checking composition restores the inspector");
            var project = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "项目"); project.SelectedIndex = 1; DashboardTests.Settle(window);
            Check(inspector.DisplayedTotal == metrics.Totals.Total && metrics.Totals.Requests == 1, "Filtering updates both summary and composition");
            project.SelectedIndex = 0; DashboardTests.Settle(window);
            var exact = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示精确数字");
            foreach (int width in new[] { 1060, 1280, 1920 })
            {
                window.Size = new Size(width, 940); Application.DoEvents();
                using var image = new Bitmap(metrics.Width, metrics.Height);
                exact.Checked = false; metrics.DrawToBitmap(image, metrics.ClientRectangle); float compactSize = metrics.RenderedValuePointSize;
                exact.Checked = true; metrics.DrawToBitmap(image, metrics.ClientRectangle);
                Check(compactSize == metrics.RenderedValuePointSize && compactSize >= 11, $"Primary numbers keep their size across format changes at {width}px");
            }
            window.Size = new Size(1060, 720); Application.DoEvents();
            Check(!inspector.Visible && metrics.DetailRow && metrics.AccessibleDescription!.Contains("8,718,637,498"), "A collapsed inspector retains secondary values and exact accessible accounting");
            window.Close(); Application.DoEvents();
            Check(UiMotion.ActiveTransitions == 0, $"Closing the dashboard leaves no animation timers alive (active={UiMotion.ActiveTransitions}, disposed={window.IsDisposed})");
        }
        finally
        {
            UiMotion.TestEnabled = savedPolicy; UiMotion.InputIsKeyboard = savedInput;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(area)) Directory.Delete(area, recursive: true);
        }
        Console.WriteLine($"PASS: {checks} professional UI assertions (native motion, interruption, reduced motion, ownership, filtered inspector, exact typography and narrow layout).");
    }
}
