namespace CodexTokenMonitor;

internal sealed class QuotaHistoryPage : Panel
{
    private readonly Func<bool, Task<QuotaPageSnapshot>>? reload;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 60_000 };
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        AccessibleName = "额度读取状态" };
    private QuotaTrendView? view;
    private Form? host;
    private Control? container;
    private Task pending = Task.CompletedTask;
    private bool active, hasInitialData;
    private int activation;

    internal QuotaHistoryPage(Func<bool, Task<QuotaPageSnapshot>>? reloadQuota, QuotaPageSnapshot? initial = null)
    {
        reload = reloadQuota;
        hasInitialData = initial?.Data is not null;
        BackColor = DashboardStyle.Canvas;
        AccessibleName = "额度记录页面";
        Controls.Add(status);
        Present(initial ?? new(null, "正在读取额度记录…", null));
        HandleCreated += OnActivityChanged;
        ParentChanged += (_, _) =>
        {
            if (container is not null) container.VisibleChanged -= OnActivityChanged;
            container = Parent;
            if (container is not null) container.VisibleChanged += OnActivityChanged;
            OnActivityChanged(this, EventArgs.Empty);
        };
        VisibleChanged += OnActivityChanged;
        HandleDestroyed += (_, _) => { SetHost(null); Deactivate(); };
        refresh.Tick += async (_, _) => await RefreshAsync();
    }

    private void SetHost(Form? next)
    {
        if (host == next) return;
        if (host is not null)
        {
            host.SizeChanged -= OnActivityChanged;
            host.VisibleChanged -= OnActivityChanged;
            host.EnabledChanged -= OnActivityChanged;
        }
        host = next;
        if (host is not null)
        {
            host.SizeChanged += OnActivityChanged;
            host.VisibleChanged += OnActivityChanged;
            host.EnabledChanged += OnActivityChanged;
        }
    }

    private async void OnActivityChanged(object? sender, EventArgs e)
    {
        if (Disposing || IsDisposed || !IsHandleCreated) return;
        SetHost(FindForm());
        bool shown = Visible && host is { Visible: true, Enabled: true } && host.WindowState != FormWindowState.Minimized;
        if (shown == active) return;
        if (!shown) { Deactivate(); return; }
        active = true;
        if (reload is null) return;
        refresh.Start();
        if (hasInitialData) { hasInitialData = false; return; }
        await RefreshAsync();
    }

    private void Deactivate()
    {
        if (!active) return;
        active = false;
        activation++;
        refresh.Stop();
    }

    internal Task RefreshAsync()
    {
        if (!active || IsDisposed || Disposing || reload is null) return Task.CompletedTask;
        if (pending.IsCompleted) pending = ReadAsync(reload);
        return pending;
    }

    private async Task ReadAsync(Func<bool, Task<QuotaPageSnapshot>> read)
    {
        // If the page was closed and reopened during a read, refresh its new visible interval.
        while (active)
        {
            int started = activation;
            bool fullHistory = view?.FullHistorySelected == true;
            QuotaPageSnapshot snapshot;
            try { snapshot = await read(fullHistory); }
            catch (OperationCanceledException) { return; }
            if (!active || Disposing || IsDisposed) return;
            if (started != activation || (!fullHistory && view?.FullHistorySelected == true)) continue;
            if (fullHistory && view?.FullHistorySelected == false && snapshot.Data is null) continue;
            Present(snapshot);
            return;
        }
    }

    private void Present(QuotaPageSnapshot snapshot)
    {
        if (snapshot.Data is not { } data)
        {
            if (view is not null) view.Visible = false;
            status.Text = snapshot.Error ?? "暂时无法读取额度记录。";
            status.Visible = true;
            return;
        }
        if (view is null)
        {
            view = new(data, snapshot.SamplingStatus, reload is null ? null : RefreshAsync) { Dock = DockStyle.Fill };
            Controls.Add(view);
        }
        else view.UpdateSnapshot(data, snapshot.SamplingStatus);
        status.Visible = false;
        view.Visible = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (container is not null) container.VisibleChanged -= OnActivityChanged;
            SetHost(null);
            Deactivate();
            refresh.Dispose();
        }
        base.Dispose(disposing);
    }
}
