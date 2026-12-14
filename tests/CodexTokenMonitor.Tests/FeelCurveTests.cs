using System.Diagnostics;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class FeelCurveTests
{
    private sealed class MotionProbe : Control
    {
        internal void RebuildHandle() => RecreateHandle();
    }

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why) { checks++; if (!ok) throw new InvalidOperationException("FeelCurve: " + why); }
        void PumpUntil(Func<bool> done, int timeoutMs = 1500)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.ElapsedMilliseconds < timeoutMs) { Application.DoEvents(); Thread.Sleep(4); }
            Application.DoEvents();
        }

        // 1. Cubic-bezier curve contracts
        Check(FeelCurves.Decelerate(0) == 0 && FeelCurves.Decelerate(1) == 1, "Decelerate endpoints");
        Check(FeelCurves.ToastEnter(0) == 0 && FeelCurves.ToastEnter(1) == 1, "ToastEnter endpoints");
        Check(FeelCurves.ToastExit(0) == 0 && FeelCurves.ToastExit(1) == 1, "ToastExit endpoints");
        bool monoDec = true, monoEnter = true, monoExit = true;
        double prevD = -1, prevEn = -1, prevEx = -1;
        for (int i = 0; i <= 50; i++)
        {
            double t = i / 50.0;
            double d = FeelCurves.Decelerate(t), en = FeelCurves.ToastEnter(t), ex = FeelCurves.ToastExit(t);
            monoDec &= d >= prevD; prevD = d;
            monoEnter &= en >= prevEn; prevEn = en;
            monoExit &= ex >= prevEx; prevEx = ex;
        }
        Check(monoDec && monoEnter && monoExit, "All FeelCurve easings are monotonic");
        Check(FeelCurves.Decelerate(0.25) > 0.45 && FeelCurves.ToastEnter(0.3) > 0.6 && FeelCurves.ToastExit(0.5) < 0.4,
            "FeelCurve easings have expected fast-out / snappy-exit shapes");
        Check(FeelCurves.ReturnEase(0) == 0 && FeelCurves.ReturnEase(1) == 1 && FeelCurves.ReturnEase(0.55) > 1.0,
            "UI Moments ReturnEase curve settles with subtle tactile overshoot");
        Check(FeelCurves.OdometerRoll(0) == 0 && FeelCurves.OdometerRoll(1) == 1 && FeelCurves.OdometerRoll(0.5) > 1.0,
            "UI Moments OdometerRoll curve produces crisp reel settle");
        Check(FeelCurves.SpringPop(0) == 0 && FeelCurves.SpringPop(1) == 1 && FeelCurves.SpringPop(0.45) > 1.0,
            "UI Moments SpringPop curve produces lively micro-pop");

        // 1b. Analytical underdamped spring frame-rate invariance & bounded settle (UI Moments interaction.mjs)
        var ud60 = new SpringValue(0, response: .24, tolerance: .00001, damping: .76); ud60.Retarget(100);
        var ud120 = new SpringValue(0, response: .24, tolerance: .00001, damping: .76); ud120.Retarget(100);
        double peakUd = 0;
        for (int i = 0; i < 12; i++) { ud60.Advance(1d / 60); peakUd = Math.Max(peakUd, ud60.Value); }
        for (int i = 0; i < 24; i++) ud120.Advance(1d / 120);
        Check(Math.Abs(ud60.Value - ud120.Value) < .0001 && Math.Abs(ud60.Velocity - ud120.Velocity) < .001,
            "Underdamped spring is frame-rate invariant across 60Hz and 120Hz");
        Check(peakUd is > 100.5 and < 108.0, $"Underdamped spring produces restrained tactile settle (peak={peakUd:F2})");
        for (int i = 0; i < 80; i++) ud60.Advance(1d / 60);
        Check(Math.Abs(ud60.Value - 100) < .001 && ud60.Velocity == 0, "Underdamped spring settles cleanly at target");
        Check(ProfessionalSummary.CanRoll("$0.00", "$0.25") && ProfessionalSummary.CanRoll("12.0 万", "17.0 万"),
            "Compatible readings roll within the same digit slots");
        Check(!ProfessionalSummary.CanRoll("$0.00", "<$0.01") && !ProfessionalSummary.CanRoll("—", "$0.00") &&
            !ProfessionalSummary.CanRoll("9.9 万", "1.1 亿") && !ProfessionalSummary.CanRoll("999", "1,000"),
            "Cost markers, unit changes and digit grouping update without a reel");

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        bool? savedPolicy = UiMotion.TestEnabled;
        bool savedKeyboard = UiMotion.InputIsKeyboard;
        UiMotion.TestEnabled = true;
        UiMotion.InputIsKeyboard = false;
        try
        {
            using var form = new Form { ClientSize = new Size(880, 420), Font = Presentation.TextFont() };

            // 2. Sliding segment pill (Nav Indicator)
            var segments = new ChoiceSegments { Location = new Point(20, 16) };
            segments.Items.AddRange(["全部来源", "会话日志", "实时补采"]);
            segments.SelectedIndex = 0;

            // 3. Sliding rail indicator
            var rail = new RailNavigationPanel { Location = new Point(20, 70), Width = 140 };
            var nav1 = new FluentButton { Text = "用量总览", Rail = true, Navigation = true, Selected = true, Width = 130, Height = 36 };
            var nav2 = new FluentButton { Text = "模型分析", Rail = true, Navigation = true, Width = 130, Height = 36 };
            rail.Controls.AddRange([nav1, nav2]);
            rail.SetActive(nav1, animate: false);

            // 4. Rolling KPI numbers
            var metrics = new MetricsStrip { Professional = true, Dock = DockStyle.None, Location = new Point(180, 70), Size = new Size(660, 96) };
            var firstTotals = new UsageTotals(10, 100_000, 80_000, 20_000, 5_000, 0) { CacheEligibleInput = 100_000, CacheRequests = 10 };
            var secondTotals = new UsageTotals(42, 500_000, 450_000, 50_000, 12_000, 0) { CacheEligibleInput = 500_000, CacheRequests = 42 };
            var firstCost = new CostSummary(1.25m, 10, 0, 0);
            var secondCost = new CostSummary(6.50m, 42, 0, 0);

            // 5. Progressive checkmark checkbox
            var check = new ModernCheckBox { Text = "精确数字", AutoSize = true, Location = new Point(180, 185) };

            // 6. 3-stage morph button
            var refreshBtn = new FluentButton { Text = "更新统计", Primary = true, Symbol = AppSymbol.Refresh, Bounds = new Rectangle(180, 230, 130, 36) };

            // 7. Floating FeelToast
            var toast = new FeelToast();

            // 8. UsageInspector staggered bars + OdometerRateLabel
            var inspector = new UsageInspector { Dock = DockStyle.None, Location = new Point(500, 180), Size = new Size(280, 200) };
            var speedLabel = new OdometerRateLabel { Text = "— tok/s", Location = new Point(340, 230), Size = new Size(128, 28), Font = Presentation.NumberFont(11) };

            form.Controls.AddRange([segments, rail, metrics, check, refreshBtn, toast, inspector, speedLabel]);
            form.Show();
            Application.DoEvents();
            form.Refresh();

            using (var probe = new MotionProbe { Size = new(10, 10) })
            {
                form.Controls.Add(probe);
                bool needsFrames = false;
                int immediateUpdates = 0;
                using var spring = new UiSpring(probe, (_, immediate) => { if (immediate) immediateUpdates++; return needsFrames; });
                spring.Start();
                Check(!spring.Running && UiMotion.ActiveTransitions == 0, "A settled first frame leaves no timer");
                needsFrames = true;
                spring.Start();
                Check(spring.Running, "A moving first frame starts its timer");
                probe.RebuildHandle();
                Check(!spring.Running && UiMotion.ActiveTransitions == 0 && immediateUpdates == 1, "Handle recreation settles and stops the old timer");
                spring.Start();
                UiMotion.InputIsKeyboard = true;
                Check(!spring.Running && UiMotion.ActiveTransitions == 0 && immediateUpdates == 2,
                    "Keyboard takeover settles an already moving control before the next timer message");
                UiMotion.InputIsKeyboard = false;
                spring.Start();
                UiMotion.TestEnabled = false;
                Check(!spring.Running && UiMotion.ActiveTransitions == 0 && immediateUpdates == 3,
                    "Disabling animation immediately settles active springs without another frame");
                UiMotion.TestEnabled = true;
            }

            // Verify initial mount snaps without animating
            Check(segments.HasSlidingPill && !segments.PillMoving, "Segment pill snaps on initial mount");
            Check(rail.HasIndicator && Math.Abs(rail.IndicatorCenterY - (nav1.Top + nav1.Height / 2f)) < 1f, "Rail indicator snaps on initial mount");
            metrics.Totals = firstTotals; metrics.SetPresentation(true, firstCost);
            inspector.SetPreparedData(firstTotals, [("gpt-6.1-sol", 80_000m), ("gemini-4-neon", 20_000m)], true, "初始");
            Check(!inspector.BarsAnimating && UiMotion.ActiveTransitions == 0, "First presentation produces zero idle animations");

            // Segment pill glide + mid-flight retarget
            segments.SelectedIndex = 2;
            Check(segments.PillMoving, "Segment selection change starts sliding pill");
            RectangleF beforeRebind = segments.PillBounds;
            segments.SelectedIndex = 2;
            segments.PerformLayout();
            Check(segments.PillMoving && segments.PillBounds == beforeRebind, "Rebinding the current selection during layout preserves the in-flight position");
            Application.DoEvents(); Thread.Sleep(20);
            segments.SelectedIndex = 1;
            PumpUntil(() => !segments.PillMoving);
            Check(!segments.PillMoving && Math.Abs(segments.PillBounds.X - segments.Controls[1].Left) < 1.5f
                && Math.Abs(segments.PillBounds.Width - segments.Controls[1].Width) < 1.5f,
                "Mid-flight retargeted segment pill settles exactly on final item");

            // Segment keyboard & reduced-motion snap
            UiMotion.InputIsKeyboard = true;
            segments.SelectedIndex = 2;
            Check(!segments.PillMoving && Math.Abs(segments.PillBounds.X - segments.Controls[2].Left) < 1.5f, "Keyboard segment switch snaps immediately");
            UiMotion.InputIsKeyboard = false;

            // Rail indicator glide
            rail.SetActive(nav2, animate: true);
            PumpUntil(() => UiMotion.ActiveTransitions == 0);
            Check(Math.Abs(rail.IndicatorCenterY - (nav2.Top + nav2.Height / 2f)) < 1.5f, "Rail indicator glides to second nav button and settles");

            // KPI rolling numbers
            metrics.Totals = secondTotals; metrics.SetPresentation(true, secondCost);
            Check(UiMotion.ActiveTransitions > 0, "KPI change starts rolling number transition");
            Check(metrics.Totals.Total == secondTotals.Total && metrics.AccessibleDescription!.Contains("550,000"),
                "Exact totals and accessibility description update immediately during rolling");
            PumpUntil(() => UiMotion.ActiveTransitions == 0);
            Check(UiMotion.ActiveTransitions == 0, "KPI rolling numbers settle cleanly");

            // Format toggle must not trigger rolling
            metrics.SetPresentation(false, secondCost);
            Check(UiMotion.ActiveTransitions == 0, "Format-only toggle does not trigger rolling animation");

            // Checkbox progressive checkmark
            check.Checked = true;
            Check(UiMotion.ActiveTransitions > 0, "Checkbox toggle starts progressive checkmark transition");
            PumpUntil(() => UiMotion.ActiveTransitions == 0);
            Check(UiMotion.ActiveTransitions == 0, "Checkbox settles cleanly");

            // 3-stage refresh button morph
            refreshBtn.SetActionState(ButtonActionState.Busy);
            Check(refreshBtn.Text == "更新统计" && refreshBtn.AnimationRunning, "Busy morph keeps canonical Button.Text and spins");
            refreshBtn.SetActionState(ButtonActionState.Done, doneHold: 0.14);
            Check(refreshBtn.Text == "更新统计" && refreshBtn.AnimationRunning, "Done morph shows confirmation state while keeping canonical Button.Text");
            PumpUntil(() => !refreshBtn.AnimationRunning, 1500);
            Check(!refreshBtn.AnimationRunning && UiMotion.ActiveTransitions == 0, "Done morph automatically returns to idle with zero timers");

            // FeelToast asymmetric enter/hold/exit
            toast.ShowMessage("已重置筛选条件");
            Check(toast.Visible && UiMotion.ActiveTransitions > 0, "Toast appears and starts enter animation");
            PumpUntil(() => false, 260); // reach Holding phase
            toast.PerformClickForTest();
            PumpUntil(() => !toast.Visible, 800);
            Check(!toast.Visible && UiMotion.ActiveTransitions == 0, "Toast exits cleanly on click and releases timer");

            // Inspector staggered bars + OdometerRateLabel rolling
            inspector.SetPreparedData(secondTotals, [("gpt-6.1-sol", 250_000m), ("gemini-4-neon", 300_000m)], true, "切换");
            Check(inspector.BarsAnimating, "Inspector share change starts staggered spring bar transition");
            PumpUntil(() => !inspector.BarsAnimating, 1500);
            Check(!inspector.BarsAnimating && inspector.DisplayedTotal == secondTotals.Total, "Inspector bars settle with exact totals");

            speedLabel.UpdateRate(88.5, "88.50 tok/s", streaming: false);
            Check(speedLabel.Rolling && speedLabel.Text == "88.50 tok/s", "Speed label rolls digits while exposing exact text immediately");
            PumpUntil(() => !speedLabel.Rolling, 1500);
            Check(!speedLabel.Rolling && UiMotion.ActiveTransitions == 0, "Idle speed label settles with zero timers");
            speedLabel.UpdateRate(188.5, "188.50 tok/s", streaming: false);
            Check(!speedLabel.Rolling && UiMotion.ActiveTransitions == 0, "Speed digit count changes update without rolling into the unit");
            speedLabel.UpdateRate(188.5, "188.50 tok/s", streaming: true);
            Check(UiMotion.ActiveTransitions == 1, "Only one timer drives the streaming indicator");
            form.Hide();
            Check(UiMotion.ActiveTransitions == 0, "Hiding stops the streaming timer immediately");
            form.Show();
            speedLabel.UpdateRate(188.5, "188.50 tok/s", streaming: true);
            Check(UiMotion.ActiveTransitions == 1, "The next visible streaming reading resumes the status indicator");
            speedLabel.UpdateRate(188.5, "188.50 tok/s", streaming: false);
            Check(UiMotion.ActiveTransitions == 0, "The end of streaming leaves no timer");

            // Reduced motion check
            UiMotion.TestEnabled = false;
            segments.SelectedIndex = 0;
            rail.SetActive(nav1, animate: true);
            metrics.Totals = firstTotals; metrics.SetPresentation(true, firstCost);
            inspector.SetPreparedData(firstTotals, [("gpt-6.1-sol", 80_000m), ("gemini-4-neon", 20_000m)], true, "减动效");
            speedLabel.UpdateRate(42.0, "42.00 tok/s", streaming: true);
            check.Checked = false;
            Check(UiMotion.ActiveTransitions == 0, "Reduced motion snaps every FeelCurve control immediately");

            using (var flyout = new DashboardOptionsFlyout(form, refreshBtn))
            {
                flyout.Controls.Add(new Button { Text = "筛选选项", AutoSize = true });
                Rectangle firstVisible = Rectangle.Empty;
                flyout.VisibleChanged += (_, _) => { if (flyout.Visible) firstVisible = flyout.Bounds; };
                flyout.Open();
                Check(firstVisible == flyout.Bounds && firstVisible.Left > refreshBtn.Right &&
                    form.ClientRectangle.Contains(firstVisible), "The very first visible flyout bounds are anchored and on screen");
                flyout.Dismiss(restoreFocus: true);
                Check(!flyout.Visible && refreshBtn.Focused, "Dismissing the filter returns focus without a closing animation");
            }

            form.Close();
            Application.DoEvents();
            Check(UiMotion.ActiveTransitions == 0, "Closing FeelCurve test scene leaves zero active timers");
        }
        finally
        {
            UiMotion.TestEnabled = savedPolicy;
            UiMotion.InputIsKeyboard = savedKeyboard;
        }
        Console.WriteLine($"PASS: {checks} FeelCurve interaction assertions (bezier solver, sliding pill/rail, rolling KPIs, progressive check, 3-stage morph, asymmetric toast, reduced motion).");
    }
}
