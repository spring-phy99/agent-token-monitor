using System.Diagnostics;
using System.Windows.Forms.Automation;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class StatisticsDetailsDialog : ThemedForm
{
    internal bool HistoricalMergeChanged { get; private set; }

    public StatisticsDetailsDialog(string description, RealtimeObservation[]? pending = null, HistorySettings? settings = null,
        QuotaTrendData? quotaHistory = null, string? quotaError = null, string? samplingStatus = null,
        Func<bool, Task<QuotaPageSnapshot>>? reloadQuota = null)
    {
        Text = "统计详情"; Font = Presentation.TextFont(); BackColor = DashboardStyle.Ground; ForeColor = DashboardStyle.Ink;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(840, 560); MinimumSize = new Size(640, 400);
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(20);
        var pagesHost = new Panel { Dock = DockStyle.Fill };
        var bodyHost = new WarmIsland();
        var body = new TextBox { Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ForeColor = DashboardStyle.Ink,
            Font = Presentation.TextFont(), Text = description.ReplaceLineEndings(Environment.NewLine), AccessibleName = "采集详情正文" };
        bodyHost.Controls.Add(body);
        bodyHost.SizeChanged += (_, _) =>
        {
            int inset = Math.Max(bodyHost.LogicalToDeviceUnits(16), (bodyHost.ClientSize.Width - bodyHost.LogicalToDeviceUnits(700)) / 2);
            int vertical = bodyHost.LogicalToDeviceUnits(14);
            var padding = new Padding(inset, vertical, inset, vertical);
            if (bodyHost.Padding != padding) bodyHost.Padding = padding;
        };
        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0), ColumnCount = 2, RowCount = 1 };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        var leftOpts = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
        if (settings is not null)
        {
            var mergeCheck = new ModernCheckBox
            {
                Text = "历史日期归并（2025-11-03 → 2026-04-19）",
                Checked = settings.UseHistoricalDateMerge,
                AutoSize = true,
                AccessibleName = "历史日期归并",
                Margin = new Padding(0, 5, 0, 0)
            };
            mergeCheck.CheckedChanged += (_, _) =>
            {
                settings.UseHistoricalDateMerge = mergeCheck.Checked;
                HistoricalMergeChanged = true;
            };
            leftOpts.Controls.Add(mergeCheck);
        }
        var rightActions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        var close = DashboardStyle.Button("关闭", primary: true); close.DialogResult = DialogResult.OK; rightActions.Controls.Add(close);
        if (pending is { Length: > 0 })
        {
            var observations = DashboardStyle.Button($"待对账记录 ({pending.Length:N0})");
            observations.Click += (_, _) => { using var dialog = new PendingObservationsDialog(pending); dialog.ShowDialog(this); };
            rightActions.Controls.Add(observations);
        }
        footer.Controls.Add(leftOpts, 0, 0);
        footer.Controls.Add(rightActions, 1, 0);
        pagesHost.Controls.Add(bodyHost);
        Controls.Add(pagesHost);
        if (quotaHistory is not null || quotaError is not null || reloadQuota is not null)
        {
            // The summary and selectors share the viewport with the plot, including at 125–150% DPI.
            void FitMinimum() => MinimumSize = SizeFromClientSize(LogicalToDeviceUnits(new Size(620, 480)));
            HandleCreated += (_, _) => FitMinimum();
            DpiChanged += (_, _) => FitMinimum();
            var initial = quotaHistory is null && quotaError is null ? null : new QuotaPageSnapshot(quotaHistory, quotaError, samplingStatus);
            var quota = new QuotaHistoryPage(reloadQuota, initial) { Dock = DockStyle.Fill, Visible = false };
            pagesHost.Controls.Add(quota);
            var pages = new ChoiceSegments { AccessibleName = "统计详情分页", Margin = Padding.Empty };
            pages.Items.AddRange(["采集详情", "额度记录"]);
            pages.SelectedIndex = 0;
            pages.SelectedIndexChanged += (_, _) =>
            {
                bool showQuota = pages.SelectedIndex == 1;
                bodyHost.Visible = !showQuota;
                quota.Visible = showQuota;
                leftOpts.Visible = !showQuota;
                foreach (Control action in rightActions.Controls)
                    if (action != close) action.Visible = !showQuota;
            };
            var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(0, 0, 0, 8) };
            header.Controls.Add(pages);
            Controls.Add(header);
        }
        Controls.Add(footer); AcceptButton = close; CancelButton = close;
        Shown += (_, _) => { body.Select(0, 0); ActiveControl = close; };
    }
}

internal sealed class PendingObservationsDialog : ThemedForm
{
    internal PendingObservationsDialog(RealtimeObservation[] observations)
    {
        Text = "待对账的本机观测"; Font = Presentation.TextFont(); StartPosition = FormStartPosition.CenterParent;
        ClientSize = new(1100, 560); MinimumSize = new(800, 400);
        var grid = DashboardStyle.Grid(("记录时间 · 北京时间", 185, false), ("会话", 280, false), ("模型", 170, false),
            ("输入", 130, true), ("缓存输入", 130, true), ("输出", 120, true), ("原因", 420, false));
        grid.VirtualMode = true;
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= observations.Length) return;
            var item = observations[e.RowIndex]; var row = item.Entry;
            e.Value = e.ColumnIndex switch { 0 => row.At is long at ? DateTimeOffset.FromUnixTimeMilliseconds(at).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss.fff") : "未知", 1 => row.ThreadId,
                2 => row.Model, 3 => row.Input, 4 => row.Cached, 5 => row.Output, 6 => item.Reason, _ => null };
        };
        grid.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < observations.Length) e.ToolTipText = observations[e.RowIndex].Reason; };
        grid.RowCount = observations.Length;
        var note = new Label { Dock = DockStyle.Top, Height = 60, Padding = new(12), Text = "这些观测仍保留在本机，但缺少足够依据判断与日志记录是否重叠。\n它们没有混入已归属记录统计；本表的输入、输出也不能直接相加到主总量。", AutoEllipsis = true };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new(8) };
        var close = DashboardStyle.Button("关闭"); close.DialogResult = DialogResult.OK; footer.Controls.Add(close);
        Controls.Add(grid); Controls.Add(note); Controls.Add(footer); AcceptButton = close; CancelButton = close;
    }
}

internal sealed class ProjectGroupsDialog : ThemedForm
{
    public ProjectGroupsDialog(string[] directories, HistorySettings settings, UsageEntry[]? entries = null, IReadOnlyDictionary<string, string>? titles = null)
    {
        Text = "项目别名与目录合并"; Font = new Font("Microsoft YaHei UI", 9); StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(900, 510); MinimumSize = new Size(680, 400);
        var grid = DashboardStyle.Grid(("工作目录（原始归属）", 440, false), ("别名 / 分组", 180, false), ("来源", 130, false), ("会话示例", 360, false));
        grid.ReadOnly = false; grid.Columns[0].ReadOnly = grid.Columns[2].ReadOnly = grid.Columns[3].ReadOnly = true;
        foreach (string path in directories)
        {
            string examples = string.Join("；", (entries ?? []).Where(e => HistorySettings.NormalizePath(e.Project) == HistorySettings.NormalizePath(path)).Select(e => e.ThreadId).Distinct().Take(3).Select(id => titles?.GetValueOrDefault(id) ?? id));
            int i = grid.Rows.Add(path, settings.Projects.FirstOrDefault(p => HistorySettings.NormalizePath(p.Directory) == HistorySettings.NormalizePath(path))?.Name ?? "", settings.ProjectOrigin(path), examples);
            grid.Rows[i].Cells[0].ToolTipText = path; grid.Rows[i].Cells[3].ToolTipText = examples;
        }
        var note = new Label { Text = "这里按日志中的工作目录归属，并非 Codex 侧栏项目。未填写别名的“Codex 日期目录”与无目录会话会自动归入“未分类任务”。\n填写别名可将其拆分或合并为自定义项目；右侧会话示例可帮助辨认。", Dock = DockStyle.Top, Height = 70, Padding = new Padding(12), AutoSize = false };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(12), FlowDirection = FlowDirection.RightToLeft };
        var save = DashboardStyle.Button("保存分组", true); var cancel = DashboardStyle.Button("取消"); cancel.DialogResult = DialogResult.Cancel;
        save.Click += (_, _) =>
        {
            grid.EndEdit();
            settings.Projects = grid.Rows.Cast<DataGridViewRow>().Select(r => new ProjectRule(Convert.ToString(r.Cells[0].Value) ?? "", Convert.ToString(r.Cells[1].Value)?.Trim() ?? ""))
                .Where(p => p.Name.Length > 0).ToList();
            DialogResult = DialogResult.OK;
        };
        bottom.Controls.AddRange([save, cancel]); Controls.Add(grid); Controls.Add(note); Controls.Add(bottom); AcceptButton = save; CancelButton = cancel;
    }
}

internal sealed class RequestDetailsDialog : ThemedForm
{
    public RequestDetailsDialog(string title, UsageEntry[] rows, HistorySettings settings)
    {
        Text = "自身请求 · " + title; Font = new Font("Microsoft YaHei UI", 9); StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1140, 600); MinimumSize = new Size(800, 400);
        var grid = DashboardStyle.Grid(("完成时间 · 北京时间", 190, false), ("模型", 190, false), ("输入", 140, true), ("缓存输入", 140, true), ("输出", 120, true), ("推理子集", 120, true), ("总Token", 150, true), ("费用估算 · USD", 150, true), ("来源", 120, false), ("计费状态", 220, false), ("计费依据", 360, false));
        DashboardStyle.ConfigureNumbers(grid, () => settings.CompactNumbers);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(10) };
        Button previous = DashboardStyle.GhostButton("上一页"), next = DashboardStyle.GhostButton("下一页");
        var label = new Label { AutoSize = true, ForeColor = DashboardStyle.Muted, Padding = new Padding(10, 8, 0, 0) }; footer.Controls.AddRange([previous, next, label]);
        int page = 0; rows = rows.OrderByDescending(e => e.At).ToArray();
        void ShowPage()
        {
            grid.Rows.Clear();
            foreach (var e in rows.Skip(page * 200).Take(200))
            {
                int i = grid.Rows.Add(e.At is long at ? DateTimeOffset.FromUnixTimeMilliseconds(at).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss") : "时间未知", e.ModelWithEffort, Number(e.Input), Number(e.Cached), Number(e.Output), Number(e.Reasoning), e.Total, "", e.Evidence, BillingPolicy.Status(e), BillingPolicy.Evidence(e));
                DashboardStyle.SetCost(grid.Rows[i].Cells[7], ApiPricing.Estimate([e], settings));
                if (!e.IsAntigravity) grid.Rows[i].Cells[8].ToolTipText = $"Codex 登录渠道：{PaymentChannelSummary.Label(e.PaymentChannel)}";
            }
            previous.Enabled = page > 0; next.Enabled = (page + 1) * 200 < rows.Length;
            label.Text = $"第 {page + 1} / {Math.Max(1, (int)Math.Ceiling(rows.Length / 200d))} 页 · 共 {rows.Length:N0} 条自身请求 · 子任务在各自会话中查看";
        }
        previous.Click += (_, _) => { page--; ShowPage(); }; next.Click += (_, _) => { page++; ShowPage(); };
        var trend = new UsageTrend { Height = 190, Dock = DockStyle.Top, Scope = "当前会话自身" };
        var mode = new ModernCheckBox { Text = "显示图表", AutoSize = true, AccessibleName = "请求显示图表", Margin = new Padding(0, 4, 10, 0) };
        var cumulative = new ModernCheckBox { Text = "累计 Token", AutoSize = true, AccessibleName = "请求显示累计Token", Margin = new Padding(10, 4, 0, 0) };
        var cumulativeCost = new ModernCheckBox { Text = "累计费用估算", AutoSize = true, AccessibleName = "请求显示累计API估算", Margin = new Padding(10, 4, 0, 0) };
        var series = new ChoiceSegments { AccessibleName = "请求用量系列" };
        series.Items.AddRange(["输入与输出", "仅输入", "仅输出"]); series.SelectedIndex = 0;
        footer.Controls.AddRange([mode, series, cumulative, cumulativeCost]); footer.AutoSize = true;
        cumulative.CheckedChanged += (_, _) => trend.Cumulative = cumulative.Checked;
        cumulativeCost.CheckedChanged += (_, _) => trend.CumulativeCost = cumulativeCost.Checked;
        series.SelectedIndexChanged += (_, _) => trend.Series = (UsageSeries)Math.Max(0, series.SelectedIndex);
        trend.SetDays(HistoryQuery.Daily(rows, settings: settings), rows, settings); trend.Visible = false;
        mode.CheckedChanged += (_, _) => { trend.Cumulative = cumulative.Checked; trend.Visible = mode.Checked; };
        Controls.Add(grid); Controls.Add(trend); Controls.Add(footer); ShowPage();
        static object Number(long? value) => value.HasValue ? value.Value : "—";
    }
}

internal sealed class PricesDialog : ThemedForm
{
    public PricesDialog(IEnumerable<string> models, HistorySettings settings)
    {
        Text = "模型单价 · API 等价估算"; Font = new Font("Microsoft YaHei UI", 9); StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1050, 620); MinimumSize = new Size(850, 480); AutoScaleMode = AutoScaleMode.Dpi;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.AutoSize));
        var grid = DashboardStyle.Grid(("模型（精确匹配）", 210, false), ("普通输入 / 百万", 140, false), ("缓存输入 / 百万", 140, false), ("输出 / 百万", 130, false), ("单价来源", 360, false));
        grid.ReadOnly = false; grid.Columns[0].ReadOnly = grid.Columns[4].ReadOnly = true;
        grid.AccessibleName = "每百万 Token 的美元单价";
        foreach (string model in models.Concat(ApiPricing.Defaults.Select(p => p.Model)).Concat(settings.Prices.Select(p => p.Model)).Distinct(StringComparer.OrdinalIgnoreCase).Order())
        {
            var price = ApiPricing.Find(model, settings);
            int row = grid.Rows.Add(model, price?.Input.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", price?.Cached.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", price?.Output.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", price?.Source ?? "未设置本地单价");
            grid.Rows[row].Tag = model;
            grid.Rows[row].Cells[4].ToolTipText = price?.Source ?? "本地单价表尚未覆盖此模型；可填写三项单价。";
        }
        var note = new Label { Anchor = AnchorStyles.Left | AnchorStyles.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 12), ForeColor = DashboardStyle.Muted,
            Text = $"单位：USD / 100 万 Token。内置价按普通档短上下文估算，核对于 {ApiPricing.VerifiedOn}。Fast 加价见“统计详情”。\n"
                + "分别按未缓存输入、缓存输入和输出计价。推理 Token 已含在输出中。已确认的免费审批按 $0 计。\n"
                + "自定义价格需填齐三项，范围 0–1,000,000，小数点用 .。全部留空可恢复内置价。" };
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 12, 0, 0) };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        var save = DashboardStyle.Button("保存单价", true); var cancel = DashboardStyle.Button("取消"); cancel.DialogResult = DialogResult.Cancel;
        var tip = new ToolTip { InitialDelay = 250 };
        Disposed += (_, _) => tip.Dispose();
        var treatAllReviewFree = new ModernCheckBox { Text = "全部 auto-review 按免费处理", AutoSize = true, Checked = settings.TreatAllReviewFree, Margin = new Padding(12, 4, 0, 0), AccessibleName = "全部自动审批按免费处理" };
        tip.SetToolTip(treatAllReviewFree, "将早期历史与无身份补采的 codex-auto-review 一并按 $0 免费审批处理（仍保留 Token 统计）。");
        var reviewReference = new ModernCheckBox { Text = "auto-review 按 Luna 参考估算", AutoSize = true, Checked = settings.UseReviewReference, Margin = new Padding(12, 4, 0, 0), AccessibleName = "自动审查参考估算" };
        tip.SetToolTip(reviewReference, "按 GPT-5.6 Luna 单价估算 auto-review 情景参考金额（仅提示用，不计入正式估算总费用）。");
        var message = new Label { Dock = DockStyle.Fill, AutoSize = true, ForeColor = DashboardStyle.Danger, Margin = Padding.Empty, AccessibleName = "单价输入提示" };
        void FitText()
        {
            int width = Math.Max(1, layout.ClientSize.Width - layout.Padding.Horizontal);
            int noteWidth = layout.ClientSize.Height >= 520 ? Math.Min(width, 700) : width;
            note.MaximumSize = new Size(noteWidth, 0);
            message.MaximumSize = new Size(width, 0);
        }
        layout.SizeChanged += (_, _) => FitText();
        save.Click += (_, _) =>
        {
            message.Text = "";
            foreach (DataGridViewRow row in grid.Rows) { row.ErrorText = ""; foreach (DataGridViewCell cell in row.Cells) cell.ErrorText = ""; }
            grid.EndEdit(); var overrides = new List<ModelPrice>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                string model = Convert.ToString(row.Cells[0].Value)!;
                string[] cells = Enumerable.Range(1, 3).Select(i => Convert.ToString(row.Cells[i].Value)?.Trim() ?? "").ToArray();
                if (cells.All(string.IsNullOrEmpty)) continue;
                decimal[] values = new decimal[3]; int invalid = -1;
                for (int i = 0; i < 3; i++)
                    if (!(decimal.TryParse(cells[i], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out values[i]) && values[i] >= 0 && values[i] <= 1_000_000m) && invalid < 0) invalid = i;
                if (invalid >= 0)
                {
                    message.Text = $"{model}：请填齐三项 0–1,000,000 的单价，小数点用 .；或全部留空恢复内置价。";
                    var cell = row.Cells[invalid + 1]; cell.ErrorText = "请输入 0–1,000,000 的单价，小数点用 .";
                    grid.CurrentCell = cell; grid.Focus(); grid.BeginEdit(true);
                    message.AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionAborted,
                        AutomationNotificationProcessing.ImportantMostRecent, message.Text);
                    return;
                }
                var builtIn = ApiPricing.Defaults.FirstOrDefault(p => p.Model.Equals(model, StringComparison.OrdinalIgnoreCase));
                if (builtIn is null || builtIn.Input != values[0] || builtIn.Cached != values[1] || builtIn.Output != values[2])
                    overrides.Add(new(model, values[0], values[1], values[2]));
            }
            settings.Prices = overrides; settings.UseReviewReference = reviewReference.Checked; settings.TreatAllReviewFree = treatAllReviewFree.Checked; DialogResult = DialogResult.OK;
        };
        actions.Controls.AddRange([save, cancel, treatAllReviewFree, reviewReference]); footer.Controls.Add(message, 0, 0); footer.Controls.Add(actions, 0, 1);
        var priceIsland = new WarmIsland();
        priceIsland.Controls.Add(grid);
        layout.Controls.Add(note, 0, 0); layout.Controls.Add(priceIsland, 0, 1); layout.Controls.Add(footer, 0, 2); Controls.Add(layout); FitText();
        AcceptButton = save; CancelButton = cancel;
    }
}

internal sealed class ScheduleDialog : ThemedForm
{
    public ScheduleDialog(string home, string dataDirectory, HistorySettings settings)
    {
        Text = "本地定时统计"; Font = Presentation.TextFont(); StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 290); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; AutoScaleMode = AutoScaleMode.Dpi;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var enabled = new ModernCheckBox { Text = "启用 Windows 每日定时统计", Checked = settings.DailyTime is not null, AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        var timeRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 0, 0, 14) };
        var time = new WheelSafeDateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 104, Value = DateTime.Today.AddHours(9), Margin = Padding.Empty };
        if (TimeOnly.TryParse(settings.DailyTime, out var stored)) time.Value = DateTime.Today.Add(stored.ToTimeSpan());
        timeRow.Controls.AddRange([new Label { Text = "执行时间（北京时间）", AutoSize = true, ForeColor = DashboardStyle.Muted, Margin = new Padding(0, 5, 10, 0) }, time]);
        var note = new Label { Anchor = AnchorStyles.Left | AnchorStyles.Top, AutoSize = true, MaximumSize = new Size(510, 0), Margin = new Padding(0, 0, 0, 14), ForeColor = DashboardStyle.Muted,
            Text = "按北京时间选择时间（会换算为本机任务时间）。\n当前用户已登录时运行，可锁屏；关闭监控窗口不影响。\n错过后由 Windows 补跑，打开工具也会补齐。\n只运行本地代码，不调用模型。未指定时间时不会自动安装任务。" };
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        var save = DashboardStyle.Button("保存设置", true);
        var message = new Label { Dock = DockStyle.Fill, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0), ForeColor = DashboardStyle.Muted };
        save.Click += async (_, _) =>
        {
            save.Enabled = false; message.ForeColor = DashboardStyle.Muted; message.Text = "正在更新本机任务…";
            try
            {
                string executable = Path.Combine(AppContext.BaseDirectory, "CodexTokenMonitor.exe");
                string script = Path.Combine(AppContext.BaseDirectory, "scripts", "install-daily-task.ps1");
                string beijing = time.Value.ToString("HH:mm");
                var localTime = new DateTimeOffset(DateTime.Today.Add(time.Value.TimeOfDay), TimeSpan.FromHours(8)).ToLocalTime().ToString("HH:mm");
                bool turnOn = enabled.Checked;
                await Task.Run(() =>
                {
                    var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                    foreach (string value in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Executable", executable, "-CodexHome", home, "-DataDirectory", dataDirectory }) start.ArgumentList.Add(value);
                    if (turnOn) { start.ArgumentList.Add("-At"); start.ArgumentList.Add(localTime); }
                    else start.ArgumentList.Add("-Remove");
                    using var process = Process.Start(start) ?? throw new IOException("无法启动 Windows 任务配置。");
                    string error = process.StandardError.ReadToEnd(); process.StandardOutput.ReadToEnd(); process.WaitForExit();
                    if (process.ExitCode != 0) throw new IOException(error.Trim());
                });
                settings.DailyTime = turnOn ? beijing : null; settings.Save(dataDirectory);
                message.ForeColor = DashboardStyle.Success;
                message.Text = turnOn ? "已启用：每天北京时间 " + beijing : "定时任务已停用";
            }
            catch (Exception ex) { message.ForeColor = DashboardStyle.Danger; message.Text = "未能保存：" + ex.Message; }
            finally { save.Enabled = true; }
        };
        footer.Controls.Add(save, 0, 0); footer.Controls.Add(message, 1, 0);
        layout.Controls.Add(enabled, 0, 0); layout.Controls.Add(timeRow, 0, 1); layout.Controls.Add(note, 0, 2); layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout); AcceptButton = save;
    }
}

internal sealed class ChartModelsDialog : ThemedForm
{
    internal HashSet<string>? SelectedModels { get; private set; }
    internal bool OnlyMajorSelected { get; private set; }

    internal ChartModelsDialog(DashboardGroup[] models, decimal totalTokens, HashSet<string>? currentSelection, bool onlyMajor)
    {
        Text = "选择图表显示的模型";
        Font = Presentation.TextFont();
        BackColor = DashboardStyle.Ground;
        ForeColor = DashboardStyle.Ink;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(460, 520);
        MinimumSize = new Size(380, 380);
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(16);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 10) };
        var selectAll = DashboardStyle.GhostButton("全部显示");
        var selectMajor = DashboardStyle.GhostButton("仅选 ≥1%");
        var clearAll = DashboardStyle.GhostButton("全不选");
        top.Controls.AddRange([selectAll, selectMajor, clearAll]);

        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            BackgroundColor = DashboardStyle.Surface, BorderStyle = BorderStyle.None, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, GridColor = DashboardStyle.Hairline,
            ColumnHeadersHeight = 36, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = DashboardStyle.Surface, ForeColor = DashboardStyle.Ink, SelectionBackColor = DashboardStyle.Selection, SelectionForeColor = DashboardStyle.Ink, Font = Presentation.TextFont(9), Padding = new Padding(6, 0, 6, 0) };
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = DashboardStyle.Header, ForeColor = DashboardStyle.Muted, Font = Presentation.TextFont(8.5f), Padding = new Padding(6, 0, 6, 0), SelectionBackColor = DashboardStyle.Surface };
        grid.RowTemplate.Height = 32;

        var checkCol = new DataGridViewCheckBoxColumn { HeaderText = "显示", Width = 46, MinimumWidth = 46, AutoSizeMode = DataGridViewAutoSizeColumnMode.None };
        var modelCol = new DataGridViewTextBoxColumn { HeaderText = "模型", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 200 };
        var shareCol = new DataGridViewTextBoxColumn { HeaderText = "Token 占比", ReadOnly = true, Width = 86, MinimumWidth = 86, AutoSizeMode = DataGridViewAutoSizeColumnMode.None };
        shareCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        shareCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        var tokenCol = new DataGridViewTextBoxColumn { HeaderText = "总 Token", ReadOnly = true, Width = 96, MinimumWidth = 96, AutoSizeMode = DataGridViewAutoSizeColumnMode.None };
        tokenCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        tokenCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns.AddRange([checkCol, modelCol, shareCol, tokenCol]);

        foreach (var m in models)
        {
            decimal pct = totalTokens > 0 ? 100m * m.Totals.Total / totalTokens : 0m;
            bool isChecked = onlyMajor
                ? (totalTokens <= 0 || m.Totals.Total * 100m >= totalTokens)
                : (currentSelection is null || currentSelection.Contains(m.Name));
            string pctText = totalTokens <= 0 ? "—" : m.Totals.Total > 0 && pct < 0.05m ? "<0.1%" : $"{pct:F1}%";
            int rowIdx = grid.Rows.Add(isChecked, m.Name, pctText, UsageDisplay.Tokens(m.Totals.Total));
            grid.Rows[rowIdx].Tag = (m.Name, pct);
        }

        // Paint each model's exact palette dot directly inside the Model cell.
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 1) return;
            e.PaintBackground(e.CellBounds, true);
            string name = Convert.ToString(e.Value) ?? "";
            using var dotBrush = new SolidBrush(ModelPalette.For(name));
            var prev = e.Graphics!.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.FillEllipse(dotBrush, e.CellBounds.X + 8, e.CellBounds.Y + (e.CellBounds.Height - 9) / 2, 9, 9);
            e.Graphics.SmoothingMode = prev;
            var textRect = new Rectangle(e.CellBounds.X + 23, e.CellBounds.Y, Math.Max(1, e.CellBounds.Width - 27), e.CellBounds.Height);
            TextRenderer.DrawText(e.Graphics, name, e.CellStyle!.Font, textRect, e.CellStyle.ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.Handled = true;
        };
        bool majorMode = onlyMajor;
        grid.CellValueChanged += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 0) majorMode = false; };
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 1)
            {
                bool cur = Convert.ToBoolean(grid.Rows[e.RowIndex].Cells[0].Value);
                grid.Rows[e.RowIndex].Cells[0].Value = !cur;
            }
        };

        selectAll.Click += (_, _) => { foreach (DataGridViewRow r in grid.Rows) r.Cells[0].Value = true; majorMode = false; };
        selectMajor.Click += (_, _) =>
        {
            foreach (DataGridViewRow r in grid.Rows)
            {
                var (_, pct) = ((string, decimal))r.Tag!;
                r.Cells[0].Value = totalTokens <= 0 || pct >= 1m;
            }
            majorMode = true;
        };
        clearAll.Click += (_, _) => { foreach (DataGridViewRow r in grid.Rows) r.Cells[0].Value = false; majorMode = false; };

        var note = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = DashboardStyle.Muted, Padding = new Padding(0, 8, 0, 4), Text = "选择仅应用于图表，明细表显示全部模型。" };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        var ok = DashboardStyle.Button("应用", true);
        var cancel = DashboardStyle.Button("取消"); cancel.DialogResult = DialogResult.Cancel;
        ok.Click += (_, _) =>
        {
            grid.EndEdit();
            var picked = new HashSet<string>(StringComparer.Ordinal);
            foreach (DataGridViewRow r in grid.Rows)
            {
                var (name, _) = ((string, decimal))r.Tag!;
                if (Convert.ToBoolean(r.Cells[0].Value)) picked.Add(name);
            }
            OnlyMajorSelected = majorMode;
            SelectedModels = majorMode || picked.Count == models.Length ? null : picked;
            DialogResult = DialogResult.OK;
        };
        footer.Controls.AddRange([ok, cancel]);
        var listIsland = new WarmIsland();
        listIsland.Controls.Add(grid);
        Controls.AddRange([listIsland, note, footer, top]);
        AcceptButton = ok; CancelButton = cancel;
    }
}
