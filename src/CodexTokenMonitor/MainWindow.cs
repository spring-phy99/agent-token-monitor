using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class MainWindow : ThemedForm
{
    internal long ReadTicks, DiscoveryTicks, StatisticsTicks, RenderTicks, Renders;
    internal long ParsedBytes;
    internal int Replays;
    internal long Layouts;
    protected override void OnLayout(LayoutEventArgs levent)
    {
        Interlocked.Increment(ref Layouts);
        base.OnLayout(levent);
    }
    private readonly ComboBox sessions = new SearchableComboBox { Name = "Sessions", DropDownStyle = ComboBoxStyle.DropDownList, Width = 680, DropDownWidth = 500, IntegralHeight = false, DropDownHeight = 240, FormattingEnabled = true, SelectionKey = item => ((SessionInfo)item).Id };
    private readonly ComboBox mode = new SearchableComboBox { Name = "Mode", DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly DateTimePicker from = new WheelSafeDateTimePicker { Name = "From", Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd HH:mm:ss", Width = 205 };
    private readonly DateTimePicker to = new WheelSafeDateTimePicker { Name = "To", Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd HH:mm:ss", Width = 205 };
    private readonly ComboBox first = new SearchableComboBox { Name = "FirstMessage", DropDownStyle = ComboBoxStyle.DropDownList, Width = 350 };
    private readonly ComboBox last = new SearchableComboBox { Name = "LastMessage", DropDownStyle = ComboBoxStyle.DropDownList, Width = 350 };
    private readonly CheckBox chartMode = new ModernCheckBox { Text = "显示图表", AutoSize = true, AccessibleName = "单会话显示图表", Margin = new Padding(0, 5, 10, 0) };
    private readonly CheckBox cumulative = new ModernCheckBox { Text = "累计 Token", AutoSize = true, AccessibleName = "单会话显示累计Token", Margin = new Padding(10, 5, 0, 0) };
    private readonly CheckBox cumulativeCost = new ModernCheckBox { Text = "累计费用估算", AutoSize = true, AccessibleName = "单会话显示累计API估算", Margin = new Padding(10, 5, 0, 0) };
    private readonly ChoiceSegments series = new() { AccessibleName = "单会话用量系列" };
    private readonly MetricsStrip metrics = new();
    private readonly UsageTrend trend = new() { Visible = false };
    private readonly FlowLayoutPanel messageRow = Row(), dateRow = Row();
    private SpeedWindow? speedWindow;
    private readonly Label summary = new() { Name = "Summary", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8), Text = "正在发现本地日志…" };
    private readonly Label status = new() { Name = "Status", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
    private readonly Label location = new() { AutoSize = true, MaximumSize = new Size(900, 0) };
    private readonly DataGridView grid = DashboardStyle.Grid(("完成时间 · 北京时间", 165, false), ("模型", 165, false), ("输入", 120, true), ("缓存输入", 120, true), ("输出", 110, true), ("推理子集", 110, true), ("耗时 s", 95, true), ("tok/s", 90, true), ("计时依据", 100, false), ("费用估算 USD", 120, true));
    private readonly CancellationTokenSource stop = new();
    private Task? worker;
    private volatile string? selectedId;
    private volatile Selection selection = new("latest");
    private volatile string requestedHome;
    private volatile string? requestedAntigravityHome;
    private volatile string? requestedWorkBuddyHome;
    private volatile string[] requestedLogs;
    private int refreshVersion;
    private int postPending;
    private bool binding;
    private Sample[] shownSamples = [];
    private SessionInfo[] shownSessions = [];
    private Dictionary<string, string> sessionLabels = [];
    private UserMessage[] shownMessages = [];
    private bool gridHasData;
    private readonly bool collect;
    private readonly HistorySettings displaySettings;
    private readonly HoverTip valueTooltip = new();

    public MainWindow(bool collect = true, string? home = null, string[]? logs = null, HistorySettings? displaySettings = null, string? antigravityHome = null, string? workbuddyHome = null)
    {
        Icon = AppBranding.WindowIcon;
        this.collect = collect;
        this.displaySettings = displaySettings ?? HistorySettings.Load(Path.Combine(AppContext.BaseDirectory, "data"));
        requestedHome = home ?? SessionCatalog.DefaultHome;
        requestedAntigravityHome = antigravityHome;
        requestedWorkBuddyHome = workbuddyHome;
        requestedLogs = logs ?? [];
        Text = "Agent Token Monitor · 单会话用量";
        Font = Presentation.TextFont(9); BackColor = DashboardStyle.Ground; ForeColor = DashboardStyle.Ink;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1280, 860);
        MinimumSize = new Size(1060, 720);
        AutoScaleMode = AutoScaleMode.Dpi;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 10, ColumnCount = 1, Padding = new Padding(24, 20, 24, 14) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (float height in new float[] { 76, 0, 0, 0, 88, 0, 0, 0, 100, 0 }) layout.RowStyles.Add(new(height == 100 ? SizeType.Percent : height == 0 ? SizeType.AutoSize : SizeType.Absolute, height));
        var heading = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        heading.Controls.Add(new Label { Text = "单会话用量", Font = Presentation.TextFont(18), AutoSize = true, Margin = Padding.Empty });
        heading.Controls.Add(location); layout.Controls.Add(heading, 0, 0);
        var sources = Row();
        var refresh = DashboardStyle.Button("刷新", true); refresh.Name = "Refresh";
        var folder = DashboardStyle.Button("日志目录…");
        var files = DashboardStyle.Button("离线日志…");
        sources.Controls.AddRange([new Label { Text = "会话", AutoSize = true, Padding = new Padding(0, 8, 0, 0) }, sessions, refresh, folder, files]);
        var ranges = Row();
        mode.Items.AddRange(["最近响应", "整个会话", "时间范围", "消息区间", "选中响应"]); mode.SelectedIndex = 0;
        var apply = DashboardStyle.Button("应用统计范围"); apply.Name = "Apply";
        dateRow.Dock = DockStyle.None;
        dateRow.Controls.AddRange([new Label { Text = "从", AutoSize = true }, from, new Label { Text = "至", AutoSize = true }, to]);
        var speed = DashboardStyle.Button("速度小窗");
        ranges.Controls.AddRange([mode, dateRow, apply, speed]);
        from.Value = DateTime.Today; to.Value = DateTime.Now;
        messageRow.Controls.AddRange([new Label { Text = "首条用户消息", AutoSize = true }, first, new Label { Text = "末条", AutoSize = true }, last]);
        var chartTools = Row();
        var chartHint = new Label { Text = "放大窗口以查看图表", ForeColor = DashboardStyle.Muted, AutoSize = true, Padding = new Padding(8, 5, 0, 0), Visible = false };
        series.Items.AddRange(["输入与输出", "仅输入", "仅输出"]); series.SelectedIndex = 0;
        chartTools.Controls.AddRange([chartMode, series, cumulative, cumulativeCost, chartHint]);
        layout.Controls.Add(sources, 0, 1);
        layout.Controls.Add(ranges, 0, 2); layout.Controls.Add(messageRow, 0, 3);
        layout.Controls.Add(metrics, 0, 4); layout.Controls.Add(summary, 0, 5); layout.Controls.Add(chartTools, 0, 6);
        layout.Controls.Add(trend, 0, 7);
        var responseIsland = new WarmIsland();
        responseIsland.Controls.Add(grid);
        layout.Controls.Add(responseIsland, 0, 8); layout.Controls.Add(status, 0, 9);
        grid.Name = "Responses"; grid.VirtualMode = true;
        summary.BackColor = DashboardStyle.Surface; summary.ForeColor = status.ForeColor = location.ForeColor = DashboardStyle.Muted;
        summary.Padding = new Padding(12, 8, 12, 8);
        Controls.Add(layout);
        summary.MaximumSize = status.MaximumSize = location.MaximumSize = new Size(ClientSize.Width - 45, 0);
        void FitLayout()
        {
            summary.MaximumSize = status.MaximumSize = location.MaximumSize = new Size(Math.Max(300, ClientSize.Width - 60), 0);
            sessions.Width = Math.Max(360, Math.Min(850, ClientSize.Width - 440));
            layout.RowStyles[4].Height = ClientSize.Width - 48 < 1180 ? 132 : 88;
            trend.Visible = chartMode.Checked && ClientSize.Height >= 780;
            series.Enabled = cumulativeCost.Enabled = cumulative.Enabled = chartMode.Enabled = ClientSize.Height >= 780; chartHint.Visible = !chartMode.Enabled;
            layout.RowStyles[7] = new(SizeType.Absolute, trend.Visible ? 185 : 0);
        }
        SizeChanged += (_, _) => FitLayout(); chartMode.CheckedChanged += (_, _) => { trend.Cumulative = cumulative.Checked; FitLayout(); }; FitLayout();
        cumulative.CheckedChanged += (_, _) => { trend.Cumulative = cumulative.Checked; };
        cumulativeCost.CheckedChanged += (_, _) => trend.CumulativeCost = cumulativeCost.Checked;
        series.SelectedIndexChanged += (_, _) => trend.Series = (UsageSeries)Math.Max(0, series.SelectedIndex);
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        speed.Click += (_, _) => { if (speedWindow is null || speedWindow.IsDisposed) { speedWindow = new SpeedWindow(requestedHome, selectedId, logs: requestedLogs, antigravityHome: requestedAntigravityHome); speedWindow.Show(); } else speedWindow.Activate(); };
        grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex >= shownSamples.Length) return;
            var s = shownSamples[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => s.At.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds((long)s.At.Value).ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm:ss") : "未知",
                1 => s.Effort is { Length: > 0 } eff ? $"{s.Model ?? "未知"} ({eff})" : s.Model ?? "未知", 2 => Show(s.Usage.Input), 3 => Show(s.Usage.Cached), 4 => Show(s.Usage.Output), 5 => Show(s.Usage.Reasoning),
                6 => s.DurationMs is double ms ? (ms / 1000).ToString("F3") : "—",
                7 => s.Rate?.ToString("F2") ?? "—", 8 => s.Basis == "stream" ? (s.TtftMs.HasValue ? "流起点(含TTFT)" : "流起点") : "请求起点", 9 => SampleCost([s]).Display, _ => null
            };
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= shownSamples.Length) return;
            var sample = shownSamples[e.RowIndex];
            string? Tip(long? value) => value is long n ? UsageDisplay.TokenTooltip(n, this.displaySettings.CompactNumbers) : null;
            e.ToolTipText = e.ColumnIndex switch
            {
                2 => Tip(sample.Usage.Input),
                3 => Tip(sample.Usage.Cached),
                4 => Tip(sample.Usage.Output),
                5 => Tip(sample.Usage.Reasoning),
                6 or 8 => sample.TtftMs is double ttft ? $"流式耗时 {(sample.DurationMs ?? 0) / 1000:F3} s · TTFT {ttft / 1000:F3} s" : null,
                9 => Presentation.CostTip(SampleCost([sample])),
                _ => null
            };
        };
        sessions.Format += (_, e) => { if (e.ListItem is SessionInfo session) e.Value = sessionLabels.GetValueOrDefault(session.Id) ?? "未命名会话"; };
        sessions.SelectedIndexChanged += (_, _) =>
        {
            if (binding) return;
            selectedId = (sessions.SelectedItem as SessionInfo)?.Id;
            selection = new("latest"); mode.SelectedIndex = 0;
            summary.Text = "正在加载所选会话…";
            shownSamples = []; grid.RowCount = 0;
            Interlocked.Increment(ref refreshVersion);
        };
        refresh.Click += (_, _) => Interlocked.Increment(ref refreshVersion);
        apply.Click += (_, _) => ApplySelection();
        folder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "选择包含 sessions / archived_sessions 的 Codex 数据目录", InitialDirectory = requestedHome };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            requestedHome = dialog.SelectedPath; requestedLogs = []; selectedId = null;
            Interlocked.Increment(ref refreshVersion);
        };
        files.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "本地会话日志 (*.jsonl;*.db)|*.jsonl;*.db|Codex JSONL|*.jsonl|Antigravity SQLite|*.db", Multiselect = true, Title = "选择本地日志（支持 Codex JSONL 或 Antigravity 会话库）" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { requestedLogs = dialog.FileNames.Select(JsonlTail.SafeSourcePath).ToArray(); }
            catch (ArgumentException ex) { status.Text = ex.Message; return; }
            selectedId = null; Interlocked.Increment(ref refreshVersion);
        };
        mode.SelectedIndexChanged += (_, _) => SetRangeControls();
        SetRangeControls();
        Shown += (_, _) => { if (this.collect) worker = Task.Run(CollectAsync); };
        FormClosed += (_, _) => { valueTooltip.Dispose(); stop.Cancel(); if (worker is null) stop.Dispose(); else _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default); };
    }
    private static FlowLayoutPanel Row() => new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Padding = new Padding(0, 3, 0, 3) };
    private string Show(long? value) => value is long number ? UsageDisplay.Tokens(number, displaySettings.CompactNumbers) : "—";
    private CostSummary SampleCost(IEnumerable<Sample> samples) => ApiPricing.Estimate(samples.Select((s, i) =>
        new UsageEntry(i.ToString(), "selected", null, "主会话", s.At is double at ? (long)at : null, s.Model ?? "未知模型", "", s.Usage.Input, s.Usage.Cached, s.Usage.Output, s.Usage.Reasoning, "single-session") { Context = s.Context }), displaySettings);
    private void SetRangeControls()
    {
        from.Enabled = to.Enabled = mode.SelectedIndex == 2;
        first.Enabled = last.Enabled = mode.SelectedIndex == 3;
        dateRow.Visible = mode.SelectedIndex == 2; messageRow.Visible = mode.SelectedIndex == 3;
    }
    private void ApplySelection()
    {
        selection = mode.SelectedIndex switch
        {
            0 => new("latest"), 1 => new("session"),
            2 => new("time", new DateTimeOffset(from.Value).ToUnixTimeMilliseconds(), new DateTimeOffset(to.Value).ToUnixTimeMilliseconds()),
            3 => new("messages", FirstId: (first.SelectedItem as UserMessage)?.Id, LastId: (last.SelectedItem as UserMessage)?.Id),
            _ => new("response", ResponseIndex: grid.CurrentCell?.RowIndex)
        };
        Interlocked.Increment(ref refreshVersion);
    }

    private async Task CollectAsync()
    {
        SessionCatalog? catalog = null;
        SessionInfo[] found = [];
        SessionReader? reader = null;
        string? readingId = null;
        string[]? logs = null;
        Selection? applied = null;
        int version = -1;
        DateTime nextDiscovery = DateTime.MinValue;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            do
            {
                stop.Token.ThrowIfCancellationRequested();
                try
                {
                    bool forced = version != Volatile.Read(ref refreshVersion);
                    version = Volatile.Read(ref refreshVersion);
                    if (catalog is null || catalog.Home != requestedHome || !ReferenceEquals(logs, requestedLogs))
                    {
                        logs = requestedLogs; catalog = new(requestedHome, logs, requestedAntigravityHome, requestedWorkBuddyHome); readingId = null;
                        reader?.Dispose(); reader = null; nextDiscovery = DateTime.MinValue;
                    }
                    bool discovery = forced || DateTime.UtcNow >= nextDiscovery;
                    if (discovery)
                    {
                        long clock = System.Diagnostics.Stopwatch.GetTimestamp();
                        found = catalog.Refresh(stop.Token);
                        Interlocked.Add(ref DiscoveryTicks, System.Diagnostics.Stopwatch.GetTimestamp() - clock);
                        nextDiscovery = DateTime.UtcNow.AddSeconds(5);
                    }
                    string? id = selectedId;
                    if (id is null && found.Length > 0) { id = found[0].Id; selectedId = id; selection = new("latest"); }
                    var session = found.FirstOrDefault(s => s.Id == id);
                    bool changed = discovery;
                    if (session is not null)
                    {
                        if (readingId != id) { reader?.Dispose(); reader = new(); readingId = id; changed = true; }
                        long clock = System.Diagnostics.Stopwatch.GetTimestamp();
                        reader!.Update(session.Paths, stop.Token); changed |= reader.Changed;
                        Interlocked.Add(ref ReadTicks, System.Diagnostics.Stopwatch.GetTimestamp() - clock);
                        ParsedBytes = reader.BytesRead; Replays = reader.Reloads;
                    }
                    if (session is null || reader is null)
                    {
                        if (changed || forced)
                        {
                            var emptySessions = found;
                            Post(() => Display(emptySessions, null, [], [], null, "未发现所选会话的可读日志。可选择数据目录或离线 JSONL。", null));
                        }
                        continue;
                    }
                    Selection current = selection;
                    if (!changed && !forced && current == applied) continue;
                    applied = current;
                    long statsClock = System.Diagnostics.Stopwatch.GetTimestamp();
                    var m = reader.Measurements;
                    var samples = m.Samples.ToArray(); var userMessages = m.Messages.ToArray();
                    Statistics? statistics = null;
                    string? error = null;
                    try { statistics = Statistics.Calculate(samples, userMessages, current); }
                    catch (ArgumentException ex) { error = ex.Message; }
                    string diagnostics = $"状态：{m.Stage}；响应 {samples.Length}；重复记录 {m.DuplicateRecords}；坏行 {reader.MalformedLines}；"
                        + $"超长行 {reader.OversizedLines}；字段缺失/无效 {m.InvalidUsage}；缺失时间 {m.MissingTimestamps}；不可读 {reader.Unreadable + catalog.Unreadable}。\r\n"
                        + "tok/s 为响应完成后的平均值；请求计时含首 Token 等待。区间按完成时间筛选，消息末边界为下一条用户消息之前。";
                    if (m.Model is string currentModel) diagnostics += $" 当前日志模型：{currentModel}。";
                    if (reader.Unreadable > 0 || reader.OversizedLines > 0 || reader.MalformedLines > 0) diagnostics += " 结果可能不完整。";
                    if (current.Mode == "latest" && m.Stage is "generating" or "tools") diagnostics += " 当前仍在进行，下方为最近已记录响应。";
                    var currentFound = found;
                    var result = statistics;
                    Interlocked.Add(ref StatisticsTicks, System.Diagnostics.Stopwatch.GetTimestamp() - statsClock);
                    Post(() => Display(currentFound, session, samples, userMessages, result, error ?? diagnostics, current));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
                { string text = $"日志读取暂不可用（{ex.GetType().Name}），后台将重试。"; Post(() => status.Text = text); }
            } while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
        finally { reader?.Dispose(); }
    }
    private void Post(Action action)
    {
        if (stop.IsCancellationRequested || IsDisposed || !IsHandleCreated) return;
        if (Interlocked.Exchange(ref postPending, 1) != 0) return;
        try { BeginInvoke((Action)(() =>
        {
            long clock = System.Diagnostics.Stopwatch.GetTimestamp();
            try { if (!IsDisposed && !stop.IsCancellationRequested) action(); }
            finally
            {
                Interlocked.Add(ref RenderTicks, System.Diagnostics.Stopwatch.GetTimestamp() - clock);
                Interlocked.Increment(ref Renders);
                Interlocked.Exchange(ref postPending, 0);
            }
        })); }
        catch (InvalidOperationException) { Interlocked.Exchange(ref postPending, 0); }
    }
    private void Display(SessionInfo[] found, SessionInfo? session, Sample[] samples, UserMessage[] userMessages,
        Statistics? statistics, string diagnostics, Selection? current)
    {
        if (session is not null && session.Id != selectedId) return;
        binding = true;
        try
        {
            if (!shownSessions.Select(s => s.ToString()).SequenceEqual(found.Select(s => s.ToString())))
            {
                sessionLabels = SessionLabels.Create(found);
                sessions.Items.Clear(); sessions.Items.AddRange(found); shownSessions = found;
                sessions.SelectedIndex = Array.FindIndex(found, s => s.Id == selectedId);
            }
            if (!shownMessages.Select(m => m.Id).SequenceEqual(userMessages.Select(m => m.Id)))
            {
                string? a = (first.SelectedItem as UserMessage)?.Id, b = (last.SelectedItem as UserMessage)?.Id;
                first.Items.Clear(); last.Items.Clear(); first.Items.AddRange(userMessages); last.Items.AddRange(userMessages);
                if (userMessages.Length > 0)
                {
                    first.SelectedIndex = Math.Max(0, Array.FindIndex(userMessages, m => m.Id == a));
                    last.SelectedIndex = b is null ? userMessages.Length - 1 : Math.Max(0, Array.FindIndex(userMessages, m => m.Id == b));
                }
                shownMessages = userMessages;
            }
        }
        finally { binding = false; }
        bool countChanged = shownSamples.Length != samples.Length;
        bool contentChanged = !shownSamples.SequenceEqual(samples);
        shownSamples = samples;
        if (contentChanged || !gridHasData)
        {
            grid.RowCount = samples.Length;
            grid.Invalidate();
            gridHasData = true;
        }
        if (countChanged && samples.Length > 0 && current?.Mode == "latest") grid.FirstDisplayedScrollingRowIndex = samples.Length - 1;
        location.Text = requestedLogs.Length > 0 ? $"离线日志：{requestedLogs.Length} 个文件；只读" : $"数据目录：{requestedHome}；只读";
        valueTooltip.SetToolTip(sessions, Presentation.ShortTip(session?.Title ?? "选择要监控的会话。", 2));
        var chosen = statistics is not null ? Statistics.SelectSamples(samples, userMessages, current ?? new()) : [];
        var entries = chosen.Select((s, i) => new UsageEntry(i.ToString(), selectedId ?? "selected", null, "主会话", s.At is double timestamp ? (long)timestamp : null, s.Model ?? "未知模型", s.ProjectPath ?? "", s.Usage.Input, s.Usage.Cached, s.Usage.Output, s.Usage.Reasoning, "single-session") { Context = s.Context }).ToArray();
        var cost = ApiPricing.Estimate(entries, displaySettings);
        metrics.Totals = UsageTotals.Of(entries); metrics.SetPresentation(displaySettings.CompactNumbers, cost);
        trend.Scope = "单会话 · 当前统计范围"; trend.SetDays(HistoryQuery.Daily(entries, settings: displaySettings), entries, displaySettings);
        if (statistics is null) summary.Text = session is null ? "暂无可用统计（不代表用量为零）。" : "统计范围无效，请调整后应用。";
        else if (statistics.SampleCount == 0) summary.Text = "所选范围尚无 Token 用量记录（不代表用量为零）。";
        else
        {
            var r = statistics;
            string age = samples.LastOrDefault()?.At is double at ? DateTimeOffset.FromUnixTimeMilliseconds((long)at).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "未知";
            summary.Text = $"模型：{(r.Models.Length == 0 ? "未知" : string.Join(", ", r.Models))}    tok/s：{r.Rate?.ToString("F2") ?? "—"}    输出：{UsageDisplay.Tokens(r.OutputTokens, displaySettings.CompactNumbers)}\r\n"
                + $"响应：{r.SampleCount} · 有效耗时 {r.DurationSeconds:F3} s · 计时覆盖：{r.TimedSamples}/{r.SampleCount} · 缓存覆盖 {r.CacheSamples}/{r.SampleCount} · 最新完成 {age}";
            valueTooltip.SetToolTip(summary, Presentation.ShortTip($"输入 {UsageDisplay.Tokens(r.AllInputTokens)} / 输出 {UsageDisplay.Tokens(r.OutputTokens)} Token\n缓存命中率 {r.CachePercent?.ToString("F2") ?? "—"}%\n{Presentation.CostTip(cost).Split('\n')[0]}"));
        }
        status.Text = diagnostics;
    }
}
