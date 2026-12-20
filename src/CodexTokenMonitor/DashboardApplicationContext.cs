using System.ComponentModel;
using System.Diagnostics;

namespace CodexTokenMonitor;

internal sealed class DashboardApplicationContext : ApplicationContext
{
    private readonly IContainer components = new Container();
    private readonly UsageDashboard dashboard;
    private readonly CancellationTokenSource stopping = new();
    private readonly CancellationToken lifetime;
    private readonly RegisteredWaitHandle? activationWait;
    private readonly ReleaseManifestWatcher? releaseWatcher;
    private FormWindowState restoreState = FormWindowState.Normal;
    private volatile bool exiting;
    internal NotifyIcon TrayIcon { get; }

    public DashboardApplicationContext(
        UsageDashboard dashboard,
        DashboardInstance? instance = null,
        string? dataDirectory = null,
        string? initialState = null) : base(dashboard)
    {
        this.dashboard = dashboard;
        lifetime = stopping.Token;
        var menu = new ContextMenuStrip(components);
        menu.Items.Add("打开主窗口", null, (_, _) => RestoreMainWindow());
        menu.Items.Add("速度小窗", null, (_, _) => dashboard.ShowSpeedWindow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitThread());
        TrayIcon = new NotifyIcon(components)
        {
            Icon = AppBranding.TrayIcon,
            Text = dashboard.Text.Contains("双风格预览", StringComparison.Ordinal) ? "Codex Token Monitor · 0.9 预览" : "Codex Token Monitor",
            ContextMenuStrip = menu,
            Visible = true
        };
        TrayIcon.DoubleClick += (_, _) => RestoreMainWindow();
        dashboard.FormClosing += HideOnUserClose;
        dashboard.ApplicationExitRequested += () => ExitThread();
        dashboard.DirectHandoffRequested += TryHandoffToRelease;
        ApplyInitialState(initialState);
        if (instance is not null)
            activationWait = ThreadPool.RegisterWaitForSingleObject(instance.Activation, OnActivation, null, Timeout.Infinite, false);
        if (!string.IsNullOrWhiteSpace(dataDirectory)
            && ReleaseHandoff.TryLocateFormalReleaseContext(Environment.ProcessPath, dataDirectory, out string rootDir, out string manifestPath, out var currentVersion))
        {
            releaseWatcher = new ReleaseManifestWatcher(rootDir, manifestPath, currentVersion, Environment.ProcessPath, TryHandoffToRelease);
        }
    }

    private void ApplyInitialState(string? initialState)
    {
        switch (initialState)
        {
            case "maximized":
                restoreState = FormWindowState.Maximized;
                dashboard.WindowState = FormWindowState.Maximized;
                break;
            case "minimized":
                dashboard.WindowState = FormWindowState.Minimized;
                break;
            case "tray":
                dashboard.ShowInTaskbar = false;
                dashboard.Opacity = 0;
                void HideAfterInitialShow(object? sender, EventArgs e)
                {
                    dashboard.Shown -= HideAfterInitialShow;
                    if (exiting || dashboard.IsDisposed) return;
                    dashboard.Hide();
                    dashboard.Opacity = 1;
                    dashboard.ShowInTaskbar = true;
                }
                dashboard.Shown += HideAfterInitialShow;
                break;
        }
    }

    private bool TryHandoffToRelease(ReleaseCandidate candidate)
    {
        if (exiting || dashboard.IsDisposed || !dashboard.IsHandleCreated) return false;
        // Defer auto-restart while a modal dialog (e.g. SubscriptionDialog) is open.
        if (!dashboard.Enabled) return false;

        string state = ReleaseHandoff.CaptureWindowState(dashboard);
        string[] rawArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        string[] nextArgs = ReleaseHandoff.BuildHandoffArguments(rawArgs, Environment.ProcessId, state);
        var start = new ProcessStartInfo(candidate.ExecutablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = candidate.RootDirectory
        };
        foreach (string arg in nextArgs) start.ArgumentList.Add(arg);
        try
        {
            using var launched = Process.Start(start);
            if (launched is null) return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        ExitThread();
        return true;
    }

    private void HideOnUserClose(object? sender, FormClosingEventArgs e)
    {
        // Do not cancel logoff/shutdown or an explicit application exit.
        if (exiting || e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true;
        if (dashboard.WindowState != FormWindowState.Minimized) restoreState = dashboard.WindowState;
        dashboard.Hide();
    }

    internal void RestoreMainWindow()
    {
        if (exiting || dashboard.IsDisposed) return;
        if (dashboard.Visible && dashboard.WindowState != FormWindowState.Minimized) restoreState = dashboard.WindowState;
        dashboard.Show();
        dashboard.WindowState = restoreState;
        dashboard.Activate();
    }

    private async void OnActivation(object? state, bool timedOut)
    {
        if (exiting || !dashboard.IsHandleCreated) return;
        try { await dashboard.InvokeAsync(RestoreMainWindow, lifetime).ConfigureAwait(false); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (InvalidOperationException) when (exiting || dashboard.IsDisposed) { }
    }

    protected override void ExitThreadCore()
    {
        if (exiting) return;
        exiting = true;
        stopping.Cancel(); activationWait?.Unregister(null);
        releaseWatcher?.Dispose();
        TrayIcon.Visible = false;
        // Speed windows have no owner so they survive minimization; explicitly close them on exit.
        foreach (Form form in Application.OpenForms.Cast<Form>().ToArray())
            if (form != dashboard && !form.IsDisposed) form.Close();
        if (!dashboard.IsDisposed) dashboard.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ExitThreadCore();
            components.Dispose(); stopping.Dispose();
            dashboard.FormClosing -= HideOnUserClose;
        }
        base.Dispose(disposing);
    }
}
