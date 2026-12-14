using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class AppleMotionTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    private sealed class ProbeButton : FluentButton
    {
        internal void Press() => OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 12, 12, 0));
        internal void Hover() => OnMouseEnter(EventArgs.Empty);
        internal void MoveInside() => OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, 30, 16, 0));
        internal void CancelPress() { Capture = false; OnMouseCaptureChanged(EventArgs.Empty); }
    }

    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool result, string why) { checks++; if (!result) throw new InvalidOperationException("Apple motion: " + why); }
        void Pump(int milliseconds)
        { var clock = Stopwatch.StartNew(); while (clock.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(3); } Application.DoEvents(); }
        void WaitForRest(FluentButton target)
        { var clock = Stopwatch.StartNew(); while (target.AnimationRunning && clock.ElapsedMilliseconds < 1200) { Application.DoEvents(); Thread.Sleep(3); } Application.DoEvents(); }
        var moving = new SpringValue(0, tolerance: .000001); moving.Retarget(100);
        bool monotonic = true; double previous = 0;
        for (int i = 0; i < 100; i++) { moving.Advance(.01); monotonic &= moving.Value >= previous && moving.Value <= 100; previous = moving.Value; }
        Check(monotonic && Math.Abs(moving.Value - 100) < .001, "A resting critical spring approaches without decorative bounce");

        var slowFrames = new SpringValue(0, tolerance: .000001); slowFrames.Retarget(100);
        var fastFrames = new SpringValue(0, tolerance: .000001); fastFrames.Retarget(100);
        for (int i = 0; i < 15; i++) slowFrames.Advance(1d / 60);
        for (int i = 0; i < 30; i++) fastFrames.Advance(1d / 120);
        Check(Math.Abs(slowFrames.Value - fastFrames.Value) < .000001 && Math.Abs(slowFrames.Velocity - fastFrames.Velocity) < .000001,
            "Equal wall time gives the same motion at different frame rates");

        var reverse = new SpringValue(0); reverse.Retarget(100); reverse.Advance(.06);
        double position = reverse.Value, velocity = reverse.Velocity; reverse.Retarget(0);
        Check(reverse.Value == position && reverse.Velocity == velocity && velocity > 0, "Retarget preserves the visible value and signed velocity");
        reverse.Advance(.001);
        Check(reverse.Value > position && reverse.Velocity > 0, "Reversal decelerates existing momentum instead of hitting a brick wall");
        for (int i = 0; i < 80; i++) reverse.Advance(.01);
        Check(reverse.Value == 0 && reverse.Velocity == 0, "A reversed spring settles exactly and releases its velocity");
        reverse.Retarget(100); reverse.Advance(.03); reverse.Retarget(17); reverse.Advance(0, true);
        Check(reverse.Value == 17 && reverse.Velocity == 0, "Immediate accessibility feedback clears motion at the requested value");
        var stalled = new SpringValue(0); stalled.Retarget(100); stalled.Advance(20);
        Check(double.IsFinite(stalled.Value) && double.IsFinite(stalled.Velocity) && Math.Abs(stalled.Value - 100) < .0001,
            "A delayed UI tick settles stably without integration explosions");

        var bounds = new SpringBounds(new RectangleF(0, 10, 30, 40)); bounds.Retarget(new(100, 10, 30, 40)); bounds.Advance(.08, false);
        Check(bounds.Value.X is > 0 and < 100 && bounds.Value.Y == 10 && bounds.Value.Size == new SizeF(30, 40),
            "Horizontal motion leaves independent axes and dimensions unchanged");
        var color = new SpringColor(Color.Red); bool validColors = true;
        for (int i = 0; i < 100; i++) { color.Retarget(i % 2 == 0 ? Color.Blue : Color.Red); color.Advance(.007, false); validColors &= color.Value.A == 255; }
        Check(validColors, "Rapid color reversals remain valid visible colors");

        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        bool? policy = UiMotion.TestEnabled; bool keyboard = UiMotion.InputIsKeyboard; Point cursor = Cursor.Position;
        UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
        try
        {
            using var form = new Form { ClientSize = new Size(470, 160), Font = Presentation.TextFont() };
            using var button = new ProbeButton { Text = "更新统计", Primary = true, Bounds = new Rectangle(20, 45, 140, 38) };
            form.Controls.Add(button); form.Show(); form.Activate(); Application.DoEvents(); form.Refresh();
            int clicks = 0; button.Click += (_, _) => clicks++;
            button.Press();
            Color pressed = button.DisplayedFill;
            Color idle = DashboardStyle.PrimaryFill;
            Check(pressed.GetBrightness() < idle.GetBrightness() && Math.Abs(pressed.GetHue() - idle.GetHue()) < 2
                && !button.AnimationRunning && clicks == 0, "Pointer-down immediately deepens the primary color without committing the action");
            button.CancelPress();
            Check(clicks == 0, "The capture-cancellation event does not commit an action");
            SendMessage(button.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero);
            Check(clicks == 1, "The native button command invokes the action exactly once without global cursor assumptions");
            WaitForRest(button); UiMotion.InputIsKeyboard = false; button.Hover();
            Check(button.AnimationRunning, "A hover target starts an interruptible feedback spring");
            Pump(20); button.Press();
            Check(button.DisplayedFill == pressed && !button.AnimationRunning, "A press interrupts an unfinished release at the exact pressed fill");
            button.CancelPress(); WaitForRest(button);
            Color hover = button.DisplayedFill;
            Check(clicks == 1 && hover.GetBrightness() > pressed.GetBrightness() && hover.GetBrightness() < idle.GetBrightness()
                && Math.Abs(hover.GetHue() - idle.GetHue()) < 2 && !button.AnimationRunning && UiMotion.ActiveTransitions == 0,
                "Cancelling capture restores the distinct primary hover tone, commits nothing and releases all feedback timers");
            int redraws = 0;
            button.Invalidated += (_, _) => redraws++;
            button.MoveInside();
            Check(redraws == 0, "Moving inside the settled hover area requires no repaint");
            UiMotion.TestEnabled = false;
            button.Press(); button.CancelPress();
            SendMessage(button.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero);
            Check(!button.AnimationRunning && clicks == 2, "Reduced motion preserves immediate feedback and normal actions");

            using var toast = new FeelToast();
            form.Controls.Add(toast);
            toast.ShowMessage("导出完成");
            Check(toast.Visible && toast.AccessibleDescription == "导出完成" && UiMotion.ActiveTransitions == 0,
                "Reduced motion exposes the toast immediately without a frame timer");
            toast.PerformClickForTest();
            Check(!toast.Visible && UiMotion.ActiveTransitions == 0, "Static toast dismisses immediately");
            button.SetActionState(ButtonActionState.Done, doneHold: .10);
            Check(button.DisplayedLabel == "已更新" && !button.AnimationRunning && button.Text == "更新统计",
                "Static completion remains readable while retaining the automation label");
            Pump(190);
            Check(button.DisplayedLabel == "更新统计", "Static completion expires without requiring animation frames");

            UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
            button.SetActionState(ButtonActionState.Busy);
            button.SetActionState(ButtonActionState.Done, doneHold: 1);
            Check(button.DisplayedLabel == "更新统计", "Rapid completion cannot flash an unpresented busy label");
            Pump(420);
            Check(button.DisplayedLabel == "已更新" && !button.AnimationRunning,
                "The done caption is stable with no animation frames during the acknowledgement delay");
            button.SetActionState(ButtonActionState.Idle);
            WaitForRest(button);
            toast.ShowMessage("保存成功");
            Pump(310);
            Check(toast.Visible && UiMotion.ActiveTransitions == 0, "A visible toast holds without a frame timer");
            toast.PerformClickForTest();
            Pump(50);
            int interruptedTop = toast.Top;
            toast.ShowMessage("已保存更改");
            Check(toast.Visible && toast.Top == interruptedTop, "Replacing an exiting toast preserves its current position");
            form.Hide(); form.Show();
            Check(!toast.Visible && UiMotion.ActiveTransitions == 0, "Hiding the owner clears transient feedback");
            form.Close(); Application.DoEvents();
            Check(UiMotion.ActiveTransitions == 0, "Closing the native interaction scene leaves no timer alive");

            UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
            using var scene = new Form { ClientSize = new Size(760, 360), Font = Presentation.TextFont(), Text = "Synthetic native motion" };
            using var chart = new UsageTrend { Dock = DockStyle.Fill, Professional = true, BucketHours = 0, Cumulative = true };
            UsageEntry[] Rows(bool reverse) => Enumerable.Range(0, 7).Select(i =>
            {
                long amount = (reverse ? 7 - i : i + 1) * 12_000;
                return new UsageEntry("r" + i, "main", null, "主会话", DateTimeOffset.Parse("2026-10-22T12:00:00+08:00").AddDays(i).ToUnixTimeMilliseconds(),
                    "gpt-6.1-sol", @"D:\demo", amount, amount * 9 / 10, amount / 8, 0, "synthetic");
            }).ToArray();
            var initial = Rows(false); var next = Rows(true);
            chart.SetDays(HistoryQuery.Daily(initial, "2026-10-22", "2026-10-28"), initial);
            Cursor.Position = new Point(Screen.PrimaryScreen!.WorkingArea.Left + 2, Screen.PrimaryScreen.WorkingArea.Top + 2);
            scene.Controls.Add(chart); scene.Show(); Application.DoEvents(); scene.Refresh();
            chart.SetDays(HistoryQuery.Daily(next, "2026-10-22", "2026-10-28"), next);
            var captured = new List<(Bitmap Image, int Milliseconds)>(); var clock = Stopwatch.StartNew();
            try
            {
                foreach (int at in Enumerable.Range(0, 26).Select(i => i * 16))
                {
                    if (at > clock.ElapsedMilliseconds) Pump(at - (int)clock.ElapsedMilliseconds);
                    var image = new Bitmap(scene.ClientSize.Width, scene.ClientSize.Height);
                    chart.DrawToBitmap(image, chart.ClientRectangle);
                    captured.Add((image, (int)clock.ElapsedMilliseconds));
                }
                int changedPixels = 0;
                for (int y = 80; y < 290; y += 4) for (int x = 100; x < 680; x += 4)
                    if (captured[0].Image.GetPixel(x, y) != captured[3].Image.GetPixel(x, y)) changedPixels++;
                Check(changedPixels > 10 && chart.SceneFrames >= 3 && chart.IntermediateScenePaints > 0,
                    "Native cumulative-chart transitions contain changing intermediate frames without interpolating the target statistics");
                Pump(300);
                Check(!chart.AnimationRunning && chart.CumulativeTotals()[^1] == UsageTotals.Of(next).Total, "Native motion settles with the exact requested totals");
                string folder = Path.Combine(root, "artifacts/verification/v0.8.1/motion"); Directory.CreateDirectory(folder);
                for (int i = 0; i < captured.Count; i++) captured[i].Image.Save(Path.Combine(folder, $"native-frame-{i:00}.png"));
                File.WriteAllText(Path.Combine(folder, "frames.json"), JsonSerializer.Serialize(new { source = "native WinForms, synthetic fixture", elapsedMilliseconds = captured.Select(f => f.Milliseconds).ToArray() }));
            }
            finally { foreach (var frame in captured) frame.Image.Dispose(); }
            scene.Close(); Application.DoEvents();
            Check(UiMotion.ActiveTransitions == 0, "Closing the recorded chart leaves no native timer running");
        }
        finally { Cursor.Position = cursor; UiMotion.TestEnabled = policy; UiMotion.InputIsKeyboard = keyboard; }
        Console.WriteLine($"PASS: {checks} Apple motion assertions (velocity handoff, critical damping, frame-time invariance, independent axes, immediate press and native cancellation).");
    }
}
