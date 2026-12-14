using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using CodexTokenMonitor;

internal static class TrayTests
{
    private sealed class Clock : TimeProvider
    {
        private long stamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => stamp;
        public void Advance(TimeSpan elapsed) => stamp += (long)elapsed.TotalMilliseconds;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentity { public uint Size; public IntPtr Window; public uint Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref IconIdentity icon, out Rect rectangle);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    private static IconIdentity Identity(NotifyIcon tray)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var window = (NativeWindow)typeof(NotifyIcon).GetField("_window", flags)!.GetValue(tray)!;
        return new() { Size = (uint)Marshal.SizeOf<IconIdentity>(), Window = window.Handle,
            Id = (uint)typeof(NotifyIcon).GetField("_id", flags)!.GetValue(tray)! };
    }
    private static void PumpUntil(Func<bool> condition, int milliseconds = 15000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition() && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(15); }
        Application.DoEvents();
        if (!condition()) throw new InvalidOperationException("Tray UI condition timed out.");
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control c in parent.Controls) { yield return c; foreach (var nested in Descendants(c)) yield return nested; } }

    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Tray: " + why); }
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var ui = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(ui);
        Control.CheckForIllegalCrossThreadCalls = true;
        string area = Path.Combine(root, "artifacts/tests/tray-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), folder = Path.Combine(home, "sessions"); Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "tray.jsonl"), at = DateTimeOffset.UtcNow.ToString("o");
        string Request(int n) => JsonSerializer.Serialize(new { timestamp = at, type = "token_usage_record", payload = new { thread_id = "tray", response_id = "tray-" + n,
            usage = new { input_tokens = 1000, cached_input_tokens = 800, output_tokens = 100, reasoning_output_tokens = 20 } } });
        File.WriteAllLines(path, [JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = "tray", cwd = @"D:\demo", source = "vscode" } }),
            JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = "gpt-6.1-sol" } }), Request(1)]);
        var clock = new Clock();
        using var instance = new DashboardInstance(home, data);
        Check(instance.IsPrimary, "An unused data scope owns the dashboard instance");
        using (var different = new DashboardInstance(home, data + "-other")) Check(different.IsPrimary, "Independent data directories are not blocked");
        using var dashboard = new UsageDashboard(home, data, clock: clock);
        var context = new DashboardApplicationContext(dashboard, instance);
        int threadExits = 0; context.ThreadExit += (_, _) => threadExits++;
        IconIdentity icon = default;
        try
        {
            dashboard.Show(); PumpUntil(() => dashboard.LoadedHistory);
            var metrics = Descendants(dashboard).OfType<MetricsStrip>().Single();
            Check(metrics.Totals.Requests == 1, "The dashboard initially imports its fixture once");
            icon = Identity(context.TrayIcon);
            int nativeIconResult = Shell_NotifyIconGetRect(ref icon, out _);
            Check(context.TrayIcon.Text == "Codex Token Monitor" && nativeIconResult == 0, $"Windows Shell actually registered the named tray icon (HRESULT 0x{nativeIconResult:X8}; requires a normal interactive desktop)");
            dashboard.WindowState = FormWindowState.Maximized; Application.DoEvents();
            context.RestoreMainWindow();
            Check(dashboard.WindowState == FormWindowState.Maximized, "Activating an already-visible maximized window preserves its state");
            SendMessage(dashboard.Handle, 0x0112, (IntPtr)0xF060, IntPtr.Zero); Application.DoEvents();
            Check(!dashboard.IsDisposed && !dashboard.Visible && !IsWindowVisible(dashboard.Handle), "The native title-bar Close command hides rather than disposes the dashboard");
            Check(threadExits == 0, "Closing to the tray keeps the application message loop alive");
            Check(Shell_NotifyIconGetRect(ref icon, out _) == 0 && context.TrayIcon.Visible, "The icon remains registered after closing the window");
            File.AppendAllText(path, Request(2) + "\n"); clock.Advance(TimeSpan.FromMinutes(59));
            // The fixture pumps DoEvents rather than Application.Run(context), so install
            // the UI context before direct async entry points after hiding the last Form.
            SynchronizationContext.SetSynchronizationContext(ui);
            dashboard.RefreshTickAsync().GetAwaiter().GetResult();
            Check(metrics.Totals.Requests == 1 && !dashboard.Visible, "Hidden monitoring retains the one-hour cadence");
            clock.Advance(TimeSpan.FromMinutes(1));
            SynchronizationContext.SetSynchronizationContext(ui);
            var refresh = dashboard.RefreshTickAsync(); PumpUntil(() => refresh.IsCompleted); refresh.GetAwaiter().GetResult();
            Check(metrics.Totals.Requests == 2 && metrics.Totals.Total == 2200 && !dashboard.Visible, "An hour-due import succeeds in the background without reopening the window");
            Check(dashboard.RefreshRemaining == TimeSpan.FromHours(1), "The background import restarts the normal countdown");
            typeof(NotifyIcon).GetMethod("OnDoubleClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(context.TrayIcon, [EventArgs.Empty]);
            Check(dashboard.Visible && dashboard.WindowState == FormWindowState.Maximized, "The actual NotifyIcon double-click handler restores maximized state");
            dashboard.Close(); Application.DoEvents();
            context.TrayIcon.ContextMenuStrip!.Items.Cast<ToolStripItem>().Single(i => i.Text == "打开主窗口").PerformClick();
            Check(dashboard.Visible && metrics.Totals.Requests == 2 && dashboard.RefreshRemaining == TimeSpan.FromHours(1), "The tray Open command restores without another data scan");
            dashboard.Close();
            var start = new ProcessStartInfo(Path.Combine(root, "src/CodexTokenMonitor/bin/Release/net10.0-windows/win-x64/CodexTokenMonitor.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardError = true };
            foreach (string arg in new[] { "--codex-home", home, "--data-dir", data }) start.ArgumentList.Add(arg);
            using (var second = Process.Start(start)!)
            {
                try
                {
                    Check(second.WaitForExit(15000) && second.ExitCode == 0, "A real second launch signals the existing instance then exits");
                    PumpUntil(() => dashboard.Visible);
                    Check(Application.OpenForms.OfType<UsageDashboard>().Count() == 1 && metrics.Totals.Requests == 2, "Second-launch activation restores the existing dashboard without a duplicate or scan");
                }
                finally { if (!second.HasExited) { second.Kill(); second.WaitForExit(); } }
            }
            var shutdown = new FormClosingEventArgs(CloseReason.WindowsShutDown, false);
            typeof(Form).GetMethod("OnFormClosing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [shutdown]);
            Check(!shutdown.Cancel && dashboard.Visible, "A simulated shutdown closing event is not intercepted; no OS shutdown is performed");
            context.TrayIcon.ContextMenuStrip!.Items.Cast<ToolStripItem>().Single(i => i.Text == "速度小窗").PerformClick();
            PumpUntil(() => Application.OpenForms.OfType<SpeedWindow>().Any());
            var speed = Application.OpenForms.OfType<SpeedWindow>().Single();
            dashboard.Close();
            Check(speed.Visible && !dashboard.Visible, "The independent speed window remains visible when the dashboard goes to the tray");
            string rawBeforeExit = File.ReadAllText(path);
            context.TrayIcon.ContextMenuStrip.Items.Cast<ToolStripItem>().Single(i => i.Text == "退出").PerformClick(); Application.DoEvents();
            Check(dashboard.IsDisposed && speed.IsDisposed && !context.TrayIcon.Visible, "The actual Exit menu closes the main/speed windows and removes the tray icon");
            Check(threadExits == 1, "Explicit Exit ends the application message loop exactly once");
            Check(File.ReadAllText(path) == rawBeforeExit, "Tray exit never rewrites raw usage logs");
        }
        finally { context.Dispose(); }
        Check(Shell_NotifyIconGetRect(ref icon, out _) != 0, "Disposed application leaves no registered orphan tray icon");
        string directory = Path.Combine(root, "artifacts/verification/v0.6.5"); Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "tray.json"), JsonSerializer.Serialize(new { status = "passed", assertions = checks,
            nativeShellIconVerified = true, closeCommandHides = true, hiddenHourlyImport = true, secondProcessRestores = true,
            explicitExitRemovesIcon = true, logScope = "isolated synthetic metadata", checkedAt = DateTimeOffset.Now }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS: {checks} tray assertions (native Shell registration, close/restore, hidden hourly import, second process, speed independence and exit cleanup).");
    }

    public static void RunReleaseHandoff(string root)
    {
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("ReleaseHandoff: " + why); }

        string[] next = ReleaseHandoff.BuildHandoffArguments(
            ["--data-dir", @"D:\formal\data", "--wait-pid", "999", "--initial-state", "visible", "--codex-home", @"C:\h"],
            1234, "tray");
        Check(next.SequenceEqual(["--data-dir", @"D:\formal\data", "--codex-home", @"C:\h", "--wait-pid", "1234", "--initial-state", "tray"]),
            $"BuildHandoffArguments strips old restart flags and appends fresh wait-pid/initial-state (got {string.Join(' ', next)})");

        string formalData = Path.Combine(root, "artifacts", "preview", "data");
        string exe165 = Path.Combine(root, "artifacts", "preview-0.16.5", "CodexTokenMonitor.exe");
        string exe166 = Path.Combine(root, "artifacts", "preview-0.16.6", "CodexTokenMonitor.exe");
        Check(ReleaseHandoff.TryLocateFormalReleaseContext(exe165, formalData, out string locatedRoot, out string manifestPath, out _),
            "Formal preview executable + formal data directory enables auto-restart");
        Check(locatedRoot.Equals(root, StringComparison.OrdinalIgnoreCase) && manifestPath.EndsWith("current-release.json", StringComparison.OrdinalIgnoreCase),
            "Located root and manifest path match workspace");
        Check(!ReleaseHandoff.TryLocateFormalReleaseContext(exe165, Path.Combine(root, "artifacts", "tests", "fake"), out _, out _, out _),
            "Isolated test data directory never triggers auto-restart");
        Check(!ReleaseHandoff.TryLocateFormalReleaseContext(Path.Combine(root, "src", "CodexTokenMonitor", "bin", "Release", "CodexTokenMonitor.exe"), formalData, out _, out _, out _),
            "Development bin output never triggers auto-restart");

        string area = Path.Combine(root, "artifacts/tests/handoff-unit-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(area);
            string tempManifest = Path.Combine(area, "current-release.json");
            File.WriteAllText(tempManifest, JsonSerializer.Serialize(new { executable = "artifacts/preview-0.16.6/CodexTokenMonitor.exe", version = "0.16.6" }));
            if (File.Exists(exe166))
            {
                Check(ReleaseHandoff.TryResolveNewerRelease(root, tempManifest, new Version(0, 16, 5), exe165, out var cand)
                    && cand.Version == new Version(0, 16, 6)
                    && cand.ExecutablePath.Equals(Path.GetFullPath(exe166), StringComparison.OrdinalIgnoreCase),
                    "Newer published v0.16.6 release resolves cleanly from manifest");
                Check(!ReleaseHandoff.TryResolveNewerRelease(root, tempManifest, new Version(0, 16, 6), exe166, out _),
                    "Same version never triggers a restart loop");
                Check(!ReleaseHandoff.TryResolveNewerRelease(root, tempManifest, new Version(0, 16, 7), exe166, out _),
                    "Older manifest version never downgrades");
            }
            File.WriteAllText(tempManifest, JsonSerializer.Serialize(new { executable = @"C:\Windows\System32\cmd.exe", version = "9.9.9" }));
            Check(!ReleaseHandoff.TryResolveNewerRelease(root, tempManifest, new Version(0, 16, 5), exe165, out _),
                "Rooted or out-of-artifacts executable path is strictly rejected");

            // Verify tray initial-state hides cleanly on Shown while restoring Opacity and ShowInTaskbar
            Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using var ui = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(ui);
            string home = Path.Combine(area, "home"), data = Path.Combine(area, "data");
            Directory.CreateDirectory(Path.Combine(home, "sessions"));
            Directory.CreateDirectory(data);
            using var dash = new UsageDashboard(home, data);
            using var ctx = new DashboardApplicationContext(dash, dataDirectory: data, initialState: "tray");
            dash.Show();
            Application.DoEvents();
            Check(!dash.Visible && dash.Opacity == 1.0 && dash.ShowInTaskbar && ctx.TrayIcon.Visible,
                $"Tray initial-state hides window after Shown with restored opacity/taskbar (vis={dash.Visible}, op={dash.Opacity}, bar={dash.ShowInTaskbar})");
            ctx.ExitThread();
            Application.DoEvents();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(area)) Directory.Delete(area, true);
        }
        Console.WriteLine($"PASS: {checks} release auto-restart assertions (arg preservation, formal-scope guard, manifest validation, tray initial-state).");
    }
}
