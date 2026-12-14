using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

// Observe actual WM_PAINT callbacks without DrawToBitmap/screen capture in the timed interval.
internal static class NativeMotionPerformanceTests
{
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
    private static Task Pump(int milliseconds) => Task.Delay(milliseconds);
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var item in Descendants(child)) yield return item; } }
    private static double Percentile(double[] sorted, double p) => sorted.Length == 0 ? 0 : sorted[(int)Math.Ceiling((sorted.Length - 1) * p)];
    public static void Run(string root, string mode = "final")
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var dispatcher = new Form { Size = new Size(1, 1), Opacity = 0, ShowInTaskbar = false };
        Exception? failure = null;
        dispatcher.Shown += async (_, _) =>
        {
            try { await RunAsync(root, mode); }
            catch (Exception error) { failure = error; }
            finally { dispatcher.Close(); }
        };
        Application.Run(dispatcher);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    private static async Task RunAsync(string root, string mode)
    {

        bool? policy = UiMotion.TestEnabled; bool keyboard = UiMotion.InputIsKeyboard; Point cursor = Cursor.Position;
        UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
        int checks = 0;
        void Check(bool value, string reason) { checks++; if (!value) throw new InvalidOperationException("Native motion: " + reason); }
        string folder = Path.Combine(root, "artifacts/verification/v0.9.0"); Directory.CreateDirectory(folder);
        var rows = new List<object>();
        try
        {
            Cursor.Position = new Point(Screen.PrimaryScreen!.WorkingArea.Left + 2, Screen.PrimaryScreen.WorkingArea.Top + 2);
            using var form = new Form { ClientSize = new Size(1100, 520), Font = Presentation.TextFont(), Text = "Synthetic native motion benchmark" };
            using var chart = new UsageTrend { Dock = DockStyle.Fill, BucketHours = 0, Cumulative = true, CumulativeCost = true };
            form.Controls.Add(chart); form.Show(); form.Activate(); await Pump(100);
            foreach (int count in new[] { 7, 90, 360, 1000 })
            {
                UsageEntry[] Entries(bool reverse) => Enumerable.Range(0, count).Select(i =>
                {
                    long amount = ((reverse ? count - i : i + 1) % 19 + 1) * 12000L;
                    return new UsageEntry("r" + i, "main", null, "主会话", DateTimeOffset.Parse("2024-01-01T12:00:00+08:00").AddDays(i).ToUnixTimeMilliseconds(),
                        "gpt-6.1-sol", @"D:\synthetic", amount, amount * 9 / 10, amount / 8, 0, "synthetic");
                }).ToArray();
                var a = Entries(false); var b = Entries(true);
                DailyUsage[] Daily(UsageEntry[] entries) => HistoryQuery.Daily(entries, "2024-01-01", DateTimeOffset.Parse("2024-01-01").AddDays(count - 1).ToString("yyyy-MM-dd"));
                var da = Daily(a); var db = Daily(b);
                chart.SetDays(da, a); chart.Refresh(); await Pump(800);
                for (int repeat = 0; repeat < 3; repeat++)
                {
                    var stamps = new List<long>(128);
                    void Painted(object? sender, PaintEventArgs e) => stamps.Add(Stopwatch.GetTimestamp());
                    chart.Paint += Painted;
                    UiMotion.InputIsKeyboard = false;
                    using var process = Process.GetCurrentProcess();
                    double cpuBefore = process.TotalProcessorTime.TotalMilliseconds;
                    long allocatedBefore = GC.GetAllocatedBytesForCurrentThread(); long began = Stopwatch.GetTimestamp();
                    chart.SetDays(repeat % 2 == 0 ? db : da, repeat % 2 == 0 ? b : a);
                    await Pump(40);
                    while (chart.AnimationRunning && Stopwatch.GetElapsedTime(began).TotalMilliseconds < 1600) await Pump(4);
                    Application.DoEvents();
                    double wall = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    double cpu = process.TotalProcessorTime.TotalMilliseconds - cpuBefore;
                    chart.Paint -= Painted;
                    double[] intervals = stamps.Zip(stamps.Skip(1), (from, to) => (to - from) * 1000d / Stopwatch.Frequency).Order().ToArray();
                    rows.Add(new { buckets = count, repeat, paintCallbacks = stamps.Count, intervalP50Ms = Percentile(intervals, .5), intervalP95Ms = Percentile(intervals, .95),
                        maxIntervalMs = intervals.LastOrDefault(), elapsedMs = wall, cpuMs = cpu, uiThreadAllocatedBytes = allocated, nativeBitmapBytesPerSurface = 1100 * 520 * 4,
                        intervalsMs = stamps.Zip(stamps.Skip(1), (from, to) => (to - from) * 1000d / Stopwatch.Frequency).ToArray() });
                    Check(!chart.AnimationRunning, "Chart transition settles within the bounded observation period");
                    Check(chart.CumulativeTotals()[^1] == UsageTotals.Of(repeat % 2 == 0 ? b : a).Total, "Animated and dense final frames preserve accounting totals");
                    Check(stamps.Count >= 3, "Sparse and dense cumulative charts have actual intermediate scene paint callbacks");
                    int idlePaints = 0; void Idle(object? sender, PaintEventArgs e) => idlePaints++;
                    chart.Paint += Idle; await Pump(90); chart.Paint -= Idle;
                    Check(idlePaints == 0 && UiMotion.ActiveTransitions == 0, "Resting chart leaves no paints or transition timer active");
                }
            }
            form.Close(); await Pump(30);
            if (mode != "before")
            {
                using var menuForm = new Form { ClientSize = new Size(720, 430), Font = Presentation.TextFont(), Text = "Unified native selectors" };
                using var picker = new SearchableComboBox { Location = new Point(30, 30), Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
                menuForm.Controls.Add(picker); menuForm.Show(); menuForm.Activate(); await Pump(40);
                foreach (int count in new[] { 2, 7, 10, 11, 45 })
                {
                    picker.Items.Clear(); picker.Items.AddRange(Enumerable.Range(0, count).Select(i => (object)$"候选项目 {i:00}").ToArray()); picker.SelectedIndex = 1;
                    SendMessage(picker.Handle, 0x0201, (IntPtr)1, IntPtr.Zero); Application.DoEvents();
                    var popup = picker.ActivePicker;
                    Check(popup is { Visible: true } && !picker.DroppedDown, $"{count} options use the common custom popup");
                    var owned = popup!; var initialBounds = popup!.Bounds; await Pump(70); var intermediateBounds = popup.Bounds; await Pump(450);
                    Check(initialBounds == popup.Bounds && intermediateBounds == initialBounds && popup.Opacity == 1 && !popup.AllowTransparency && !popup.DropShadowEnabled, "Pointer opening keeps one fixed opaque popup without changing native geometry");
                    Check(popup.Region is not null, "The popup window has a rounded outline");
                    var panel = ((ToolStripControlHost)popup.Items[0]).Control;
                    var list = Descendants(panel).OfType<ListBox>().Single();
                    Check(list.DrawMode == DrawMode.OwnerDrawFixed && list.ItemHeight >= picker.Font.Height + 4 && list.ItemHeight <= 28 * picker.DeviceDpi / 96f, "Every option count has consistent compact custom row styling");
                    using (var image = new Bitmap(popup.Width, popup.Height)) { popup.DrawToBitmap(image, popup.ClientRectangle); image.Save(Path.Combine(folder, $"native-picker-{count}.png")); }
                    SendMessage(list.Handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero); Application.DoEvents();
                    Check(!popup.Visible && !popup.IsDisposed && picker.SelectedIndex == 1, "Escape closes immediately and preserves selection and popup ownership");
                    SendMessage(picker.Handle, 0x0203, (IntPtr)1, IntPtr.Zero); Application.DoEvents();
                    Check(ReferenceEquals(owned, picker.ActivePicker) && popup.Visible && !picker.DroppedDown, "Double click reuses the custom menu without a native escape");
                    list = Descendants(((ToolStripControlHost)popup.Items[0]).Control).OfType<ListBox>().Single();
                    SendMessage(list.Handle, 0x0100, (IntPtr)Keys.Down, IntPtr.Zero); SendMessage(list.Handle, 0x0100, (IntPtr)Keys.Enter, IntPtr.Zero); Application.DoEvents();
                    Check(!popup.Visible && picker.SelectedIndex == Math.Min(2, count - 1), "Keyboard navigation commits the original item and closes immediately");
                }
                UiMotion.TestEnabled = false; picker.OpenPicker(); Application.DoEvents();
                Check(picker.ActivePicker is { Opacity: 1 } && UiMotion.ActiveTransitions == 0, "Reduced motion opens immediately without an animation timer");
                var lastPopup = picker.ActivePicker!; menuForm.WindowState = FormWindowState.Minimized; await Pump(30);
                Check(!lastPopup.Visible, "Minimizing an owner closes its selector popup");
                menuForm.Close(); await Pump(30); Check(lastPopup.IsDisposed && UiMotion.ActiveTransitions == 0, "Owner disposal releases popup and timers");
            }
        }
        finally { Cursor.Position = cursor; UiMotion.TestEnabled = policy; UiMotion.InputIsKeyboard = keyboard; }
        File.WriteAllText(Path.Combine(folder, $"native-motion-{mode}.json"), JsonSerializer.Serialize(new { mode, utc = DateTimeOffset.UtcNow, environment = Environment.OSVersion.ToString(),
            methodology = "Actual WinForms Paint callbacks in visible 1100x520 classic chart; no captures inside timed intervals. Process CPU and UI-thread managed allocations include asynchronous test-control overhead in a real Application.Run message loop. Timer/paint callbacks do not establish compositor presentation cadence.", rows }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS: {checks} native motion assertions; measurement native-motion-{mode}.json");
    }
}
