using System.Net.Http;
using CodexTokenMonitor.History;
using CodexTokenMonitor.Telemetry;

namespace CodexTokenMonitor;

internal sealed class LiveCaptureDialog : ThemedForm
{
    private readonly string data;
    private readonly HistorySettings settings;
    private readonly Label status = new() { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, 0, 0, 10) };
    private readonly DataGridView grid = DashboardStyle.Grid(("会话", 160, false), ("模型", 160, false), ("请求", 75, true), ("Token", 130, true), ("项目工作目录（可指定）", 390, false));
    private readonly GridEmptyOverlay emptyOverlay = new();
    public LiveCaptureDialog(string data, HistorySettings settings)
    {
        this.data = data; this.settings = settings;
        Text = "实时补采 · 临时侧聊"; Font = Presentation.TextFont(); BackColor = DashboardStyle.Ground;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(940, 620); MinimumSize = new Size(780, 480); AutoScaleMode = AutoScaleMode.Dpi;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.AutoSize));
        var explanation = new Label { Anchor = AnchorStyles.Left | AnchorStyles.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 14), ForeColor = DashboardStyle.Muted,
            Text = "补采不保存日志的临时侧聊及其他无日志会话，原始日志仍优先；同一会话不重复累加。\n仅保留用量、时间、模型和会话标识，不保存对话、工具输出或账号 ID。后台采集独立于窗口运行，登录 Windows 后自动启动；停止期间可能漏记。\n首次接入需重启 Codex，已有且未留记录的历史侧聊无法补算。项目目录缺失时，可在下表手动指定；不按时间猜测归属。" };
        layout.SizeChanged += (_, _) =>
        {
            int maxWidth = Math.Min(Math.Max(200, layout.ClientSize.Width - 36), 660);
            explanation.MaximumSize = status.MaximumSize = new Size(maxWidth, 0);
        };
        grid.ReadOnly = false; for (int i = 0; i < 4; i++) grid.Columns[i].ReadOnly = true;
        grid.AccessibleName = "实时补采会话及项目归属"; DashboardStyle.ConfigureNumbers(grid, () => settings.CompactNumbers);
        using (var store = new UsageStore(data))
        foreach (var group in store.ReadAll().Where(e => e.Evidence.StartsWith("实时", StringComparison.Ordinal)).GroupBy(e => e.ThreadId))
        {
            var entry = group.First(); int i = grid.Rows.Add(entry.ThreadId, string.Join(", ", group.Select(e => e.Model).Distinct()), group.Count(), UsageTotals.Of(group).Total, entry.Project);
            grid.Rows[i].Tag = entry.ThreadId;
        }
        var gridHost = new WarmIsland();
        emptyOverlay.Configure("暂无实时补采记录", "开启本机采集并重启 Codex 后，无日志的临时侧聊会自动记录到这里", AppSymbol.Live);
        gridHost.Controls.Add(grid);
        gridHost.Controls.Add(emptyOverlay);
        void SyncEmpty() => emptyOverlay.SyncTo(grid, grid.Rows.Count == 0);
        grid.SizeChanged += (_, _) => SyncEmpty();
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), WrapContents = true };
        Button start = DashboardStyle.Button("启动采集"), stop = DashboardStyle.Button("停止采集"), refresh = DashboardStyle.GhostButton("刷新状态"), save = DashboardStyle.Button("保存项目归属", true), close = DashboardStyle.Button("关闭");
        save.Enabled = grid.Rows.Count > 0;
        close.DialogResult = DialogResult.OK; CancelButton = close;
        start.Click += async (_, _) =>
        {
            if (!settings.LiveCaptureEnabled) { status.Text = "尚未完成本机接入配置；请先运行随附的安装脚本。"; return; }
            start.Enabled = false;
            try { await LiveCapture.EnsureStartedAsync(data, settings.LiveCapturePort); await RefreshStatusAsync(); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { status.Text = "采集器暂不可用，请检查接入配置。"; }
            finally { start.Enabled = true; }
        };
        stop.Click += async (_, _) => { try { await LiveCapture.StopAsync(data, settings.LiveCapturePort); await Task.Delay(150); await RefreshStatusAsync(); } catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException) { status.Text = "采集器已停止或未连接；停止期间的临时侧聊可能漏记。"; } };
        refresh.Click += async (_, _) => await RefreshStatusAsync();
        save.Click += (_, _) =>
        {
            grid.EndEdit(); using var store = new UsageStore(data);
            foreach (DataGridViewRow row in grid.Rows) if (row.Tag is string thread) store.AssignRealtimeProject(thread, Convert.ToString(row.Cells[4].Value)?.Trim() ?? "");
            status.Text = "项目归属已保存；关闭本窗口后应用到统计。";
        };
        buttons.Controls.AddRange([start, stop, refresh, save, close]);
        layout.Controls.Add(explanation, 0, 0); layout.Controls.Add(status, 0, 1); layout.Controls.Add(gridHost, 0, 2); layout.Controls.Add(buttons, 0, 3); Controls.Add(layout);
        Shown += async (_, _) => { SyncEmpty(); await RefreshStatusAsync(); };
    }
    private async Task RefreshStatusAsync()
    {
        bool online = await LiveCapture.OnlineAsync(data, settings.LiveCapturePort); if (IsDisposed) return;
        var state = LiveCapture.Status(data);
        string received = state?.LastUsageAt is long time ? DateTimeOffset.FromUnixTimeMilliseconds(time).ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm:ss") + "（北京时间）"
            : state?.LastBatchAt is not null ? "事件通道已连接，尚未收到可识别的完成用量" : "尚未收到；首次配置后请重启 Codex";
        status.Text = $"接入配置：{(settings.LiveCaptureEnabled ? "已启用" : "未启用")}  ·  采集器：{(online ? "运行中" : "离线")}\n最后接收用量：{received}  ·  已保存 {state?.Inserted ?? 0:N0} 条；统计页面仍按每小时或手动刷新。";
    }
}
