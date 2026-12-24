using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexTokenMonitor;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--live-collector", "--data-dir", var captureData, "--port", var capturePort])
        {
            if (!int.TryParse(capturePort, out int port) || port is < 1024 or > 65535) return 2;
            string directory = Path.GetFullPath(captureData);
            using var gate = new Mutex(false, "Local\\CodexTokenMonitor.Live." + port);
            bool acquired; try { acquired = gate.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) return Telemetry.LiveCapture.OnlineAsync(directory, port).GetAwaiter().GetResult() ? 0 : 1;
            try
            {
                var server = new Telemetry.LocalUsageCollector(directory, port);
                try { server.Completion.GetAwaiter().GetResult(); }
                finally { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                return 0;
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException) { return 1; }
            finally { gate.ReleaseMutex(); }
        }
        if (args is ["--version"])
        {
            Console.WriteLine("CodexTokenMonitor " + typeof(Program).Assembly.GetName().Version!.ToString(3));
            return 0;
        }

        bool smokeTest = args is ["--smoke-test"];
        string? home = null;
        string? antigravityHome = null;
        string? workbuddyHome = null;
        string data = Path.Combine(AppContext.BaseDirectory, "data");
        string? reportPath = null;
        string? capturePath = null;
        int? waitPid = null;
        string? initialState = null;
        bool collectOnly = false;
        bool verifySources = false;
        bool sessionMonitor = false;
        bool speedMonitor = false;
        var logs = new List<string>();
        bool valid = true;
        if (!smokeTest)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--codex-home" && i + 1 < args.Length) home = args[++i];
                else if (args[i] == "--antigravity-home" && i + 1 < args.Length) antigravityHome = args[++i];
                else if (args[i] == "--workbuddy-home" && i + 1 < args.Length) workbuddyHome = args[++i];
                else if (args[i] == "--data-dir" && i + 1 < args.Length) data = Path.GetFullPath(args[++i]);
                else if (args[i] == "--report" && i + 1 < args.Length) reportPath = Path.GetFullPath(args[++i]);
                else if (args[i] == "--capture" && i + 1 < args.Length) capturePath = Path.GetFullPath(args[++i]);
                else if (args[i] == "--collect") collectOnly = true;
                else if (args[i] == "--verify-sources") verifySources = true;
                else if (args[i] == "--session-monitor") sessionMonitor = true;
                else if (args[i] == "--speed-monitor") speedMonitor = true;
                else if (args[i] == ReleaseHandoff.WaitPidArg && i + 1 < args.Length && int.TryParse(args[++i], out int parsedPid) && parsedPid > 0) waitPid = parsedPid;
                else if (args[i] == ReleaseHandoff.InitialStateArg && i + 1 < args.Length && args[++i] is var state and ("visible" or "minimized" or "maximized" or "tray")) initialState = state;
                else if (args[i] == "--log" && i + 1 < args.Length)
                {
                    try { logs.Add(Core.JsonlTail.SafeSourcePath(args[++i])); }
                    catch (ArgumentException) { valid = false; }
                }
                else valid = false;
            }
        }
        if (!valid || verifySources && !collectOnly)
        {
            Console.Error.WriteLine("Usage: CodexTokenMonitor [--collect [--verify-sources]] [--codex-home DIRECTORY] [--antigravity-home DIRECTORY] [--workbuddy-home DIRECTORY] [--data-dir DIRECTORY] [--report FILE] [--session-monitor | --speed-monitor | --log FILE.jsonl ...]");
            return 2;
        }
        if (collectOnly)
        {
            try
            {
                var report = History.HistoryCollector.Collect(home ?? Core.SessionCatalog.DefaultHome, data,
                    new Progress<History.ScanProgress>(p => { if (p.Done % 50 == 0) Console.WriteLine(p.Message); }), verifyUnchanged: verifySources, antigravityHome: antigravityHome, workbuddyHome: workbuddyHome);
                string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
                string output = reportPath ?? Path.Combine(data, "last-run.json");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllText(output, json);
                Console.WriteLine(json);
                return report.Failed > 0 ? 3 : 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        ApplicationConfiguration.Initialize();
        bool dashboardMode = !smokeTest && !sessionMonitor && !speedMonitor && logs.Count == 0 && capturePath is null;
        if (dashboardMode && waitPid is not null) ReleaseHandoff.WaitForPreviousProcess(waitPid);
        using var instance = dashboardMode ? new DashboardInstance(home ?? Core.SessionCatalog.DefaultHome, data, waitMs: waitPid is not null ? 5000 : 0) : null;
        if (instance is { IsPrimary: false }) { instance.SignalActivation(); return 0; }
        ThemeService.Configure(History.HistorySettings.Load(data).DarkMode);
        using Form window = speedMonitor ? new SpeedWindow(home ?? Core.SessionCatalog.DefaultHome, logs: logs.ToArray(), antigravityHome: antigravityHome, workbuddyHome: workbuddyHome) : smokeTest || sessionMonitor || logs.Count > 0
            ? new MainWindow(collect: !smokeTest, home, logs.ToArray(), History.HistorySettings.Load(data), antigravityHome: antigravityHome, workbuddyHome: workbuddyHome)
            : new UsageDashboard(home ?? Core.SessionCatalog.DefaultHome, data, capturePath, antigravityHome: antigravityHome, enableAutoUpdateCheck: dashboardMode, workbuddyHome: workbuddyHome);
        bool shown = false;
        bool handleCreated = false;

        if (smokeTest)
        {
            window.ShowInTaskbar = false;
            window.Opacity = 0;
            window.Shown += (_, _) =>
            {
                shown = true;
                handleCreated = window.IsHandleCreated;
                // Queue closing after the real Windows message loop has started.
                window.BeginInvoke((Action)window.Close);
            };
        }

        if (dashboardMode)
        {
            using var context = new DashboardApplicationContext((UsageDashboard)window, instance, data, initialState);
            Application.Run(context);
        }
        else Application.Run(window);

        if (smokeTest)
        {
            using var process = Process.GetCurrentProcess();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                status = shown && handleCreated && window.IsDisposed ? "passed" : "failed",
                shown,
                handleCreated,
                disposed = window.IsDisposed,
                framework = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                workingSetBytes = process.WorkingSet64
            }));
            return shown && handleCreated && window.IsDisposed ? 0 : 1;
        }

        return 0;
    }
}
