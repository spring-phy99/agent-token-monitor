using System.Globalization;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class QuotaTrendView : UserControl
{
    private QuotaTrendData data;
    private string? samplingStatus;
    private bool updating;
    private readonly DataGridView summary = DashboardStyle.Grid(
        ("额度池", 180, false), ("5 小时剩余", 86, true), ("周期剩余", 82, true), ("重置时间", 104, false), ("最近观测", 106, false));
    private readonly ChoiceSegments viewMode = new() { AccessibleName = "额度记录视图", Margin = new Padding(0, 0, 12, 0), Visible = false };
    private readonly ChoiceSegments window = new() { AccessibleName = "额度窗口", Margin = new Padding(0, 0, 12, 0) };
    private readonly ChoiceSegments period = new() { AccessibleName = "额度趋势范围", Margin = Padding.Empty };
    private readonly QuotaTrendChart chart = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly WarmIsland trendIsland = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private Panel? creditPanel;
    private Label? creditSummaryLabel, creditNoteLabel;
    private DataGridView? creditDayGrid, creditModelGrid;
    private readonly WarmIsland summaryIsland = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly RowStyle summaryRow = new(SizeType.Absolute);

    internal bool FullHistorySelected => period.SelectedIndex == 3 || (viewMode.Visible && viewMode.SelectedIndex == 1 && !data.IncludesFullHistory);

    internal QuotaTrendView(QuotaTrendData data, string? samplingStatus, Func<Task>? requestFullHistory = null)
    {
        this.data = data;
        this.samplingStatus = samplingStatus;
        BackColor = DashboardStyle.Canvas;
        AccessibleName = "额度记录";
        summary.AccessibleName = "额度摘要";
        summary.TabIndex = 0;
        summary.Dock = DockStyle.Fill;
        summary.ScrollBars = ScrollBars.Vertical;
        summary.AllowUserToResizeColumns = summary.AllowUserToResizeRows = false;
        summary.StandardTab = true;
        summary.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        summary.ColumnHeadersDefaultCellStyle.Padding = summary.DefaultCellStyle.Padding = new Padding(3, 0, 3, 0);
        summary.EnableHeadersVisualStyles = SystemInformation.HighContrast;
        summary.SystemColorsChanged += (_, _) => summary.EnableHeadersVisualStyles = SystemInformation.HighContrast;
        summary.CellFormatting += (_, e) =>
        {
            if (!SystemInformation.HighContrast || e.CellStyle is not { } style) return;
            style.BackColor = SystemColors.Window;
            style.ForeColor = SystemColors.WindowText;
            style.SelectionBackColor = SystemColors.Highlight;
            style.SelectionForeColor = SystemColors.HighlightText;
        };
        foreach (DataGridViewColumn column in summary.Columns)
        {
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.MinimumWidth = 44;
        }
        summary.HandleCreated += (_, _) => FitSummary();
        summary.DpiChangedAfterParent += (_, _) => FitSummary();

        var controls = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Top,
            Padding = new Padding(0, 0, 0, 8), BackColor = DashboardStyle.Surface, TabIndex = 1 };
        viewMode.Items.AddRange(["额度曲线", "WorkBuddy 积分消耗"]);
        viewMode.SelectedIndex = 0;
        window.Items.AddRange(["每周", "5 小时"]); window.SelectedIndex = 0;
        period.Items.AddRange(["近 24 小时", "近 7 天", "近 30 天"]);
        if (requestFullHistory is not null || data.IncludesFullHistory) period.Items.Add("全部历史");
        period.SelectedIndex = 1;
        controls.Controls.AddRange([viewMode, window, period]);
        chart.TabIndex = 2;

        var islands = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Canvas,
            ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        islands.ColumnStyles.Add(new(SizeType.Percent, 100));
        islands.RowStyles.Add(summaryRow);
        islands.RowStyles.Add(new(SizeType.Percent, 100));
        trendIsland.Controls.Add(chart);
        trendIsland.Controls.Add(controls);
        summaryIsland.Controls.Add(summary);
        islands.Controls.Add(summaryIsland, 0, 0);
        islands.Controls.Add(trendIsland, 0, 1);
        Controls.Add(islands);
        SizeChanged += (_, _) => FitSummary();
        summary.CurrentCellChanged += (_, _) =>
        {
            if (updating) return;
            if (viewMode.Visible && viewMode.SelectedIndex == 1) viewMode.SelectedIndex = 0;
            else SelectSeries();
        };
        viewMode.SelectedIndexChanged += async (_, _) =>
        {
            SyncViewMode();
            if (viewMode.SelectedIndex == 1 && !this.data.IncludesFullHistory && requestFullHistory is not null)
                await requestFullHistory();
        };
        window.SelectedIndexChanged += (_, _) =>
        {
            int defaultPeriod = window.SelectedIndex == 0 ? 1 : 0;
            if (FullHistorySelected || period.SelectedIndex == defaultPeriod) SelectSeries();
            else period.SelectedIndex = defaultPeriod;
        };
        period.SelectedIndexChanged += async (_, _) =>
        {
            SelectSeries();
            if (FullHistorySelected && !this.data.IncludesFullHistory && requestFullHistory is not null)
                await requestFullHistory();
        };
        UpdateSnapshot(data, samplingStatus);
    }

    private void EnsureCreditPanel()
    {
        if (creditPanel is not null) return;
        creditPanel = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Visible = false, Margin = Padding.Empty };
        creditSummaryLabel = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 38, ForeColor = DashboardStyle.Ink, Font = Presentation.BoldTextFont(9f), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(2, 0, 2, 0) };
        creditNoteLabel = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 20, ForeColor = DashboardStyle.Muted, Font = Presentation.TextFont(8f), TextAlign = ContentAlignment.TopLeft, Padding = new Padding(2, 0, 2, 4) };
        creditDayGrid = DashboardStyle.Grid(("日期 · 北京时间", 118, false), ("计分请求", 80, true), ("消耗积分", 96, true));
        creditModelGrid = DashboardStyle.Grid(("模型", 160, false), ("计分请求", 76, true), ("消耗积分", 90, true), ("占比", 64, true));
        creditDayGrid.AccessibleName = "WorkBuddy 每日积分消耗";
        creditModelGrid.AccessibleName = "WorkBuddy 按模型积分消耗";
        foreach (var g in new[] { creditDayGrid, creditModelGrid })
        {
            g.Dock = DockStyle.Fill;
            g.ScrollBars = ScrollBars.Vertical;
            g.AllowUserToResizeColumns = g.AllowUserToResizeRows = false;
            g.StandardTab = true;
            foreach (DataGridViewColumn col in g.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
        }
        var creditSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty
        };
        creditSplit.ColumnStyles.Add(new(SizeType.Percent, 48));
        creditSplit.ColumnStyles.Add(new(SizeType.Percent, 52));
        creditSplit.RowStyles.Add(new(SizeType.Percent, 100));
        var dayHost = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Padding = new Padding(0, 0, 10, 0), Margin = Padding.Empty };
        dayHost.Controls.Add(creditDayGrid);
        var modelHost = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Padding = new Padding(10, 0, 0, 0), Margin = Padding.Empty };
        modelHost.Controls.Add(creditModelGrid);
        creditSplit.Controls.Add(dayHost, 0, 0);
        creditSplit.Controls.Add(modelHost, 1, 0);
        creditPanel.Controls.Add(creditSplit);
        creditPanel.Controls.Add(creditNoteLabel);
        creditPanel.Controls.Add(creditSummaryLabel);
        trendIsland.Controls.Add(creditPanel);
        creditPanel.BringToFront();
    }

    private void SyncViewMode()
    {
        bool showCredits = viewMode.Visible && viewMode.SelectedIndex == 1 && data.WorkBuddyCredits is not null && creditPanel is not null;
        chart.Visible = !showCredits;
        if (creditPanel is not null) creditPanel.Visible = showCredits;
        window.Visible = !showCredits;
        period.Visible = !showCredits;
        if (!showCredits) SelectSeries();
    }

    private void FitSummary()
    {
        bool compact = Height < LogicalToDeviceUnits(420);
        int minimum = (summary.DefaultCellStyle.Font ?? Font).Height + LogicalToDeviceUnits(4);
        summary.ColumnHeadersHeight = Math.Max(minimum, LogicalToDeviceUnits(compact ? 25 : 30));
        int height = Math.Max(minimum, LogicalToDeviceUnits(compact ? 26 : 34));
        foreach (DataGridViewRow row in summary.Rows)
            if (row.Height != height) row.Height = height;
        int gap = LogicalToDeviceUnits(compact ? 6 : 12);
        summaryIsland.Margin = new Padding(0, 0, 0, gap);
        int visibleRows = Math.Clamp(summary.Rows.Count, 1, compact ? 3 : 5);
        summaryRow.Height = summary.ColumnHeadersHeight + visibleRows * height + 2 + summaryIsland.Padding.Vertical + gap;
    }

    internal void UpdateSnapshot(QuotaTrendData snapshot, string? status)
    {
        var selection = summary.CurrentRow?.Tag as QuotaPoolTrend;
        data = snapshot;
        samplingStatus = status;
        int selectedRow = 0;
        updating = true;
        try
        {
            for (int i = 0; i < data.Pools.Count; i++)
            {
                if (i == summary.Rows.Count) summary.Rows.Add();
                var row = summary.Rows[i];
                var pool = data.Pools[i];
                if (selection is not null && pool.Tool == selection.Tool && pool.Pool == selection.Pool) selectedRow = i;
                var primary = pool.Weekly.Latest;
                var five = pool.FiveHour.Latest;
                var latest = primary is { } w && (five is null || w.At >= five.Value.At) ? primary : five;
                int primaryMinutes = pool.PrimaryWindowMinutes > 0 ? pool.PrimaryWindowMinutes : 10080;
                row.Tag = pool;
                row.SetValues(pool.Label,
                    pool.Tool == "Codex" ? SummaryPercent(five, pool.AmbiguousAccount, data.AsOf, 300) : "—",
                    SummaryPercent(primary, pool.AmbiguousAccount, data.AsOf, primaryMinutes),
                    ResetText(primary, data.AsOf),
                    latest is { } p ? ShortTime(p.At) : "—");
                row.Cells[1].ToolTipText = pool.Tool == "Codex" ? SampleDetails(five, pool.AmbiguousAccount, data.AsOf, 300) : "WorkBuddy 额度为 24 小时重置窗口";
                row.Cells[2].ToolTipText = SampleDetails(primary, pool.AmbiguousAccount, data.AsOf, primaryMinutes);
                row.Cells[3].ToolTipText = row.Cells[2].ToolTipText;
                row.Cells[4].ToolTipText = latest is { } last ? "北京时间 " + FullTime(last.At) : "暂无观测";
            }
            while (summary.Rows.Count > data.Pools.Count) summary.Rows.RemoveAt(summary.Rows.Count - 1);
            FitSummary();
            if (summary.Rows.Count > 0 && summary.CurrentRow?.Index != selectedRow)
                summary.CurrentCell = summary.Rows[selectedRow].Cells[0];

            bool hasCredits = data.WorkBuddyCredits is { ChargedRequests: > 0 };
            viewMode.Visible = hasCredits;
            if (!hasCredits && viewMode.SelectedIndex != 0) viewMode.SelectedIndex = 0;
            UpdateCreditsView(data.WorkBuddyCredits);
        }
        finally { updating = false; }
        SyncViewMode();
    }

    private void UpdateCreditsView(WorkBuddyCreditSummary? credits)
    {
        if (credits is null)
        {
            if (creditDayGrid is not null) creditDayGrid.Rows.Clear();
            if (creditModelGrid is not null) creditModelGrid.Rows.Clear();
            if (creditSummaryLabel is not null) creditSummaryLabel.Text = "";
            if (creditNoteLabel is not null) creditNoteLabel.Text = "";
            return;
        }
        EnsureCreditPanel();
        creditDayGrid!.Rows.Clear();
        creditModelGrid!.Rows.Clear();
        string span = credits.FirstAt is { } first && credits.LatestAt is { } latest
            ? $"{first.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd} — {latest.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd}"
            : "";
        creditSummaryLabel!.Text = $"今日 {credits.TodayCredits:N2} · 近 7 天 {credits.Last7DaysCredits:N2} · 近 30 天 {credits.Last30DaysCredits:N2} · 累计 {credits.TotalCredits:N2} 积分（{credits.ChargedRequests:N0} 次计分请求）";
        creditNoteLabel!.Text = $"数据来源：WorkBuddy 本地日志 rawUsage.credit（{span}）；本地仅记录单次消耗积分，不含账户剩余总余额。";
        foreach (var day in credits.DailyTotals)
            creditDayGrid.Rows.Add(day.Day, day.Requests.ToString("N0", CultureInfo.InvariantCulture), day.Credits.ToString("N2", CultureInfo.InvariantCulture));
        foreach (var m in credits.TopModels)
        {
            double share = credits.TotalCredits > 0 ? m.Credits * 100.0 / credits.TotalCredits : 0;
            creditModelGrid.Rows.Add(m.Model, m.Requests.ToString("N0", CultureInfo.InvariantCulture),
                m.Credits.ToString("N2", CultureInfo.InvariantCulture), share.ToString("0.#", CultureInfo.InvariantCulture) + "%");
        }
    }

    private void SelectSeries()
    {
        int index = summary.CurrentRow?.Index ?? 0;
        if (updating || (uint)index >= data.Pools.Count) return;
        var pool = data.Pools[index];
        bool isWorkBuddy = pool.Tool == "WorkBuddy";
        window.Enabled = !isWorkBuddy;
        bool usePrimary = isWorkBuddy || window.SelectedIndex == 0;
        int days = period.SelectedIndex switch { 0 => 1, 2 => 30, _ => 7 };
        var historyStart = data.RangeStart(pool, usePrimary);
        var start = period.SelectedIndex == 3 ? historyStart : data.AsOf.AddDays(-days);
        if (pool.Tool == "Codex" && start < historyStart) start = historyStart;
        bool loading = period.SelectedIndex == 3 && !data.IncludesFullHistory;
        var series = usePrimary ? pool.Weekly : pool.FiveHour;
        string suffix = isWorkBuddy ? " · 24 小时额度" : (usePrimary ? " · 周额度" : " · 5 小时额度");
        chart.SetSeries(pool.Label + suffix, loading ? null : series, start, data.AsOf,
            pool.AmbiguousAccount, loading ? "正在读取全部历史…" : null, period.SelectedIndex == 3);
    }

    internal static string SummaryPercent(QuotaTrendPoint? point, bool ambiguousAccount, DateTimeOffset now, int minutes) => point switch
    {
        null => ambiguousAccount ? "账户待确认" : "—",
        { Percent: null } => "记录冲突",
        { } sample when sample.IsExpired(now, minutes) => "待刷新",
        { Percent: double percent } => FormatPercent(percent)
    };

    internal static string SampleDetails(QuotaTrendPoint? point, bool ambiguousAccount, DateTimeOffset now, int minutes)
    {
        if (point is not { } sample) return ambiguousAccount ? "同一时刻出现多个账户，额度归属待确认。" : "此窗口暂无记录。";
        string value = sample.Percent is double percent ? "剩余 " + FormatPercent(percent) : "同一时刻的额度读数不一致";
        string timing = sample.ResetsAt is { } at ? "重置 " + ShortTime(at)
            : sample.ResetHint is { Length: > 0 } hint ? "观测时距重置约 " + hint : "重置时间未提供";
        if (sample.IsExpired(now, minutes)) timing += " · 当前窗口待刷新";
        return $"{FullTime(sample.At)} 北京时间观测 · {value}\n{timing}"
            + (sample.Anonymous ? "\n账户未识别，按独立观测展示。" : "");
    }

    private static string ResetText(QuotaTrendPoint? point, DateTimeOffset now) => point switch
    {
        { ResetsAt: { } reset } when reset <= now => "已过重置时间",
        { ResetsAt: { } reset } => ShortTime(reset),
        { ResetHint: { Length: > 0 } hint } => "观测时约 " + hint,
        _ => "—"
    };
    internal static string FormatPercent(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "%";
    internal static string ShortTime(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    internal static string FullTime(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
