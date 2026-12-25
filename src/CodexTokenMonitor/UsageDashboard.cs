using System.Diagnostics;
using System.Text;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed record QuotaPageSnapshot(QuotaTrendData? Data, string? Error, string? SamplingStatus);

internal sealed class UsageDashboard : ThemedForm
{
    private static readonly string ProductVersionLabel = typeof(UsageDashboard).Assembly.GetName().Version!.ToString(3);
    private readonly string home, dataDirectory;
    private readonly string? capturePath, antigravityHome, workbuddyHome;
    private const int QuotaPageIndex = 4;
    private readonly QuotaHistoryPage quotaPage;
    private readonly HomeOverviewSurface homeOverview = new();
    private readonly ChoiceSegments homeRangeSeg = new() { AccessibleName = "主页时间范围" };
    private readonly ChoiceSegments homeToolsSeg = new() { AccessibleName = "主页工具筛选" };
    private string? requestedHomeDay;
    private Task homeQuotaRead = Task.CompletedTask;
    private readonly FluentButton backToHomeButton = DashboardStyle.GhostButton("← 返回总览");
    private readonly Action<int> navigateToPage;
    private readonly Action openDailyDetails;
    private bool viewingHome = true;
    private bool viewingQuota;
    private bool hasToolChoices;
    private bool hasWorkBuddy;
    private readonly CancellationTokenSource stop = new();
    private readonly ComboBox range = Choice(120, "统计日期"), models = Choice(170, "模型"), projects = Choice(220, "项目");
    private readonly ChoiceSegments agents = new() { AccessibleName = "会话类别" };
    private readonly ChoiceSegments sources = new() { AccessibleName = "数据来源" };
    private readonly ChoiceSegments tools = new() { AccessibleName = "工具筛选", Visible = false };
    private readonly FlowLayoutPanel dateFields = new() { AutoSize = true, WrapContents = false, Visible = false, BackColor = DashboardStyle.Surface, Margin = Padding.Empty };
    private readonly DateTimePicker first = new WheelSafeDateTimePicker { Width = 125, Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", AccessibleName = "起始日期" };
    private readonly DateTimePicker last = new WheelSafeDateTimePicker { Width = 125, Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", AccessibleName = "结束日期" };
    private readonly TextBox search = new CueTextBox { Width = 170, PlaceholderText = "会话、项目或模型", AccessibleName = "搜索" };
    private readonly Label subtitle = new() { AutoSize = false, AutoEllipsis = true, Height = 22, ForeColor = DashboardStyle.Muted, Margin = new Padding(0, 3, 0, 0), Text = "正在读取本地历史…" };
    private string statusDetail = "";
    private readonly Button statisticsDetails = DashboardStyle.Button("统计详情");
    private readonly bool[] dirtyTabs = [true, true, true, true];
    private readonly Label scope = new() { AutoSize = true, ForeColor = DashboardStyle.Muted, Text = "北京时间 · 原始日志只读" };
    private readonly Button refresh = DashboardStyle.Button("更新统计", true);
    private readonly FluentButton resetButton = DashboardStyle.GhostButton("重置");
    private readonly FluentButton moreFiltersButton = DashboardStyle.GhostButton("展开筛选");
    private readonly CheckBox exactNumbers = new ModernCheckBox { Text = "精确数字", AutoSize = true, AccessibleName = "显示精确数字", Margin = new Padding(8, 2, 0, 0) };
    private readonly GridEmptyOverlay dailyEmpty = new(), projectEmpty = new(), modelEmpty = new(), sessionEmpty = new();
    private Button? sessionExpandBtn, sessionCollapseBtn, sessionDetailsBtn;
    private Action? resetFiltersAction;
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Height = 3, Visible = false, Style = ProgressBarStyle.Continuous };
    private readonly FeelToast toast = new();
    private readonly PageTransitionVeil pageVeil = new();
    private readonly PageTransitionVeil tableVeil = new();
    private readonly MetricsStrip metrics = new() { Professional = true };
    private readonly UsageInspector inspector = new();
    private readonly FlowLayoutPanel recentProjects = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 8, 0, 0) };
    private readonly ChoiceSegments sessionSort = new() { AccessibleName = "会话排序方式", Margin = new Padding(8, 0, 4, 0) };
    private readonly Label sessionCountLabel = new() { AutoSize = true, ForeColor = DashboardStyle.Muted, Font = Presentation.TextFont(8.5f), Margin = new Padding(12, 9, 0, 0) };
    private SessionSortOrder CurrentSessionSort => sessionSort.SelectedIndex == 1 ? SessionSortOrder.SubtreeCost : SessionSortOrder.SubtreeTokens;
    private readonly SearchableComboBox granularity = Choice(134, "时间粒度");
    private readonly ChoiceSegments series = new() { AccessibleName = "用量系列" };
    private readonly ChoiceSegments projectView = new() { AccessibleName = "项目图表" };
    private readonly ChoiceSegments modelView = new() { AccessibleName = "模型图表" };
    private readonly UsageTrend trend = new();
    private readonly CheckBox cumulative = new ModernCheckBox { Text = "累计 Token", Checked = true, AutoSize = true, AccessibleName = "显示累计Token", Margin = new Padding(10, 6, 12, 0) };
    private readonly CheckBox cumulativeCost = new ModernCheckBox { Text = "累计费用估算", Checked = true, AutoSize = true, AccessibleName = "显示累计API估算", Margin = new Padding(10, 6, 12, 0) };
    private readonly CheckBox foldIdle = new ModernCheckBox { Text = "折叠无请求日期", Checked = false, AutoSize = true, Margin = new Padding(12, 6, 0, 0) };
    private readonly CheckBox splitEffort = new ModernCheckBox { Text = "按推理强度", AutoSize = true, Visible = false, Margin = new Padding(12, 6, 0, 0), AccessibleName = "按推理档位拆分模型" };
    private readonly CheckBox onlyMajorModels = new ModernCheckBox { Text = "仅 ≥1%", AutoSize = true, Visible = false, Margin = new Padding(10, 6, 0, 0), AccessibleName = "图表仅显示用量达到1%的模型" };
    private readonly Button chartModelsButton = DashboardStyle.Button("图表模型…");
    private HashSet<string>? selectedChartModels;
    private readonly CheckBox includeChildren = new ModernCheckBox { Text = "含子任务", Checked = true, AutoSize = true, Visible = false, Margin = new Padding(12, 6, 0, 0) };
    private readonly HoverTip contextTip = new();
    private readonly HashSet<string> expandedGaps = [];
    private DailyUsage[] currentDays = [];
    private Action? adaptHeight;
    private bool rendering;
    private SpeedWindow? speedWindow;
    private readonly TabControl tabs = new ContentTabs() { Dock = DockStyle.Fill, Padding = new Point(20, 9) };
    private readonly DataGridView dailyGrid = DashboardStyle.Grid(("日期 · 北京时间", 112, false), ("请求", 62, true), ("总 Token", 104, true), ("估算 USD", 110, true), ("输入", 104, true), ("缓存输入", 104, true), ("输出", 90, true), ("推理子集", 90, true), ("记录状态", 104, false), ("缓存命中率", 90, true));
    private readonly DataGridView projectGrid = DashboardStyle.Grid(("项目 / 分组", 160, false), ("总 Token", 96, true), ("估算 USD", 104, true), ("请求", 62, true), ("输入", 96, true), ("缓存输入", 96, true), ("输出", 88, true), ("工作目录", 220, false), ("缓存命中率", 88, true));
    private readonly DataGridView modelGrid = DashboardStyle.Grid(("模型", 180, false), ("总 Token", 100, true), ("估算 USD", 108, true), ("请求", 64, true), ("输入", 100, true), ("缓存输入", 100, true), ("输出", 90, true), ("推理子集", 90, true), ("缓存命中率", 90, true), ("占比", 74, true));
    private readonly DataGridView sessionGrid = DashboardStyle.Grid(("会话", 250, false), ("类别", 92, false), ("自身 Token", 104, true), ("含子任务 Token", 118, true), ("自身请求", 76, true), ("自身 USD", 96, true), ("含子任务 USD", 108, true), ("项目", 136, false), ("模型", 150, false), ("会话 ID", 190, false), ("自身缓存命中率", 112, true), ("含子任务命中率", 112, true));
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly RefreshSchedule refreshSchedule;
    private readonly CodexSpeedSampler speedSampler;
    private DateTimeOffset nextStorePoll;
    internal Task PendingStorePoll { get; private set; } = Task.CompletedTask;
    private readonly TimeProvider clock;
    private DateTime lastResolvedDay;
    private readonly HashSet<string> collapsed = [];
    private UsageEntry[] all = [], selected = [];
    private Dictionary<string, string> titles = [];
    private HistorySettings settings;
    private ScanReport? report;
    private RealtimeObservation[] pendingObservations = [];
    private SourceReconciliation sourceReconciliation = new(0, 0, 0, 0, 0);
    private CostSummary currentCost = CostSummary.Empty;
    private long loadedDataVersion = -1;
    private bool hasLoadedOnce;
    private string? refreshError;
    private bool busy, binding, allDays;
    private readonly bool enableAutoUpdateCheck;
    private bool autoUpdateChecked;
    private readonly Label versionLabel;
    private UpdateCheckResult? pendingUpdateResult;
    internal event Action? ApplicationExitRequested;
    internal event Func<ReleaseCandidate, bool>? DirectHandoffRequested;
    private SessionUsage[] tree = [];
    public bool LoadedHistory { get; private set; }

    public UsageDashboard(string home, string dataDirectory, string? capturePath = null, TimeProvider? clock = null, string? antigravityHome = null, bool enableAutoUpdateCheck = false, string? workbuddyHome = null)
    {
        Icon = AppBranding.WindowIcon;
        this.home = home; this.dataDirectory = dataDirectory; this.capturePath = capturePath; this.antigravityHome = antigravityHome; this.workbuddyHome = workbuddyHome; this.enableAutoUpdateCheck = enableAutoUpdateCheck;
        speedSampler = new(home, dataDirectory);
        this.clock = clock ?? TimeProvider.System;
        refreshSchedule = new(this.clock);
        settings = HistorySettings.Load(dataDirectory);
        hasWorkBuddy = Core.WorkBuddyPaths.ResolveHome(home, workbuddyHome, includeWorkBuddy: true) is not null;
        if (DashboardStyle.IsDark != settings.DarkMode) ThemeService.Configure(settings.DarkMode);
        Font = Presentation.TextFont(9.5f); ForeColor = DashboardStyle.Ink; BackColor = DashboardStyle.Ground;
        Text = "Agent Token Monitor · 每日用量"; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1440, 940); MinimumSize = new Size(1060, 720); AutoScaleMode = AutoScaleMode.Dpi;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Size = new Size(Math.Min(Width, area.Width - 30), Math.Min(Height, area.Height - 30));
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        shell.ColumnStyles.Add(new(SizeType.Absolute, 150)); shell.ColumnStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.Percent, 100)); Controls.Add(shell);
        var sidebar = new TableLayoutPanel { Name = "navigationRail", Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10, 20, 10, 14), BackColor = DashboardStyle.Rail, Margin = Padding.Empty };
        sidebar.ColumnStyles.Add(new(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new(SizeType.Absolute, 64)); sidebar.RowStyles.Add(new(SizeType.AutoSize)); sidebar.RowStyles.Add(new(SizeType.Percent, 100)); sidebar.RowStyles.Add(new(SizeType.AutoSize));
        sidebar.Controls.Add(new RailBrand(), 0, 0);
        var navigation = new RailNavigationPanel { Dock = DockStyle.Fill };
        var navButtons = new Dictionary<int, FluentButton>();
        foreach (var (name, index, symbol) in new[] { ("用量总览", 0, AppSymbol.Overview), ("项目分析", 1, AppSymbol.Project),
            ("模型分析", 2, AppSymbol.Models), ("额度记录", QuotaPageIndex, AppSymbol.Clock) })
        {
            var nav = new FluentButton { Text = name, Font = Presentation.TextFont(9), Navigation = true, Rail = true, Symbol = symbol,
                Selected = index == 0, Width = 130, Height = 38, BackColor = sidebar.BackColor, Margin = new Padding(0, 0, 0, 4), AccessibleName = "导航：" + name };
            navButtons.Add(index, nav); navigation.Controls.Add(nav);
        }
        navigation.SetActive(navButtons[0], animate: false);
        navigation.Controls.Add(new RailDivider());
        sidebar.Controls.Add(navigation, 0, 1);
        sidebar.Controls.Add(recentProjects, 0, 2);
        var utilities = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        utilities.Controls.Add(new RailDivider());
        Button sessionsNav = DashboardStyle.Button("会话与子任务"), projectButton = DashboardStyle.Button("项目分组…"), prices = DashboardStyle.Button("单价设置…"), schedule = DashboardStyle.Button("定时设置…"), legacy = DashboardStyle.Button("单会话监控"), speed = DashboardStyle.Button("速度小窗"), subscription = DashboardStyle.Button("会员回本"), live = DashboardStyle.Button("实时补采…"), theme = DashboardStyle.Button(settings.DarkMode ? "浅色模式" : "深色模式"), checkUpdates = DashboardStyle.Button("检查更新…");
        sessionsNav.AccessibleName = "导航：会话与子任务";
        subscription.AccessibleName = "会员回本设置";
        subscription.Click += (_, _) => OpenSubscriptionDialog();
        theme.AccessibleName = "切换深浅主题";
        theme.Click += (_, _) => { pageVeil.Finish(); tableVeil.Finish(); settings.DarkMode = !settings.DarkMode; settings.Save(dataDirectory); ThemeService.Configure(settings.DarkMode); };
        checkUpdates.AccessibleName = "检查更新";
        checkUpdates.Click += (_, _) => OpenUpdateDialog(initialResult: null);
        live.Click += async (_, _) => { using var dialog = new LiveCaptureDialog(dataDirectory, settings); dialog.ShowDialog(this); await ReloadAsync(); };
        var dataSourcesButton = DashboardStyle.Button("统计来源");
        dataSourcesButton.AccessibleName = "统计来源";
        var settingsButton = DashboardStyle.Button("更多工具");
        var settingsGroup = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty, Visible = false };
        foreach (var (button, symbol) in new[]
        {
            (sessionsNav, AppSymbol.Sessions), (legacy, AppSymbol.Sessions), (speed, AppSymbol.Live), (subscription, AppSymbol.Subscription), (dataSourcesButton, AppSymbol.Models), (statisticsDetails, AppSymbol.Details), (settingsButton, AppSymbol.Settings),
            (projectButton, AppSymbol.Project), (prices, AppSymbol.Settings), (schedule, AppSymbol.Clock), (live, AppSymbol.Live), (theme, AppSymbol.Settings), (checkUpdates, AppSymbol.Refresh)
        })
        {
            button.AutoSize = false; button.Width = 130; button.Height = 30; button.Margin = new Padding(0, 0, 0, 3);
            if (button is FluentButton command) { command.Rail = true; command.Navigation = true; command.Symbol = symbol; }
        }
        settingsGroup.Controls.AddRange([sessionsNav, projectButton, prices, schedule, live, legacy, theme, checkUpdates]);
        settingsButton.AccessibleName = "更多工具";
        settingsButton.Click += (_, _) =>
        {
            settingsGroup.Visible = !settingsGroup.Visible;
            settingsButton.Text = settingsGroup.Visible ? "收起工具" : "更多工具";
        };
        var sourcesFlyout = new DashboardOptionsFlyout(this, dataSourcesButton);
        var sourcesHeading = new Label { Text = "统计数据源", AutoSize = true, Font = Presentation.BoldTextFont(8.5f), ForeColor = DashboardStyle.Ink, Margin = new Padding(2, 2, 2, 4) };
        var includeCodexCheck = new ModernCheckBox { Text = "Codex", Checked = settings.IncludeCodex, AutoSize = true, AccessibleName = "统计 Codex 数据", Margin = new Padding(2, 3, 2, 3) };
        var includeAntigravityCheck = new ModernCheckBox { Text = "Antigravity", Checked = settings.IncludeAntigravity, AutoSize = true, AccessibleName = "统计 Antigravity 数据", Margin = new Padding(2, 3, 2, 3) };
        var includeWorkBuddyCheck = new ModernCheckBox { Text = "WorkBuddy", Checked = settings.IncludeWorkBuddy, AutoSize = true, AccessibleName = "统计 WorkBuddy 数据", Margin = new Padding(2, 3, 2, 3) };
        var sourcesNote = new Label { Text = "关闭仅隐藏统计并暂停扫描，历史数据保留", AutoSize = true, Font = Presentation.TextFont(7.8f), ForeColor = DashboardStyle.Muted, Margin = new Padding(2, 6, 2, 2) };
        sourcesFlyout.Controls.AddRange([sourcesHeading, includeCodexCheck, includeAntigravityCheck, includeWorkBuddyCheck, sourcesNote]);
        void UpdateDataSourcesButton()
        {
            int enabledCount = (settings.IncludeCodex ? 1 : 0) + (settings.IncludeAntigravity ? 1 : 0) + (settings.IncludeWorkBuddy ? 1 : 0);
            dataSourcesButton.Text = enabledCount < 3 ? $"统计来源 ({enabledCount}/3)" : "统计来源";
            if (dataSourcesButton is FluentButton fb) fb.Selected = sourcesFlyout.Visible || enabledCount < 3;
        }
        void ToggleDataSource(CheckBox box, string label, Func<bool> getter, Action<bool> setter)
        {
            if (binding) return;
            bool next = box.Checked;
            if (next == getter()) return;
            if (!next && !includeCodexCheck.Checked && !includeAntigravityCheck.Checked && !includeWorkBuddyCheck.Checked)
            {
                binding = true;
                try { box.Checked = true; }
                finally { binding = false; }
                toast.ShowMessage("至少需要保留一个统计数据源");
                return;
            }
            setter(next);
            settings.Save(dataDirectory);
            subscriptionSummary = null;
            UpdateDataSourcesButton();
            BindFilters();
            SyncSubscriptionRangeOption();
            SetRange();
            if (viewingQuota && quotaPage is not null) _ = quotaPage.RefreshAsync();
            toast.ShowMessage(next ? $"已开启 {label} 统计" : $"已关闭 {label} 统计（历史记录保留）");
            if (next && hasLoadedOnce && capturePath is null && !busy)
                _ = RefreshHistory();
        }
        includeCodexCheck.CheckedChanged += (_, _) => ToggleDataSource(includeCodexCheck, "Codex", () => settings.IncludeCodex, v => settings.IncludeCodex = v);
        includeAntigravityCheck.CheckedChanged += (_, _) => ToggleDataSource(includeAntigravityCheck, "Antigravity", () => settings.IncludeAntigravity, v => settings.IncludeAntigravity = v);
        includeWorkBuddyCheck.CheckedChanged += (_, _) => ToggleDataSource(includeWorkBuddyCheck, "WorkBuddy", () => settings.IncludeWorkBuddy, v => settings.IncludeWorkBuddy = v);
        sourcesFlyout.VisibleChanged += (_, _) => UpdateDataSourcesButton();
        dataSourcesButton.Click += (_, _) => sourcesFlyout.Toggle();
        UpdateDataSourcesButton();
        utilities.Controls.AddRange([speed, subscription, dataSourcesButton, statisticsDetails, settingsGroup, settingsButton]);
        versionLabel = new Label { Text = $"v{ProductVersionLabel}", ForeColor = DashboardStyle.Subtle, AutoSize = true, Font = Presentation.TextFont(8), Margin = new Padding(4, 7, 0, 0), Cursor = Cursors.Hand, AccessibleName = "版本与检查更新" };
        versionLabel.Click += (_, _) => OpenUpdateDialog(pendingUpdateResult is { UpdateAvailable: true } ? pendingUpdateResult : null);
        utilities.Controls.Add(versionLabel);
        sidebar.Controls.Add(utilities, 0, 3); shell.Controls.Add(sidebar, 0, 0);
        var pageInsets = new Padding(32, 20, 32, 22);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = pageInsets, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));       // title and current scope
        layout.RowStyles.Add(new(SizeType.AutoSize));       // primary filters
        layout.RowStyles.Add(new(SizeType.Absolute, 8));    // progress / breathing room
        layout.RowStyles.Add(new(SizeType.Absolute, 360));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var chartIsland = new WarmIsland { Name = "analysisChartIsland", Margin = new Padding(0, 0, 0, 10) };
        var tableIsland = new WarmIsland { Name = "analysisTableIsland" };
        var chartLayout = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        chartLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        chartLayout.RowStyles.Add(new(SizeType.Absolute, 0));
        chartLayout.RowStyles.Add(new(SizeType.Absolute, 0));
        chartLayout.RowStyles.Add(new(SizeType.Percent, 100));
        var tableLayout = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        tableLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        tableLayout.RowStyles.Add(new(SizeType.Absolute, 0));
        tableLayout.RowStyles.Add(new(SizeType.Percent, 100));
        chartIsland.Controls.Add(chartLayout);
        tableIsland.Controls.Add(tableLayout);
        layout.Controls.Add(chartIsland, 0, 3);
        layout.Controls.Add(tableIsland, 0, 4);
        var pageHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        shell.Controls.Add(pageHost, 1, 0);
        layout.Visible = false;
        pageHost.Controls.Add(layout);
        var homeLayout = new Panel
        {
            Name = "homeOverviewLayout",
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 14, 18, 10),
            Margin = Padding.Empty,
            BackColor = HomeOverviewSurface.WarmGround,
            Visible = true
        };
        var homeTopBar = new TableLayoutPanel
        {
            Name = "homeTopBar",
            Dock = DockStyle.None,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 8),
            Padding = Padding.Empty,
            BackColor = HomeOverviewSurface.WarmGround
        };
        homeTopBar.ColumnStyles.Add(new(SizeType.Percent, 100));
        homeTopBar.ColumnStyles.Add(new(SizeType.AutoSize));
        var homeLeftControls = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 2, 0, 0),
            BackColor = HomeOverviewSurface.WarmGround
        };
        homeRangeSeg.Margin = new Padding(0, 0, 12, 0);
        homeToolsSeg.Items.AddRange(BuildDesiredToolItems());
        homeToolsSeg.SelectedIndex = 0;
        homeToolsSeg.Margin = Padding.Empty;
        homeLeftControls.Controls.AddRange([homeRangeSeg, homeToolsSeg]);
        var homeRefreshHost = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = HomeOverviewSurface.WarmGround
        };
        homeTopBar.Controls.Add(homeLeftControls, 0, 0);
        homeTopBar.Controls.Add(homeRefreshHost, 1, 0);
        homeLayout.Controls.Add(homeTopBar);
        homeOverview.Dock = DockStyle.None;
        homeLayout.Controls.Add(homeOverview);
        var homeTable = new WarmIsland { Name = "homeDailyIsland", Dock = DockStyle.None, Margin = Padding.Empty };
        var homeTableBody = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var homeTableHeader = new Panel { Name = "homeDailyToolbar", Dock = DockStyle.Top, Height = 40 };
        var dailyHeading = PageTitle("每日明细");
        dailyHeading.Font = Presentation.BoldTextFont(11);
        homeTableHeader.Controls.Add(dailyHeading);
        var homeFilterTools = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        homeTableHeader.Controls.Add(homeFilterTools);
        homeTable.Controls.Add(homeTableBody);
        homeTable.Controls.Add(homeTableHeader);
        homeLayout.Controls.Add(homeTable);
        pageHost.Controls.Add(homeLayout);
        var quotaLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Padding = layout.Padding, Margin = Padding.Empty, Visible = false };
        quotaLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        quotaLayout.RowStyles.Add(new(SizeType.AutoSize));
        quotaLayout.RowStyles.Add(new(SizeType.Percent, 100));
        pageHost.Controls.Add(quotaLayout);
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new(SizeType.Percent, 100)); header.ColumnStyles.Add(new(SizeType.AutoSize));
        var heading = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var headingRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        static Label PageTitle(string text) => new() { Text = text, Font = Presentation.BoldTextFont(16),
            AutoSize = true, Margin = Padding.Empty };
        var headingText = PageTitle("用量总览");
        var quotaTitle = PageTitle("额度记录");
        var quotaHeader = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty,
            Padding = new Padding(0, 0, 0, 16), ColumnCount = 2, RowCount = 1 };
        quotaHeader.ColumnStyles.Add(new(SizeType.Percent, 100));
        quotaHeader.ColumnStyles.Add(new(SizeType.AutoSize));
        quotaHeader.Controls.Add(quotaTitle, 0, 0);
        var refreshQuota = DashboardStyle.GhostButton("刷新记录");
        refreshQuota.Symbol = AppSymbol.Refresh;
        refreshQuota.Margin = new Padding(0, 4, 0, 0);
        refreshQuota.AccessibleName = "刷新额度记录";
        quotaHeader.Controls.Add(refreshQuota, 1, 0);
        quotaPage = new QuotaHistoryPage(ReadQuotaPageAsync) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        quotaLayout.Controls.Add(quotaHeader, 0, 0);
        quotaLayout.Controls.Add(quotaPage, 0, 1);
        refreshQuota.Click += async (_, _) => await RefreshQuotaByUserAsync();
        tools.Items.AddRange(BuildDesiredToolItems()); tools.SelectedIndex = 0; tools.Margin = new Padding(14, 1, 0, 0);
        backToHomeButton.AccessibleName = "返回用量总览主页";
        backToHomeButton.Height = 30;
        backToHomeButton.Margin = new Padding(0, 3, 10, 0);
        backToHomeButton.Visible = false;
        headingRow.Controls.AddRange([backToHomeButton, headingText, tools]);
        heading.Controls.Add(headingRow); heading.Controls.Add(subtitle); header.Controls.Add(heading, 0, 0);
        var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 6, 0, 0), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        Button export = DashboardStyle.Button("导出 CSV"); actions.Controls.Add(export);
        homeRefreshHost.Controls.AddRange([refresh, export]);
        ((FluentButton)refresh).Symbol = AppSymbol.Refresh; refresh.AccessibleName = "更新统计"; refresh.Padding = new Padding(34, 4, 12, 4); refresh.MinimumSize = new Size(162, 36);
        ((FluentButton)refresh).WidthReferenceText = refresh.Text + " 00:00";
        ((FluentButton)export).Symbol = AppSymbol.Export; export.Padding = new Padding(34, 4, 12, 4); export.MinimumSize = new Size(132, 36);
        var detailColumns = new ModernCheckBox { Text = "详细列", AutoSize = true, AccessibleName = "显示表格详细列", Margin = new Padding(12, 2, 0, 0) };
        scope.Margin = new Padding(0, 4, 0, 0);
        heading.Controls.Add(scope);
        header.Controls.Add(actions, 1, 0);
        layout.Controls.Add(header, 0, 0);
        var dataBar = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        dataBar.ColumnStyles.Add(new(SizeType.Percent, 50)); dataBar.ColumnStyles.Add(new(SizeType.AutoSize)); dataBar.ColumnStyles.Add(new(SizeType.Percent, 50));
        var dataToggles = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
        dataToggles.Controls.AddRange([exactNumbers, detailColumns]);
        dataBar.Controls.Add(dataToggles, 1, 0);
        DashboardStyle.ConfigureNumbers(dailyGrid, () => settings.CompactNumbers, () => viewingHome);
        foreach (var grid in new[] { projectGrid, modelGrid, sessionGrid }) DashboardStyle.ConfigureNumbers(grid, () => settings.CompactNumbers);
        static void ShowColumns(DataGridView grid, bool visible, params int[] columns)
        {
            grid.SuspendLayout();
            try { foreach (int column in columns) grid.Columns[column].Visible = visible; }
            finally { grid.ResumeLayout(); }
        }
        void ApplyColumnVisibility()
        {
            bool expanded = detailColumns.Checked;
            ShowColumns(dailyGrid, expanded, 4, 5, 6, 7);
            ShowColumns(projectGrid, expanded, 4, 5, 6, 7, 9);
            ShowColumns(modelGrid, expanded, 4, 5, 6, 7);
            ShowColumns(sessionGrid, expanded, 9, 10);
            adaptHeight?.Invoke();
        }
        dailyGrid.Columns[9].DisplayIndex = 4;
        modelGrid.Columns[9].DisplayIndex = 2;
        modelGrid.Columns[8].DisplayIndex = 4;
        var filters = new FilterSurface { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 0), BackColor = DashboardStyle.Ground };
        range.Items.AddRange(["今天", "昨天", "近 3 天", "近 7 天", "近 30 天", "全部历史", "自定义"]);
        SyncSubscriptionRangeOption();
        range.SelectedItem = range.Items.Contains(SubscriptionRangeLabel) ? SubscriptionRangeLabel : "近 30 天";
        SyncHomeControls();
        var today = ShanghaiToday(); first.Value = today.AddDays(-29); last.Value = today;
        range.Width = 148; first.Width = last.Width = 132; projects.Width = 205; models.Width = 168; search.Width = 180;
        sources.Items.AddRange(["全部来源", "会话日志", "实时补采"]); sources.SelectedIndex = 0;
        resetButton.AccessibleName = "清除筛选"; resetButton.Height = 34;
        resetButton.AutoSize = false; resetButton.Width = 66;
        moreFiltersButton.AutoSize = false; moreFiltersButton.Width = 92; moreFiltersButton.Height = 34;
        moreFiltersButton.AccessibleName = "展开来源与角色筛选";
        var filterFlyout = new DashboardOptionsFlyout(this, moreFiltersButton);
        void ResetAllFilters()
        {
            filterFlyout.Dismiss();
            bool hadFilter = HasActiveFilter || !Equals(range.SelectedItem, "近 30 天");
            binding = true;
            if (models.Items.Count > 0) models.SelectedIndex = 0;
            if (projects.Items.Count > 0) projects.SelectedIndex = 0;
            if (agents.Items.Count > 0) agents.SelectedIndex = 0;
            sources.SelectedIndex = 0; tools.SelectedIndex = 0;
            onlyMajorModels.Checked = false; selectedChartModels = null;
            search.Clear(); range.SelectedItem = "近 30 天";
            binding = false; SyncRecentProjectSelection(); UpdateMoreFiltersButton(); SetRange();
            if (hadFilter) toast.ShowMessage("已恢复默认筛选 · 近 30 天");
        }
        Control InlineField(string title, Control control)
        {
            var group = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = DashboardStyle.Surface, Margin = new Padding(0, 2, 0, 2) };
            group.Controls.Add(new Label { Text = title, AutoSize = true, MinimumSize = new Size(0, 36), TextAlign = ContentAlignment.MiddleLeft, ForeColor = DashboardStyle.Muted, Font = Presentation.TextFont(8.5f), Margin = new Padding(0, 0, 8, 0) });
            control.Anchor = AnchorStyles.Left; control.Margin = Padding.Empty; group.Controls.Add(control); return group;
        }
        dateFields.Controls.AddRange([InlineField("开始日期", first), InlineField("结束日期", last)]);
        dateFields.Controls[0].Margin = new Padding(0, 2, 12, 2);
        filterFlyout.Controls.AddRange([dateFields, InlineField("来源", sources), InlineField("角色", agents)]);
        filterFlyout.TrackCalendar(first);
        filterFlyout.TrackCalendar(last);
        void OpenCustomDates()
        {
            filterFlyout.Open(viewingHome ? homeRangeSeg : null);
            first.Focus();
        }
        void WireHomeRangeButton(Control control)
        {
            control.Click += (_, _) =>
            {
                if (!binding && control.Text == "自定义" && Equals(range.SelectedItem, "自定义")) OpenCustomDates();
            };
        }
        foreach (Control radio in homeRangeSeg.Controls) WireHomeRangeButton(radio);
        homeRangeSeg.ControlAdded += (_, e) => { if (e.Control is { } added) WireHomeRangeButton(added); };
        void UpdateMoreFiltersButton()
        {
            bool active = sources.SelectedIndex > 0 || agents.SelectedIndex > 0;
            moreFiltersButton.Text = filterFlyout.Visible ? "收起筛选" : Equals(range.SelectedItem, "自定义") ? "日期与筛选" : active ? "筛选 · 已选" : "展开筛选";
            moreFiltersButton.AccessibleDescription = Equals(range.SelectedItem, "自定义") ? "编辑起止日期、数据来源与会话角色" : "选择数据来源与会话角色";
            moreFiltersButton.Selected = active || filterFlyout.Visible;
        }
        filterFlyout.VisibleChanged += (_, _) => UpdateMoreFiltersButton();
        resetFiltersAction = ResetAllFilters;
        resetButton.Click += (_, _) => ResetAllFilters();
        var searchFrame = new SurfaceTextFrame(search, showSearchIcon: true);
        filters.Controls.AddRange([range, projects, models, searchFrame, resetButton, moreFiltersButton]);
        foreach (Control field in filters.Controls)
        {
            field.Anchor = AnchorStyles.Left;
            field.Margin = new Padding(0, 2, 8, 2);
        }
        layout.Controls.Add(filters, 0, 1);
        layout.Controls.Add(progress, 0, 2);
        chartLayout.Controls.Add(metrics, 0, 0);
        var chartTools = Flow();
        chartTools.BackColor = DashboardStyle.Surface;
        var chartOptionsButton = DashboardStyle.GhostButton("图表选项");
        chartOptionsButton.AccessibleName = "图表选项";
        chartOptionsButton.MinimumSize = new Size(0, 30);
        chartOptionsButton.Height = 30;
        chartOptionsButton.Padding = new Padding(8, 2, 8, 2);
        chartOptionsButton.WidthReferenceText = "图表选项";
        var composition = new ModernCheckBox { Text = "用量构成", Checked = true, AutoSize = true };
        var chartFlyout = new DashboardOptionsFlyout(this, chartOptionsButton);
        chartFlyout.Controls.AddRange([composition, cumulative, cumulativeCost, foldIdle, includeChildren]);
        foreach (Control option in chartFlyout.Controls) option.Margin = new Padding(2, 3, 2, 3);
        chartFlyout.VisibleChanged += (_, _) =>
        {
            chartOptionsButton.Text = chartFlyout.Visible ? "收起选项" : "图表选项";
            chartOptionsButton.Selected = chartFlyout.Visible;
        };
        series.Items.AddRange(["输入与输出", "仅输入", "仅输出"]); series.SelectedIndex = 0;
        granularity.Items.AddRange(["自动粒度", "每天", "每小时", "每 3 小时", "每 6 小时", "每 12 小时"]); granularity.SelectedIndex = 0;
        projectView.Items.AddRange(["项目堆叠", "项目对比", "单个项目"]); projectView.SelectedIndex = 0; projectView.Visible = false;
        modelView.Items.AddRange(["模型堆叠", "模型对比", "单个模型"]); modelView.SelectedIndex = 0; modelView.Visible = false;
        splitEffort.Checked = settings.SplitModelByEffort;
        contextTip.SetToolTip(onlyMajorModels, "图表仅显示占比 ≥ 1% 的模型");
        chartModelsButton.Visible = false;
        chartModelsButton.Height = 28; chartModelsButton.MinimumSize = new Size(0, 28);
        chartModelsButton.Padding = new Padding(8, 2, 8, 2);
        ((FluentButton)chartModelsButton).WidthReferenceText = "图表模型 (99/99)";
        chartModelsButton.AccessibleName = "选择图表显示的模型";
        exactNumbers.Checked = !settings.CompactNumbers;
        splitEffort.CheckedChanged += (_, _) => { if (binding) return; selectedChartModels = null; settings.SplitModelByEffort = splitEffort.Checked; settings.Save(dataDirectory); Render(); };
        onlyMajorModels.CheckedChanged += (_, _) => { if (binding) return; selectedChartModels = null; UpdateChartModelsCaption(); UpdateTrend(); };
        chartModelsButton.Click += (_, _) => OpenChartModelsSelector();
        trend.LegendSelectRequested += () => OpenChartModelsSelector();
        chartTools.Controls.AddRange([series, granularity, chartOptionsButton, projectView, modelView, chartModelsButton, splitEffort, onlyMajorModels]);
        chartTools.SetFlowBreak(chartOptionsButton, true);
        foreach (Control control in chartTools.Controls)
        {
            control.Anchor = AnchorStyles.Left;
            control.Margin = new Padding(0, 2, control is CheckBox ? 5 : 8, 2);
        }
        chartLayout.Controls.Add(chartTools, 0, 1);
        projectView.SelectedIndexChanged += (_, _) => UpdateTrend();
        modelView.SelectedIndexChanged += (_, _) => { bool multiModel = modelView.SelectedIndex != 2; onlyMajorModels.Visible = tabs.SelectedIndex == 2; onlyMajorModels.Enabled = chartModelsButton.Enabled = multiModel; UpdateTrend(); };
        cumulative.CheckedChanged += (_, _) => trend.Cumulative = cumulative.Checked;
        cumulativeCost.CheckedChanged += (_, _) => trend.CumulativeCost = cumulativeCost.Checked;
        trend.Cumulative = cumulative.Checked;
        trend.CumulativeCost = cumulativeCost.Checked;
        series.SelectedIndexChanged += (_, _) => trend.Series = (UsageSeries)Math.Max(0, series.SelectedIndex);
        granularity.SelectedIndexChanged += (_, _) => UpdateTrend();
        foldIdle.CheckedChanged += (_, _) => { RenderDaily(); trend.SetFolding(foldIdle.Checked, expandedGaps); }; includeChildren.CheckedChanged += (_, _) => UpdateTrend();
        trend.Professional = true;
        var trendRow = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        trendRow.ColumnStyles.Add(new(SizeType.Percent, 100)); trendRow.ColumnStyles.Add(new(SizeType.Absolute, 0)); trendRow.RowStyles.Add(new(SizeType.Percent, 100));
        trendRow.Controls.Add(trend, 0, 0);
        var chartSide = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Margin = Padding.Empty };
        trendRow.Controls.Add(chartSide, 1, 0);
        var sideMetricsHost = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ColumnCount = 1, RowCount = 2, Padding = new Padding(16, 4, 0, 2), Margin = Padding.Empty, Visible = false };
        sideMetricsHost.ColumnStyles.Add(new(SizeType.Percent, 100));
        sideMetricsHost.RowStyles.Add(new(SizeType.Percent, 54));
        sideMetricsHost.RowStyles.Add(new(SizeType.Percent, 46));
        var sideToolsHost = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, AutoScroll = true, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(8, 4, 0, 0) };
        sideMetricsHost.Controls.Add(sideToolsHost, 0, 0);
        chartSide.Controls.Add(sideMetricsHost);

        var sideDock = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Margin = new Padding(16, 5, 0, 0) };
        var sideLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, Padding = new Padding(8, 4, 8, 0), BackColor = DashboardStyle.Surface };
        sideLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        sideLayout.RowStyles.Add(new(SizeType.AutoSize));
        sideLayout.RowStyles.Add(new(SizeType.Percent, 100));
        var sideInspectorHost = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Padding = new Padding(0, 2, 0, 2), Margin = Padding.Empty };
        sideInspectorHost.Controls.Add(inspector);
        inspector.EmbeddedInCard = true;
        sideLayout.Controls.Add(sideInspectorHost, 0, 1);
        sideDock.Controls.Add(sideLayout);

        var bottomSplit = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        bottomSplit.ColumnStyles.Add(new(SizeType.Percent, 100));
        bottomSplit.ColumnStyles.Add(new(SizeType.Absolute, 0));
        bottomSplit.RowStyles.Add(new(SizeType.Percent, 100));
        bottomSplit.Controls.Add(tabs, 0, 0);
        bottomSplit.Controls.Add(sideDock, 1, 0);

        chartLayout.Controls.Add(trendRow, 0, 2); tableLayout.Controls.Add(dataBar, 0, 0); tableLayout.Controls.Add(bottomSplit, 0, 1);
        Control[] tableFilters = [projects, models, searchFrame, resetButton, moreFiltersButton];
        var homeSegmentFont = Presentation.TextFont(8.25f);
        homeRangeSeg.Font = homeToolsSeg.Font = homeSegmentFont;
        Disposed += (_, _) => homeSegmentFont.Dispose();
        int MoreFiltersFixedWidth() => Math.Max(LogicalToDeviceUnits(92),
            Math.Max(TextRenderer.MeasureText("日期与筛选", moreFiltersButton.Font).Width,
                TextRenderer.MeasureText("筛选 · 已选", moreFiltersButton.Font).Width) + LogicalToDeviceUnits(20));
        void SyncHomeHosts()
        {
            var actionHost = viewingHome ? homeRefreshHost : actions;
            actionHost.Controls.AddRange([refresh, export]);
            actionHost.Controls.SetChildIndex(refresh, 0);
            var filterHost = viewingHome ? homeFilterTools : filters;
            filterHost.SuspendLayout();
            foreach (var field in tableFilters)
            {
                filterHost.Controls.Add(field);
                field.Margin = viewingHome ? new Padding(4, 0, 0, 0) : new Padding(0, 2, 8, 2);
            }
            if (viewingHome) homeFilterTools.Controls.Add(dataToggles);
            else dataBar.Controls.Add(dataToggles, 1, 0);
            filterHost.ResumeLayout(true);
            var gridHost = viewingHome ? homeTableBody : (Control)tabs.TabPages[0];
            gridHost.Controls.Add(dailyGrid);
            gridHost.Controls.Add(dailyEmpty);
            if (viewingHome) LayoutHome();
            else
            {
                refresh.AutoSize = export.AutoSize = true;
                refresh.MinimumSize = new Size(162, 36);
                export.MinimumSize = new Size(132, 36);
                ((FluentButton)refresh).Symbol = AppSymbol.Refresh;
                ((FluentButton)export).Symbol = AppSymbol.Export;
                refresh.Padding = export.Padding = new Padding(34, 4, 12, 4);
                resetButton.Width = 66;
                moreFiltersButton.Width = MoreFiltersFixedWidth();
                exactNumbers.Margin = new Padding(8, 2, 0, 0);
                detailColumns.Margin = new Padding(12, 2, 0, 0);
            }
        }
        void LayoutHome()
        {
            if (!viewingHome || homeLayout.ClientSize.Width <= 0 || homeFilterTools.Parent is null) return;
            var area = homeLayout.DisplayRectangle;
            int contentWidth = Math.Min(area.Width, LogicalToDeviceUnits(1328));
            int left = area.Left + (area.Width - contentWidth) / 2;
            int headerHeight = Math.Max(homeLeftControls.PreferredSize.Height + homeLeftControls.Margin.Vertical,
                homeRefreshHost.PreferredSize.Height + homeRefreshHost.Margin.Vertical);
            homeTopBar.SetBounds(left, area.Top, contentWidth, headerHeight);
            int top = homeTopBar.Bottom + LogicalToDeviceUnits(6);
            int gap = LogicalToDeviceUnits(5);
            int available = Math.Max(0, area.Bottom - top - gap);
            int width = contentWidth - homeTable.Padding.Horizontal;
            bool tight = homeTopBar.ClientSize.Width < LogicalToDeviceUnits(880);
            search.PlaceholderText = tight ? "搜索" : "会话、项目或模型";
            exactNumbers.Margin = new Padding(tight ? 3 : 8, 2, 0, 0);
            detailColumns.Margin = new Padding(tight ? 4 : 12, 2, 0, 0);
            foreach (var seg in new[] { homeRangeSeg, homeToolsSeg })
                foreach (Control radio in seg.Controls)
                    radio.Padding = new Padding(tight ? 0 : 8, 4, tight ? 0 : 8, 4);
            homeRangeSeg.Margin = new Padding(0, 0, tight ? 4 : 12, 0);
            ((FluentButton)refresh).Symbol = tight ? AppSymbol.None : AppSymbol.Refresh;
            ((FluentButton)export).Symbol = tight ? AppSymbol.None : AppSymbol.Export;
            refresh.Padding = export.Padding = tight ? new Padding(8, 4, 8, 4) : new Padding(34, 4, 12, 4);
            refresh.MinimumSize = new Size(tight ? TextRenderer.MeasureText("更新统计 59:59", refresh.Font).Width + 22 : 162, 36);
            export.MinimumSize = new Size(tight ? TextRenderer.MeasureText(export.Text, export.Font).Width + 20 : 132, 36);
            refresh.AutoSize = export.AutoSize = !tight;
            if (tight) { refresh.Width = refresh.MinimumSize.Width; export.Width = export.MinimumSize.Width; }
            resetButton.Width = TextRenderer.MeasureText(resetButton.Text, resetButton.Font).Width + 24;
            moreFiltersButton.Width = MoreFiltersFixedWidth();
            int fixedWidth = dailyHeading.PreferredWidth + resetButton.Width + moreFiltersButton.Width
                + dataToggles.PreferredSize.Width + 42;
            int flex = Math.Max(290, width - fixedWidth);
            int pickerMinimum = TextRenderer.MeasureText("全部项目", projects.Font).Width + 40;
            projects.Width = Math.Clamp(flex * 34 / 100, pickerMinimum, LogicalToDeviceUnits(152));
            models.Width = Math.Clamp(flex * 32 / 100, pickerMinimum, LogicalToDeviceUnits(145));
            searchFrame.Width = Math.Clamp(flex * 34 / 100, 84, LogicalToDeviceUnits(165));
            var strip = homeFilterTools.GetPreferredSize(Size.Empty);
            int overflow = dailyHeading.PreferredWidth + strip.Width + 6 - width;
            if (overflow > 0)
            {
                searchFrame.Width = Math.Max(68, searchFrame.Width - overflow - 3);
                strip = homeFilterTools.GetPreferredSize(Size.Empty);
            }
            bool twoRows = dailyHeading.PreferredWidth + strip.Width + 6 > width;
            int headingHeight = dailyHeading.PreferredSize.Height;
            dailyHeading.Location = new Point(0, twoRows ? 0 : Math.Max(0, (strip.Height - headingHeight) / 2));
            homeFilterTools.Location = new Point(Math.Max(0, width - strip.Width), twoRows ? headingHeight + 2 : 0);
            homeTableHeader.Height = homeFilterTools.Top + strip.Height + 6;
            // Reserve one complete detail row even when WinForms shows both scrollbars during a resize.
            int tableMinimum = homeTable.Padding.Vertical + homeTableHeader.Height + dailyGrid.ColumnHeadersHeight
                + dailyGrid.RowTemplate.Height + SystemInformation.HorizontalScrollBarHeight + 2;
            int upperHeight = Math.Min(Math.Max(0, available - tableMinimum),
                Math.Clamp((int)(available * .61), LogicalToDeviceUnits(358), homeOverview.MaximumContentHeight));
            homeOverview.SetBounds(left, top, contentWidth, upperHeight);
            homeTable.SetBounds(left, top + upperHeight + gap, contentWidth, available - upperHeight);
            if (dailyGrid.Visible && dailyGrid.CurrentRow is { } selectedRow)
                RevealDailyRow(selectedRow);
        }
        void UpdateNavigation()
        {
            int index = viewingQuota ? QuotaPageIndex : viewingHome ? 0 : tabs.SelectedIndex;
            foreach (var (id, button) in navButtons) button.Selected = id == index;
            if (sessionsNav is FluentButton sessionBtn) sessionBtn.Selected = index == 3;
            backToHomeButton.Visible = !viewingHome && !viewingQuota && tabs.SelectedIndex == 0;
            if (navButtons.TryGetValue(index, out var active))
            {
                navigation.SetActive(active);
                if (!viewingQuota) headingText.Text = !viewingHome && tabs.SelectedIndex == 0 ? "每日明细" : active.Text;
            }
            else
            {
                navigation.ClearActive();
                headingText.Text = "会话与子任务";
            }
        }
        void SetPageVisibility(bool homeVisible, bool quotaVisible)
        {
            if (viewingHome == homeVisible && viewingQuota == quotaVisible) return;
            filterFlyout.Dismiss(); chartFlyout.Dismiss(); sourcesFlyout.Dismiss();
            bool moveHomeControls = viewingHome != homeVisible;
            viewingHome = homeVisible;
            viewingQuota = quotaVisible;
            homeLayout.Visible = homeVisible;
            quotaLayout.Visible = quotaVisible;
            layout.Visible = !homeVisible && !quotaVisible;
            if (moveHomeControls) SyncHomeHosts();
            if (homeVisible)
            {
                _ = RefreshHomeQuotaAsync();
                EnsureCurrentTab();
            }
            SyncRecentProjectSelection();
            if (layout.Visible) adaptHeight?.Invoke();
        }
        Control CurrentPageSurface() => viewingHome ? homeLayout : viewingQuota ? quotaLayout : layout;
        openDailyDetails = () =>
        {
            if (viewingHome || viewingQuota)
            {
                tableVeil.Finish();
                pageVeil.RunTransition(pageHost, CurrentPageSurface, () =>
                {
                    SetPageVisibility(homeVisible: false, quotaVisible: false);
                    if (tabs.SelectedIndex != 0) { sceneChangeRequested = true; tabs.SelectedIndex = 0; }
                    else
                    {
                        UpdateNavigation();
                        EnsureCurrentTab();
                    }
                }, CurrentPageSurface, durationSeconds: 0.22, slideDip: 8f, backdrop: DashboardStyle.Canvas);
                return;
            }
            if (tabs.SelectedIndex != 0)
            {
                tableVeil.RunTransition(tableIsland, () => tableLayout, () =>
                {
                    sceneChangeRequested = true;
                    tabs.SelectedIndex = 0;
                }, () => tableLayout, durationSeconds: 0.19, slideDip: 6f, backdrop: DashboardStyle.Surface);
            }
            else
            {
                UpdateNavigation();
                EnsureCurrentTab();
            }
        };
        navigateToPage = index =>
        {
            if (index == QuotaPageIndex)
            {
                if (viewingQuota) { UpdateNavigation(); return; }
                tableVeil.Finish();
                pageVeil.RunTransition(pageHost, CurrentPageSurface, () =>
                {
                    SetPageVisibility(homeVisible: false, quotaVisible: true);
                    UpdateNavigation();
                }, CurrentPageSurface, durationSeconds: 0.22, slideDip: 8f, backdrop: DashboardStyle.Canvas);
                return;
            }
            if (index == 0)
            {
                if (viewingHome)
                {
                    if (tabs.SelectedIndex != 0) tabs.SelectedIndex = 0;
                    else UpdateNavigation();
                    return;
                }
                tableVeil.Finish();
                pageVeil.RunTransition(pageHost, CurrentPageSurface, () =>
                {
                    SetPageVisibility(homeVisible: true, quotaVisible: false);
                    if (tabs.SelectedIndex != 0) tabs.SelectedIndex = 0;
                    else UpdateNavigation();
                }, CurrentPageSurface, durationSeconds: 0.22, slideDip: 8f, backdrop: DashboardStyle.Canvas);
                return;
            }
            if (viewingHome || viewingQuota)
            {
                tableVeil.Finish();
                pageVeil.RunTransition(pageHost, CurrentPageSurface, () =>
                {
                    SetPageVisibility(homeVisible: false, quotaVisible: false);
                    if (tabs.SelectedIndex != index) { sceneChangeRequested = true; tabs.SelectedIndex = index; }
                    else UpdateNavigation();
                }, CurrentPageSurface, durationSeconds: 0.22, slideDip: 8f, backdrop: DashboardStyle.Canvas);
                return;
            }
            if (tabs.SelectedIndex != index)
            {
                tableVeil.RunTransition(tableIsland, () => tableLayout, () =>
                {
                    sceneChangeRequested = true;
                    tabs.SelectedIndex = index;
                }, () => tableLayout, durationSeconds: 0.19, slideDip: 6f, backdrop: DashboardStyle.Surface);
            }
            else UpdateNavigation();
        };
        backToHomeButton.Click += (_, _) => navigateToPage(0);
        homeOverview.SubscriptionRequested += OpenSubscriptionDialog;
        homeOverview.QuotaRequested += () => navigateToPage(QuotaPageIndex);
        homeOverview.DaySelected += SelectHomeDay;
        homeRangeSeg.SelectedIndexChanged += (_, _) =>
        {
            if (binding) return;
            string? selectedLabel = homeRangeSeg.SelectedItem?.ToString();
            if (!string.IsNullOrEmpty(selectedLabel) && range.Items.Contains(selectedLabel) && !Equals(range.SelectedItem, selectedLabel))
                range.SelectedItem = selectedLabel;
        };
        homeToolsSeg.SelectedIndexChanged += (_, _) =>
        {
            if (binding || homeToolsSeg.SelectedIndex < 0) return;
            if (tools.SelectedIndex != homeToolsSeg.SelectedIndex) tools.SelectedIndex = homeToolsSeg.SelectedIndex;
        };
        foreach (var (index, button) in navButtons) button.Click += (_, _) => navigateToPage(index);
        sessionsNav.Click += (_, _) => navigateToPage(3);
        tabs.SelectedIndexChanged += (_, _) => UpdateNavigation();
        bool adapting = false;
        void AdaptHeight()
        {
            if (adapting || viewingQuota || viewingHome) return;
            adapting = true;
            layout.SuspendLayout();
            try
            {
                int Dip(int value) => LogicalToDeviceUnits(value);
                int pageWidth = layout.DisplayRectangle.Width;
                // Give the ten-to-twelve-column detail grids their normal reading width
                // first, while keeping the same rail on each page and in both number modes.
                int minRail = Math.Max(Dip(245), Math.Min(350, pageWidth / 3));
                int sidebarWidth = Math.Clamp(pageWidth - tableIsland.Padding.Horizontal - Dip(1048), minRail, Dip(375));
                bool narrow = pageWidth < 1000;
                int filtersWidth = Math.Max(1, pageWidth - resetButton.Width - moreFiltersButton.Width
                    - filters.Controls.Cast<Control>().Sum(field => field.Margin.Horizontal));
                range.Width = Math.Min(Dip(140), filtersWidth * 21 / 100);
                projects.Width = Math.Min(Dip(190), filtersWidth * 28 / 100);
                models.Width = Math.Min(Dip(160), filtersWidth * 24 / 100);
                searchFrame.Width = Math.Min(Dip(180), filtersWidth * 27 / 100);
                // Keep a steady heading slot width so the tool switcher stays at a fixed X position across analysis pages.
                headingText.MinimumSize = new Size(Math.Max(Dip(136), TextRenderer.MeasureText("会话与子任务", headingText.Font).Width + Dip(4)), 0);
                headingRow.MinimumSize = new Size(0, Math.Max(headingText.PreferredSize.Height,
                    Math.Max(tools.PreferredSize.Height + tools.Margin.Vertical,
                        backToHomeButton.PreferredSize.Height + backToHomeButton.Margin.Vertical)));
                subtitle.Width = Math.Max(Dip(160), header.Width - actions.PreferredSize.Width - Dip(16));
                int content = layout.DisplayRectangle.Height - header.PreferredSize.Height - filters.PreferredSize.Height
                    - filters.Margin.Vertical - (int)layout.RowStyles[2].Height;
                int tableMinimum = tableIsland.Padding.Vertical + dailyGrid.ColumnHeadersHeight
                    + 3 * dailyGrid.RowTemplate.Height + SystemInformation.HorizontalScrollBarHeight + Dip(8);
                int chartInsets = chartIsland.Padding.Vertical + chartIsland.Margin.Vertical;
                // Break on the space the controls actually consume. A 1440 x 940 window at
                // 125% has ample room for both islands and the side controls.
                bool wide = pageWidth - sidebarWidth >= Dip(505) && pageWidth >= 1120
                    && content >= tableMinimum + chartInsets + Dip(268);
                int toolRow = series.GetPreferredSize(Size.Empty).Height + series.Margin.Vertical;
                const int minimumPlotHeight = 180;
                bool compact = !wide && (ClientSize.Height < 740 ||
                    content < tableMinimum + chartInsets + 2 * toolRow + minimumPlotHeight + Dip(38));
                bool showMetricDetails = compact || content >= tableMinimum + chartInsets
                    + 2 * toolRow + minimumPlotHeight + Dip(146);
                UpdateMoreFiltersButton();
                UpdateFilterActionStates();
                projectView.Visible = tabs.SelectedIndex == 1;
                splitEffort.Visible = tabs.SelectedIndex == 2;
                onlyMajorModels.Visible = tabs.SelectedIndex == 2;
                onlyMajorModels.Enabled = chartModelsButton.Enabled = modelView.SelectedIndex != 2;
                includeChildren.Visible = tabs.SelectedIndex == 3;
                granularity.Width = granularity.FittedCaptionWidth();

                var toolParent = wide ? (Control)sideToolsHost : chartLayout;
                if (chartTools.Parent != toolParent)
                {
                    chartTools.Parent?.Controls.Remove(chartTools);
                    if (wide) sideToolsHost.Controls.Add(chartTools);
                    else chartLayout.Controls.Add(chartTools, 0, 1);
                }
                chartTools.Dock = wide ? DockStyle.Top : DockStyle.Fill;
                chartTools.Padding = Padding.Empty;
                foreach (var selector in new[] { series, projectView, modelView })
                    chartTools.SetFlowBreak(selector, wide);
                chartTools.Visible = !compact;
                int toolsHeight = wide || compact ? 0 : 2 * toolRow;
                chartLayout.RowStyles[1].Height = toolsHeight;

                var metricsParent = wide ? sideMetricsHost : chartLayout;
                if (metrics.Parent != metricsParent)
                {
                    metrics.Parent?.Controls.Remove(metrics);
                    metricsParent.Controls.Add(metrics, 0, wide ? 1 : 0);
                }
                metrics.CardGrid = wide;
                sideMetricsHost.Visible = wide;
                bool showComposition = composition.Checked && !compact && (wide || !narrow);
                inspector.EmbeddedInCard = true;
                var inspectorHost = wide ? sideInspectorHost : chartSide;
                if (inspector.Parent != inspectorHost) inspectorHost.Controls.Add(inspector);
                inspector.Visible = showComposition;
                sideInspectorHost.Visible = wide && showComposition;
                metrics.DetailRow = !wide && showMetricDetails && (compact || composition.Checked && !showComposition);
                metrics.Invalidate();
                int metricsHeight = wide ? 0 : compact || narrow && showMetricDetails ? Dip(102) : Dip(64);
                chartLayout.RowStyles[0].Height = metricsHeight;
                trendRow.ColumnStyles[1].Width = wide ? sidebarWidth : !compact && !narrow ? Dip(210) : 0;

                var toggleParent = wide ? sideLayout : dataBar;
                if (dataToggles.Parent != toggleParent)
                    toggleParent.Controls.Add(dataToggles, wide ? 0 : 1, 0);
                dataToggles.BackColor = DashboardStyle.Surface;
                sideDock.Visible = wide;
                bottomSplit.ColumnStyles[1].Width = wide ? sidebarWidth : 0;
                dataBar.Visible = !wide;
                tableLayout.RowStyles[0].Height = wide ? 0 : Math.Max(Dip(30), dataToggles.GetPreferredSize(Size.Empty).Height + Dip(4));

                trend.Visible = trendRow.Visible = !compact;
                recentProjects.Visible = !compact;
                UpdateRefreshCaption();

                // Keep the same two islands and plot bounds across tabs. Reserve usable rows
                // before sizing the upper island; the session toolbar can wrap independently.
                int reservedTable = tableMinimum + (int)tableLayout.RowStyles[0].Height;
                int upper = compact ? chartInsets + metricsHeight
                    : Math.Max(chartInsets + metricsHeight + toolsHeight + trend.Margin.Vertical + minimumPlotHeight,
                        (int)Math.Round(content * (wide ? .62 : .68)));
                layout.RowStyles[3].Height = Math.Max(chartInsets + metricsHeight, Math.Min(upper, content - reservedTable));
            }
            finally
            {
                layout.ResumeLayout(true);
                adapting = false;
            }
            SyncEmptyOverlays();
            filterFlyout.Reposition();
            sourcesFlyout.Reposition();
            chartFlyout.Reposition();
        }
        moreFiltersButton.Click += (_, _) => { chartFlyout.Dismiss(); sourcesFlyout.Dismiss(); filterFlyout.Toggle(); };
        chartOptionsButton.Click += (_, _) => { filterFlyout.Dismiss(); sourcesFlyout.Dismiss(); chartFlyout.Toggle(); };
        composition.CheckedChanged += (_, _) => AdaptHeight();
        SizeChanged += (_, _) => AdaptHeight(); layout.SizeChanged += (_, _) => AdaptHeight(); adaptHeight = AdaptHeight; AdaptHeight();
        AddTab("每日明细", dailyGrid, dailyEmpty); AddTab("项目", projectGrid, projectEmpty); AddTab("模型", modelGrid, modelEmpty);
        dailyGrid.AccessibleName = "每日明细";
        dailyGrid.Columns[1].HeaderText = "请求 (次)";
        homeLayout.SizeChanged += (_, _) => LayoutHome();
        projectGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "归属来源", MinimumWidth = 104, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 112 });
        var projectShareCol = new DataGridViewTextBoxColumn { HeaderText = "占比", Name = "占比", Width = 84, MinimumWidth = 74, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.Automatic };
        projectShareCol.DefaultCellStyle.Font = Presentation.TextFont(9);
        projectShareCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        projectShareCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        projectGrid.Columns.Add(projectShareCol);
        projectGrid.Columns[10].DisplayIndex = 2;
        projectGrid.Columns[8].DisplayIndex = 4;
        DashboardStyle.ConfigureDashboardColumns(dailyGrid, [2, 4, 5, 6, 7],
            (146, 110), (70, 52), (130, 94), (116, 88), (130, 94), (130, 94), (122, 94), (122, 94), (110, 90), (94, 76));
        DashboardStyle.ConfigureDashboardColumns(projectGrid, [1, 4, 5, 6],
            (198, 108), (130, 86), (116, 88), (70, 52), (130, 86), (130, 86), (122, 86), (156, 78), (94, 76), (82, 62), (104, 74));
        DashboardStyle.ConfigureDashboardColumns(modelGrid, [1, 4, 5, 6, 7],
            (190, 152), (130, 94), (116, 88), (70, 52), (130, 94), (130, 94), (122, 94), (122, 94), (94, 76), (104, 82));
        DashboardStyle.ConfigureDashboardColumns(sessionGrid, [2, 3],
            (210, 110), (74, 48), (125, 94), (130, 94), (70, 60), (86, 72), (98, 80), (106, 58), (132, 72), (108, 64), (102, 80), (102, 80));
        sessionGrid.Columns[0].ToolTipText = "点击会话或按空格键展开、收起子任务";
        DashboardStyle.AttachVisualCellPainting(modelGrid, colorDotColumn: 0, shareBarColumn: 9,
            row => ModelPalette.For(Convert.ToString(row.Cells[0].Value) ?? ""));
        DashboardStyle.AttachVisualCellPainting(projectGrid, colorDotColumn: 0, shareBarColumn: 10,
            row => ModelPalette.ForProject(Convert.ToString(row.Cells[0].Value) ?? ""));
        foreach (DataGridViewColumn column in dailyGrid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        var sessionPanel = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Margin = Padding.Empty };
        var sessionTools = Flow();
        sessionTools.Dock = DockStyle.Top;
        sessionTools.BackColor = DashboardStyle.Surface;
        sessionTools.Padding = new Padding(0, 0, 0, 6);
        sessionTools.Paint += (_, e) => { using var pen = new Pen(DashboardStyle.Line); e.Graphics.DrawLine(pen, 0, sessionTools.Height - 1, sessionTools.Width, sessionTools.Height - 1); };
        Button expand = DashboardStyle.GhostButton("展开全部"), collapse = DashboardStyle.GhostButton("收起子任务"), details = DashboardStyle.Button("查看自身请求…");
        sessionSort.Items.AddRange(["按含子任务 Token", "按含子任务 USD"]);
        sessionSort.SelectedIndex = 0;
        sessionSort.SelectedIndexChanged += (_, _) =>
        {
            if (binding || tree.Length == 0) return;
            tree = HistoryQuery.SortSessionTree(tree, CurrentSessionSort);
            if (projection is { } p) projection = p with { Sessions = tree };
            RenderSessions();
        };
        sessionExpandBtn = expand; sessionCollapseBtn = collapse; sessionDetailsBtn = details;
        sessionTools.Controls.AddRange([expand, collapse, details, sessionSort, sessionCountLabel]);
        foreach (Control item in sessionTools.Controls)
        {
            item.Anchor = AnchorStyles.Left;
            item.Margin = new Padding(0, 2, 8, 2);
        }
        sessionPanel.Controls.Add(sessionGrid); sessionPanel.Controls.Add(sessionEmpty); sessionPanel.Controls.Add(sessionTools);
        sessionGrid.SizeChanged += (_, _) => SyncEmptyOverlays();
        var sessionTab = new TabPage("会话 / 子智能体") { BackColor = DashboardStyle.Surface, Padding = Padding.Empty }; sessionTab.Controls.Add(sessionPanel); tabs.TabPages.Add(sessionTab);
        foreach (DataGridViewColumn column in sessionGrid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        expand.Click += (_, _) => { collapsed.Clear(); RenderSessions(); };
        collapse.Click += (_, _) => { collapsed.Clear(); foreach (var row in tree.Where(t => t.HasChildren)) collapsed.Add(row.Id); RenderSessions(); };
        details.Click += (_, _) => OpenRequests(); sessionGrid.CellDoubleClick += (_, _) => OpenRequests();
        sessionGrid.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 0 || sessionGrid.Rows[e.RowIndex].Tag is not SessionUsage row || !row.HasChildren) return;
            if (!collapsed.Add(row.Id)) collapsed.Remove(row.Id); RenderSessions();
        };
        sessionGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Space || sessionGrid.CurrentRow?.Tag is not SessionUsage row || !row.HasChildren) return;
            if (!collapsed.Add(row.Id)) collapsed.Remove(row.Id); RenderSessions(); e.Handled = true; e.SuppressKeyPress = true;
        };
        statisticsDetails.AccessibleName = "统计详情";
        ApplyColumnVisibility();
        detailColumns.CheckedChanged += (_, _) => ApplyColumnVisibility();
        ((FluentButton)statisticsDetails).UseForeColor = true;
        statisticsDetails.Click += async (_, _) =>
        {
            statisticsDetails.Enabled = false;
            try
            {
                string credits = await Task.Run(() =>
                {
                    try { return UsageStore.ReadCreditHistoryDescription(dataDirectory); }
                    catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
                    { return "暂时无法读取积分记录，请稍后再试。"; }
                });
                if (IsDisposed || !Visible) return;
                using var dialog = new StatisticsDetailsDialog(StatisticsDescription(credits), pendingObservations, settings,
                    reloadQuota: ReadQuotaPageAsync);
                dialog.ShowDialog(this);
                if (dialog.HistoricalMergeChanged) { subscriptionSummary = null; settings.Save(dataDirectory); SetRange(); }
            }
            finally { if (!IsDisposed) statisticsDetails.Enabled = true; }
        };
        refresh.Click += async (_, _) => await RefreshHistory((ModifierKeys & Keys.Shift) != 0, userInitiated: true);
        contextTip.SetToolTip(refresh, "F5 更新 · Shift+点击全量核验");
        range.SelectedIndexChanged += (_, _) =>
        {
            bool editDates = !binding && Equals(range.SelectedItem, "自定义");
            SetRange(); AdaptHeight();
            if (editDates) { chartFlyout.Dismiss(); OpenCustomDates(); }
        };
        projects.SelectedIndexChanged += (_, _) => { if (!binding) { SyncRecentProjectSelection(); Render(); } };
        models.SelectedIndexChanged += (_, _) => { if (!binding) Render(); };
        agents.SelectedIndexChanged += (_, _) => { if (!binding) { Render(); AdaptHeight(); } };
        sources.SelectedIndexChanged += (_, _) => { if (!binding) { Render(); AdaptHeight(); } };
        tools.SelectedIndexChanged += (_, _) =>
        {
            if (binding) return;
            selectedChartModels = null;
            bool wasSubscriptionRange = IsSubscriptionRange(range.SelectedItem);
            SyncSubscriptionRangeOption();
            if (wasSubscriptionRange || IsSubscriptionRange(range.SelectedItem)) SetRange();
            else Render();
        };
        first.ValueChanged += (_, _) => { CustomRange(); AdaptHeight(); }; last.ValueChanged += (_, _) => { CustomRange(); AdaptHeight(); };
        search.TextChanged += (_, _) => { if (!binding) Render(debounce: true); };
        trend.DaySelected += day => SetDay(day);
        trend.GapSelected += key => { if (!expandedGaps.Add(key)) expandedGaps.Remove(key); RenderDaily(); trend.SetFolding(foldIdle.Checked, expandedGaps); };
        dailyGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && dailyGrid.Rows[e.RowIndex].Tag is DailyRow { Gap: false } row) SetDay(row.First); };
        dailyGrid.CurrentCellChanged += (_, _) =>
        {
            if (viewingHome && !rendering && dailyGrid.CurrentRow?.Tag is DailyRow { Gap: false } row &&
                DateOnly.TryParse(row.First, out var date)) homeOverview.SelectDay(date);
        };
        dailyGrid.CellMouseClick += (_, e) => { if (e.Button == MouseButtons.Left && e.Clicks == 1 && e.RowIndex >= 0 && e.ColumnIndex == 0 && dailyGrid.Rows[e.RowIndex].Tag is DailyRow { Gap: true } row) ToggleGap(row); };
        dailyGrid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Space && dailyGrid.CurrentRow?.Tag is DailyRow { Gap: true } row) { ToggleGap(row); e.Handled = e.SuppressKeyPress = true; } };
        projectGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && projectGrid.Rows[e.RowIndex].Tag is string key) SelectValue(projects, key); };
        modelGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || modelGrid.Rows[e.RowIndex].Cells[0].Value is not string model) return;
            int idx = model.LastIndexOf(" (", StringComparison.Ordinal);
            string baseModel = idx > 0 && model.EndsWith(')') ? model[..idx] : model;
            SelectValue(models, baseModel);
        };
        projectButton.Click += (_, _) => { using var dialog = new ProjectGroupsDialog(all.Select(e => e.Project).Distinct().Order().ToArray(), settings, all, titles); if (dialog.ShowDialog(this) == DialogResult.OK) { settings.Save(dataDirectory); BindFilters(); Render(); } };
        prices.Click += (_, _) => { using var dialog = new PricesDialog(all.Select(e => e.Model), settings); if (dialog.ShowDialog(this) == DialogResult.OK) { subscriptionSummary = null; settings.Save(dataDirectory); Render(); } };
        metrics.CostCardClicked += OpenSubscriptionDialog;
        exactNumbers.CheckedChanged += (_, _) => { if (binding) return; settings.CompactNumbers = !exactNumbers.Checked; settings.Save(dataDirectory); RenderNumbers(); };
        schedule.Click += (_, _) => { using var dialog = new ScheduleDialog(home, dataDirectory, settings); dialog.ShowDialog(this); };
        legacy.Click += (_, _) => new MainWindow(home: home, displaySettings: settings, antigravityHome: antigravityHome, workbuddyHome: workbuddyHome).Show(this);
        speed.Click += (_, _) => ShowSpeedWindow();
        tabs.SelectedIndexChanged += (_, _) => { projectView.Visible = tabs.SelectedIndex == 1; modelView.Visible = chartModelsButton.Visible = tabs.SelectedIndex == 2; onlyMajorModels.Enabled = chartModelsButton.Enabled = modelView.SelectedIndex != 2; EnsureCurrentTab(); AdaptHeight(); UpdateTrend(); };
        sessionGrid.CurrentCellChanged += (_, _) => UpdateTrend();
        projectGrid.CurrentCellChanged += (_, _) => { if (projectView.SelectedIndex == 2) UpdateTrend(); };
        modelGrid.CurrentCellChanged += (_, _) => { if (modelView.SelectedIndex == 2) UpdateTrend(); };
        var menu = new ContextMenuStrip(); menu.Items.Add("每日汇总 CSV", null, (_, _) => Export(false)); menu.Items.Add("当前范围请求明细 CSV", null, (_, _) => Export(true));
        export.Click += (_, _) => menu.Show(export, new Point(0, export.Height));
        Shown += async (_, _) =>
        {
            LayoutHome();
            AdaptHeight();
            if (settings.LiveCaptureEnabled)
            {
                try { await Telemetry.LiveCapture.EnsureStartedAsync(dataDirectory, settings.LiveCapturePort); }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
            }
            await ReloadAsync();
            if (IsDisposed) return;
            await RefreshHistory();
            if (!IsDisposed && capturePath is null)
            {
                timer.Start();
                if (enableAutoUpdateCheck && !autoUpdateChecked)
                {
                    autoUpdateChecked = true;
                    _ = CheckUpdatesInBackgroundAsync();
                }
            }
        };
        timer.Tick += async (_, _) => await RefreshTickAsync();
        FormClosed += (_, _) =>
        {
            stop.Cancel(); queryCancellation?.Cancel(); trendCancellation?.Cancel(); timer.Dispose(); menu.Dispose(); contextTip.Dispose(); pageVeil.Dispose(); tableVeil.Dispose();
            // Prevent WinForms DataGridView Fill-column resize re-entrancy during disposal.
            foreach (var g in new[] { dailyGrid, projectGrid, modelGrid, sessionGrid })
                if (!g.IsDisposed) g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        };
        Controls.Add(toast);
        toast.BringToFront();
        SyncHomeHosts();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!viewingQuota && keyData == (Keys.Control | Keys.F))
        {
            search.Focus();
            search.SelectAll();
            return true;
        }
        if (keyData == Keys.F5 && viewingQuota)
        {
            _ = RefreshQuotaByUserAsync();
            return true;
        }
        if (keyData == Keys.F5 && !busy)
        {
            _ = RefreshHistory(userInitiated: true);
            return true;
        }
        if (keyData is (Keys.Control | Keys.D1) or (Keys.Control | Keys.D2) or (Keys.Control | Keys.D3)
            or (Keys.Control | Keys.D4) or (Keys.Control | Keys.D5))
        {
            int target = (keyData & Keys.KeyCode) - Keys.D1;
            navigateToPage(target);
            return true;
        }
        if (keyData == Keys.Escape && search.Focused && search.TextLength > 0)
        {
            search.Clear();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool HasActiveFilter =>
        projects.SelectedIndex > 0 || models.SelectedIndex > 0 || agents.SelectedIndex > 0
        || sources.SelectedIndex > 0 || tools.SelectedIndex > 0 || search.Text.Trim().Length > 0;

    private void SyncRecentProjectSelection()
    {
        string? activeProject = (projects.SelectedItem as ChoiceItem)?.Value;
        foreach (Control control in recentProjects.Controls)
        {
            if (control is FluentButton button && button.Tag is string key)
            {
                button.Selected = !viewingQuota && !viewingHome && activeProject == key;
                button.Invalidate();
            }
        }
    }

    private static SearchableComboBox Choice(int width, string name) => new() { Width = width, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = name, Margin = new Padding(0, 0, 8, 0), SearchText = item => item is ChoiceItem choice ? choice.Label + " " + choice.Value : item.ToString() ?? "" };
    private static FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
    private DateTime ShanghaiToday() => clock.GetUtcNow().ToOffset(TimeSpan.FromHours(8)).Date;
    internal bool ViewingHome => viewingHome;
    internal void OpenDailyDetails() => openDailyDetails();
    internal void ShowSpeedWindow()
    {
        if (speedWindow is null || speedWindow.IsDisposed) { speedWindow = new SpeedWindow(home, antigravityHome: antigravityHome, workbuddyHome: workbuddyHome); speedWindow.Show(); }
        else { if (speedWindow.WindowState == FormWindowState.Minimized) speedWindow.WindowState = FormWindowState.Normal; speedWindow.Activate(); }
    }
    private void AddTab(string text, DataGridView child, GridEmptyOverlay overlay)
    {
        var tab = new TabPage(text) { Padding = Padding.Empty, BackColor = DashboardStyle.Surface };
        tab.Controls.Add(child);
        tab.Controls.Add(overlay);
        child.SizeChanged += (_, _) => SyncEmptyOverlays();
        tabs.TabPages.Add(tab);
    }
    private void UpdateFilterActionStates()
    {
        bool active = HasActiveFilter || !Equals(range.SelectedItem, "近 30 天");
        resetButton.Selected = active;
        resetButton.UseForeColor = !active;
        if (!active) resetButton.ForeColor = DashboardStyle.Subtle;
        resetButton.Invalidate();
    }
    private void SyncEmptyOverlays()
    {
        if (!hasLoadedOnce) return;
        bool filtered = HasActiveFilter;
        bool canShowAll = !filtered && !allDays;
        string? actionText = filtered ? "清除筛选" : canShowAll ? "查看全部历史" : null;
        Action? action = filtered ? resetFiltersAction : canShowAll ? () => { range.SelectedItem = "全部历史"; } : null;
        void Apply(DataGridView grid, GridEmptyOverlay overlay, AppSymbol symbol, string emptyTitle)
        {
            bool show = grid.Rows.Count == 0;
            if (show)
            {
                string title = filtered ? "当前筛选条件下无匹配记录" : emptyTitle;
                string hint = filtered ? "试试清除筛选条件，或更换项目、模型与关键词" : "本地记录为空不代表账户零用量；可切换其他时间范围查看历史";
                overlay.Configure(title, hint, symbol, actionText, action);
            }
            overlay.SyncTo(grid, show);
        }
        Apply(dailyGrid, dailyEmpty, AppSymbol.Overview, "这段时间无每日记录");
        Apply(projectGrid, projectEmpty, AppSymbol.Project, "这段时间无项目用量记录");
        Apply(modelGrid, modelEmpty, AppSymbol.Models, "这段时间无模型用量记录");
        Apply(sessionGrid, sessionEmpty, AppSymbol.Sessions, "这段时间无会话记录");
        bool hasSessions = sessionGrid.Rows.Count > 0;
        if (sessionExpandBtn is not null) sessionExpandBtn.Enabled = hasSessions;
        if (sessionCollapseBtn is not null) sessionCollapseBtn.Enabled = hasSessions;
        if (sessionDetailsBtn is not null) sessionDetailsBtn.Enabled = hasSessions;
    }
    private void UpdateTableMeta()
    {
        switch (tabs.SelectedIndex)
        {
            case 0: dailyGrid.AccessibleDescription = $"每日明细 · {currentDays.Length:N0} 天"; break;
            case 1: projectGrid.AccessibleDescription = $"项目明细 · {projectGrid.Rows.Count:N0} 项"; break;
            case 2: modelGrid.Columns[0].HeaderText = $"模型（{modelGrid.Rows.Count:N0}）"; break;
            case 3: sessionGrid.AccessibleDescription = $"会话明细 · {tree.Length:N0} 个会话"; break;
        }
    }
    private const string SubscriptionRangeLabel = "会员本周期";
    private const string PreviousSubscriptionRangeLabel = "上个会员周期";
    private static bool IsSubscriptionRange(object? item) =>
        Equals(item, SubscriptionRangeLabel) || Equals(item, PreviousSubscriptionRangeLabel);
    private string? CurrentToolFilter => tools.SelectedItem?.ToString() switch
    {
        "Codex" => "Codex",
        "Antigravity" => "Antigravity",
        "WorkBuddy" => "WorkBuddy",
        _ => null
    };
    private string[] BuildDesiredToolItems()
    {
        var enabled = new List<string>(3);
        if (settings.IncludeCodex) enabled.Add("Codex");
        if (settings.IncludeAntigravity) enabled.Add("Antigravity");
        if (settings.IncludeWorkBuddy && (hasWorkBuddy || (!settings.IncludeCodex && !settings.IncludeAntigravity)))
            enabled.Add("WorkBuddy");
        if (enabled.Count == 0) enabled.Add("Codex");
        return enabled.Count == 1 ? [enabled[0]] : ["全部工具", .. enabled];
    }
    private void SyncToolOptions()
    {
        string[] desired = BuildDesiredToolItems();
        string current = tools.Items.Count <= 1 && desired.Length > 1 ? desired[0] : (tools.SelectedItem?.ToString() ?? desired[0]);
        bool sameTools = tools.Items.Count == desired.Length
            && Enumerable.Range(0, desired.Length).All(i => Equals(tools.Items[i]?.ToString(), desired[i]));
        if (!sameTools)
            tools.ReplaceItems(desired, item => Equals(item?.ToString(), current));
        bool sameHomeTools = homeToolsSeg.Items.Count == desired.Length
            && Enumerable.Range(0, desired.Length).All(i => Equals(homeToolsSeg.Items[i]?.ToString(), desired[i]));
        if (!sameHomeTools)
            homeToolsSeg.ReplaceItems(desired, item => Equals(item?.ToString(), current));
    }
    private SubscriptionPlan? CurrentViewPrimaryPlan()
    {
        var plans = SubscriptionTracker.ActivePlansForView(settings, CurrentToolFilter, asOf: DateOnly.FromDateTime(ShanghaiToday()));
        return plans.Length > 0 ? plans[0] : null;
    }
    private SubscriptionPlan? AnyConfiguredPrimaryPlan()
    {
        var plans = SubscriptionTracker.ActivePlansForView(settings, null, asOf: DateOnly.FromDateTime(ShanghaiToday()));
        return plans.Length > 0 ? plans[0] : null;
    }
    private SubscriptionCycleReference? CurrentViewPreviousCycle() =>
        SubscriptionTracker.LatestCompletedCycle(settings, CurrentToolFilter, DateOnly.FromDateTime(ShanghaiToday()));
    private SubscriptionCycleReference? AnyConfiguredPreviousCycle() =>
        SubscriptionTracker.LatestCompletedCycle(settings, null, DateOnly.FromDateTime(ShanghaiToday()));
    private void SyncHomeControls()
    {
        bool wasBinding = binding;
        binding = true;
        try
        {
            bool hasPlan = range.Items.Contains(SubscriptionRangeLabel);
            bool hasPrev = range.Items.Contains(PreviousSubscriptionRangeLabel);
            string[] desired = (hasPlan, hasPrev) switch
            {
                (true, true) => ["今天", "近 7 天", SubscriptionRangeLabel, PreviousSubscriptionRangeLabel, "近 30 天", "自定义"],
                (true, false) => ["今天", "近 7 天", SubscriptionRangeLabel, "近 30 天", "自定义"],
                (false, true) => ["今天", "近 7 天", PreviousSubscriptionRangeLabel, "近 30 天", "自定义"],
                _ => ["今天", "近 7 天", "全部历史", "近 30 天", "自定义"]
            };
            string? currentRange = range.SelectedItem as string;
            bool sameItems = homeRangeSeg.Items.Count == desired.Length
                && Enumerable.Range(0, desired.Length).All(i => Equals(homeRangeSeg.Items[i]?.ToString(), desired[i]));
            if (!sameItems)
                homeRangeSeg.ReplaceItems(desired, item => Equals(item?.ToString(), currentRange));
            int rIdx = Array.IndexOf(desired, currentRange ?? "");
            if (homeRangeSeg.SelectedIndex != rIdx) homeRangeSeg.SelectedIndex = rIdx;
            if (tools.SelectedIndex >= 0 && tools.SelectedIndex < homeToolsSeg.Items.Count && homeToolsSeg.SelectedIndex != tools.SelectedIndex)
                homeToolsSeg.SelectedIndex = tools.SelectedIndex;
            homeOverview.SetQuotaFilter(!settings.IncludeCodex ? "CodexDisabled" : CurrentToolFilter);
        }
        finally { binding = wasBinding; }
    }
    private void SyncSubscriptionRangeOption()
    {
        // Keep date presets identical across All Tools / Codex / Antigravity so top-bar options and positions never jump.
        bool hasPlan = AnyConfiguredPrimaryPlan() is not null;
        bool hasPrev = AnyConfiguredPreviousCycle() is not null;
        int curIdx = range.Items.IndexOf(SubscriptionRangeLabel);
        int prevIdx = range.Items.IndexOf(PreviousSubscriptionRangeLabel);
        bool wasBinding = binding;
        binding = true;
        try
        {
            if (hasPlan && curIdx < 0)
            {
                int insertAt = prevIdx >= 0 ? prevIdx : range.Items.IndexOf("自定义");
                range.Items.Insert(insertAt >= 0 ? insertAt : range.Items.Count, SubscriptionRangeLabel);
                prevIdx = range.Items.IndexOf(PreviousSubscriptionRangeLabel);
            }
            else if (!hasPlan && curIdx >= 0)
            {
                bool wasSelected = Equals(range.SelectedItem, SubscriptionRangeLabel);
                range.Items.RemoveAt(curIdx);
                prevIdx = range.Items.IndexOf(PreviousSubscriptionRangeLabel);
                if (wasSelected) range.SelectedItem = "近 30 天";
                // The expired plan and its badge leave the UI together, even while a query is pending.
                subscriptionSummary = null;
                metrics.SetSubscriptions([], false);
            }

            if (hasPrev && prevIdx < 0)
            {
                int customIdx = range.Items.IndexOf("自定义");
                range.Items.Insert(customIdx >= 0 ? customIdx : range.Items.Count, PreviousSubscriptionRangeLabel);
            }
            else if (!hasPrev && prevIdx >= 0)
            {
                bool wasSelected = Equals(range.SelectedItem, PreviousSubscriptionRangeLabel);
                range.Items.RemoveAt(prevIdx);
                if (wasSelected) range.SelectedItem = range.Items.Contains(SubscriptionRangeLabel) ? SubscriptionRangeLabel : "近 30 天";
                subscriptionSummary = null;
            }
        }
        finally { binding = wasBinding; }
        SyncHomeControls();
    }
    private void OpenSubscriptionDialog()
    {
        var today = DateOnly.FromDateTime(ShanghaiToday());
        bool wasSubscriptionRange = IsSubscriptionRange(range.SelectedItem);
        using var dialog = new SubscriptionDialog(all, settings, today, CurrentToolFilter);
        dialog.ShowDialog(this);
        if (dialog.Changed)
        {
            subscriptionSummary = null;
            settings.Save(dataDirectory);
            SyncSubscriptionRangeOption();
        }
        if (dialog.JumpRequest is { } jump)
        {
            binding = true;
            try
            {
                allDays = false;
                if (tools.Visible)
                {
                    int scopeIdx = jump.ToolScope switch
                    {
                        "Codex" => tools.Items.IndexOf("Codex"),
                        "Antigravity" => tools.Items.IndexOf("Antigravity"),
                        "WorkBuddy" => tools.Items.IndexOf("WorkBuddy"),
                        _ => 0
                    };
                    tools.SelectedIndex = scopeIdx >= 0 ? scopeIdx : 0;
                }
                SyncSubscriptionRangeOption();
                if (jump.IsActiveCurrent && range.Items.Contains(SubscriptionRangeLabel))
                    range.SelectedItem = SubscriptionRangeLabel;
                else
                    range.SelectedItem = "自定义";
                first.Enabled = last.Enabled = true;
                first.Value = jump.Start.ToDateTime(TimeOnly.MinValue);
                last.Value = jump.End.ToDateTime(TimeOnly.MinValue);
                UpdateDateFields();
            }
            finally { binding = false; }
            adaptHeight?.Invoke();
            Render();
            toast.ShowMessage($"已切换至周期 {jump.Start:MM.dd}–{jump.End:MM.dd}");
        }
        else if (dialog.Changed)
        {
            if (wasSubscriptionRange || IsSubscriptionRange(range.SelectedItem)) SetRange();
            else Render();
        }
    }
    private sealed record SubscriptionSummary(UsageEntry[] Records, DateOnly Day, string? Tool, bool ViewingPreviousCycle, SubscriptionCycleEvaluation[] Cycles);
    private SubscriptionSummary? subscriptionSummary;
    private void DisplaySubscriptionSummary(SubscriptionSummary summary)
    {
        subscriptionSummary = summary;
        var evals = summary.Cycles;
        bool viewingCycle = false;
        if (evals.Length == 1 && !allDays)
        {
            var expectedEnd = SubscriptionTracker.DisplayEndDate(evals[0].Window, evals[0].EffectiveStart, summary.Day);
            viewingCycle = DateOnly.FromDateTime(first.Value.Date) == evals[0].EffectiveStart
                && (DateOnly.FromDateTime(last.Value.Date) == expectedEnd || DateOnly.FromDateTime(last.Value.Date) == evals[0].Window.End);
        }
        metrics.SetSubscriptions(evals, viewingCycle);
    }
    private void SetRange()
    {
        if (binding) return;
        binding = true; var day = ShanghaiToday(); lastResolvedDay = day;
        string? preset = range.SelectedItem as string; allDays = preset == "全部历史";
        if (preset != "自定义")
        {
            if (preset == "全部历史")
            {
                bool merge = settings.UseHistoricalDateMerge;
                int minDayNum = int.MaxValue;
                for (int i = 0; i < all.Length; i++)
                    if (all[i].At is long rawAt)
                    {
                        int dNum = UsageCalendar.StatisticsDayNumber(rawAt, merge);
                        if (dNum < minDayNum) minDayNum = dNum;
                    }
                first.Value = minDayNum == int.MaxValue ? day : DateOnly.FromDayNumber(minDayNum).ToDateTime(TimeOnly.MinValue);
                last.Value = day;
            }
            else if (preset == SubscriptionRangeLabel && (CurrentViewPrimaryPlan() ?? AnyConfiguredPrimaryPlan()) is { } activePlan)
            {
                var todayDate = DateOnly.FromDateTime(day);
                var cycle = SubscriptionTracker.CurrentCycle(activePlan, todayDate);
                var pricing = SubscriptionTracker.ResolveCyclePricing(activePlan, cycle);
                var endDate = SubscriptionTracker.DisplayEndDate(cycle, pricing.EffectiveStart, todayDate);
                first.Value = pricing.EffectiveStart.ToDateTime(TimeOnly.MinValue);
                last.Value = endDate.ToDateTime(TimeOnly.MinValue);
            }
            else if (preset == PreviousSubscriptionRangeLabel && (CurrentViewPreviousCycle() ?? AnyConfiguredPreviousCycle()) is { } previousCycle)
            {
                first.Value = previousCycle.EffectiveStart.ToDateTime(TimeOnly.MinValue);
                last.Value = previousCycle.End.ToDateTime(TimeOnly.MinValue);
            }
            else
            {
                first.Value = preset switch { "今天" => day, "昨天" => day.AddDays(-1), "近 3 天" => day.AddDays(-2), "近 7 天" => day.AddDays(-6), _ => day.AddDays(-29) };
                last.Value = preset == "昨天" ? day.AddDays(-1) : day;
            }
        }
        first.Enabled = last.Enabled = !allDays; UpdateDateFields(); binding = false; SyncHomeControls(); Render();
    }
    private void UpdateDateFields() => dateFields.Visible = Equals(range.SelectedItem, "自定义");
    private void CustomRange() { if (binding) return; binding = true; allDays = false; range.SelectedItem = "自定义"; UpdateDateFields(); binding = false; SyncHomeControls(); Render(); }
    private void SetDay(string day) { binding = true; allDays = false; range.SelectedItem = "自定义"; first.Enabled = last.Enabled = true; first.Value = last.Value = DateTime.Parse(day); UpdateDateFields(); binding = false; SyncHomeControls(); Render(); }
    private void SelectHomeDay(string day)
    {
        if (!TrySelectDailyRow(day))
        {
            requestedHomeDay = day;
            SetDay(day);
        }
    }
    private bool TrySelectDailyRow(string day)
    {
        foreach (DataGridViewRow row in dailyGrid.Rows)
        {
            if (row.Tag is not DailyRow { Gap: false } date || date.First != day) continue;
            dailyGrid.CurrentCell = row.Cells[0];
            RevealDailyRow(row);
            homeOverview.SelectDay(DateOnly.ParseExact(day, "yyyy-MM-dd"));
            return true;
        }
        return false;
    }
    private void RevealDailyRow(DataGridViewRow row)
    {
        var bounds = dailyGrid.GetRowDisplayRectangle(row.Index, false);
        if (!row.Displayed || bounds.Bottom > dailyGrid.ClientSize.Height ||
            bounds.Top < dailyGrid.ColumnHeadersHeight)
            dailyGrid.FirstDisplayedScrollingRowIndex = row.Index;
    }
    private Task RefreshHomeQuotaAsync()
    {
        if (homeQuotaRead.IsCompleted) homeQuotaRead = ReadHomeAsync();
        return homeQuotaRead;
        async Task ReadHomeAsync()
        {
            var snapshot = await ReadQuotaPageAsync(false);
            if (!IsDisposed && !stop.IsCancellationRequested) homeOverview.SetQuota(snapshot, CurrentToolFilter);
        }
    }
    private Task<QuotaPageSnapshot> ReadQuotaPageAsync(bool fullHistory) => Task.Run<QuotaPageSnapshot>(() =>
    {
        try { return new(QuotaTrendData.Read(dataDirectory, clock.GetUtcNow(), fullHistory), null, null); }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        { return new(null, "暂时无法读取额度记录，请稍后再试。", null); }
    });
    private async Task RefreshQuotaByUserAsync()
    {
        if (!IsDisposed && !stop.IsCancellationRequested) await quotaPage.RefreshAsync();
    }

    internal TimeSpan RefreshRemaining => refreshSchedule.Remaining;
    internal async Task RefreshTickAsync()
    {
        if (lastResolvedDay != ShanghaiToday())
        {
            SyncSubscriptionRangeOption();
            if (range.SelectedItem as string != "自定义") SetRange();
            else { lastResolvedDay = ShanghaiToday(); Render(); }
        }
        UpdateRefreshCaption();
        if (!busy && refreshSchedule.Due) await RefreshHistory();
        else if (!busy && PendingStorePoll.IsCompleted && clock.GetUtcNow() >= nextStorePoll)
        {
            nextStorePoll = clock.GetUtcNow().AddMinutes(1);
            PendingStorePoll = ObserveCommittedUsageAsync();
            if (viewingHome) _ = RefreshHomeQuotaAsync();
        }
    }

    private async Task ObserveCommittedUsageAsync()
    {
        try
        {
            long revision = await Task.Run(() =>
            {
                try { speedSampler.Poll(stop.Token); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    // A failed optional speed-tag write retains its cursor. WAL readers can still see committed usage.
                }
                return UsageStore.ReadCommittedRevision(dataDirectory);
            }, stop.Token);
            // A scheduled collection or live capture may have written new facts between hourly scans.
            // Reload only the committed snapshot, without scanning sources or resetting the hour.
            Task? reload = null;
            await RunOnUiAsync(() =>
            {
                if (!busy && !stop.IsCancellationRequested && revision != loadedDataVersion)
                    reload = ReloadAsync();
            });
            if (reload is not null) await reload;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // Retry the short read-only revision check on the next tick.
        }
    }
    private void UpdateRefreshCaption()
    {
        int seconds = (int)Math.Ceiling(refreshSchedule.Remaining.TotalSeconds);
        string countdown = $"{seconds / 60:00}:{seconds % 60:00}";
        refresh.AccessibleDescription = busy ? "正在更新" : $"下次自动更新 {countdown}";
        if (refresh is FluentButton refreshBtn)
            refreshBtn.IdleSuffix = busy || !hasLoadedOnce || seconds <= 0 ? null : countdown;
        bool invalidRange = !allDays && first.Value.Date > last.Value.Date;
        bool failed = !busy && refreshError is not null;
        scope.Text = invalidRange ? "起始日期应早于或等于结束日期。"
            : failed ? "更新未完成，可查看统计提示。" : "";
        scope.ForeColor = invalidRange || failed ? DashboardStyle.Warning : DashboardStyle.Muted;
        scope.Visible = scope.Text.Length > 0;
    }
    private async Task RefreshHistory(bool verifySources = false, bool userInitiated = false)
    {
        if (busy) return; busy = true; refresh.Enabled = false; progress.Visible = true;
        if (refresh is FluentButton refreshBtn) refreshBtn.SetActionState(ButtonActionState.Busy);
        if (viewingHome) _ = RefreshHomeQuotaAsync();
        contextTip.Dismiss(); UpdateRefreshCaption();
        var progressReporter = new Progress<ScanProgress>(p => { if (IsDisposed || !busy) return; progress.Maximum = Math.Max(1, p.Total); progress.Value = Math.Min(p.Done, progress.Maximum); subtitle.Text = p.Message + " · 可以继续查看已保存数据"; });
        bool succeeded = false;
        int updatedFiles = 0;
        try
        {
            var scan = await Task.Run(() =>
            {
                var r = HistoryCollector.Collect(home, dataDirectory, speedSampler, progressReporter, stop.Token, verifySources, antigravityHome, workbuddyHome);
                return (Report: r, DataVersion: UsageStore.ReadCommittedRevision(dataDirectory));
            }, stop.Token);
            bool needsReload = false;
            await RunOnUiAsync(() =>
            {
                if (IsDisposed) return;
                refreshError = null;
                succeeded = true;
                updatedFiles = scan.Report.Updated;
                // Skip a full 65k-row SQLite reload + re-render when scan found zero changes and DB version is unchanged.
                if (hasLoadedOnce && !verifySources && scan.Report.Updated == 0 && scan.DataVersion == loadedDataVersion)
                {
                    report = scan.Report;
                    LoadedHistory = true;
                }
                else
                {
                    needsReload = true;
                }
            });
            if (needsReload)
            {
                await ReloadAsync();
                await RunOnUiAsync(() => { if (!IsDisposed) LoadedHistory = true; });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { await RunOnUiAsync(() => { if (!IsDisposed) refreshError = ex.Message; }); }
        finally
        {
            await RunOnUiAsync(() =>
            {
                busy = false;
                refreshSchedule.Reset();
                if (!IsDisposed)
                {
                    refresh.Enabled = true; progress.Visible = false; UpdateRefreshCaption(); RenderCaption(currentCost);
                    if (refresh is FluentButton btn)
                    {
                        if (succeeded && userInitiated)
                        {
                            btn.SetActionState(ButtonActionState.Done);
                            toast.ShowMessage(updatedFiles > 0 ? $"统计已更新 · 新增/变化 {updatedFiles:N0} 个来源" : "已是最新统计 · 无新增日志");
                        }
                        else btn.SetActionState(ButtonActionState.Idle);
                    }
                }
            });
        }
        if (capturePath is not null && !IsDisposed)
        {
            await Task.Delay(350);
            if (IsDisposed) return;
            Directory.CreateDirectory(Path.GetDirectoryName(capturePath)!);
            using var bitmap = new Bitmap(Width, Height); DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
            bitmap.Save(capturePath); Close();
        }
    }
    private Task RunOnUiAsync(Action action)
    {
        if (IsDisposed) return Task.CompletedTask;
        if (!InvokeRequired) { action(); return Task.CompletedTask; }
        if (!IsHandleCreated) return Task.CompletedTask;
        var tcs = new TaskCompletionSource();
        try
        {
            BeginInvoke(() =>
            {
                try { if (!IsDisposed) action(); tcs.TrySetResult(); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
        }
        catch (ObjectDisposedException) { tcs.TrySetResult(); }
        catch (InvalidOperationException) { tcs.TrySetResult(); }
        return tcs.Task;
    }

    private int reloadRevision;
    private Task Reload() => ReloadAsync();
    private async Task ReloadAsync()
    {
        int revision = ++reloadRevision;
        try
        {
            var loaded = await Task.Run(() =>
            {
                using var store = new UsageStore(dataDirectory);
                var snapshot = store.ReadSnapshot();
                return (snapshot.Records, Report: store.LastReport(), Titles: HistoryCollector.Titles(home, antigravityHome, workbuddyHome), snapshot.Pending, snapshot.Sources, DataVersion: snapshot.Revision);
            }, stop.Token);
            Task? presentation = null;
            await RunOnUiAsync(() =>
            {
                if (IsDisposed || stop.IsCancellationRequested || revision != reloadRevision) return;
                all = loaded.Records; report = loaded.Report; titles = loaded.Titles; pendingObservations = loaded.Pending; sourceReconciliation = loaded.Sources;
                loadedDataVersion = loaded.DataVersion; hasLoadedOnce = true;
                BindFilters(); SetRange();
                presentation = PendingPresentation;
            });
            if (presentation is not null) await presentation;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { await RunOnUiAsync(() => { if (!IsDisposed) { refreshError = "无法打开统计库：" + ex.Message; statusDetail = refreshError; UpdateDetailsState(); } }); }
    }
    private sealed record ChoiceItem(string Label, string? Value) { public override string ToString() => Label; }
    private void BindFilters()
    {
        binding = true;
        var projectLookup = settings.CreateProjectLookup();
        var modelLatest = new Dictionary<string, long>(StringComparer.Ordinal);
        var projectGroupsMap = new Dictionary<string, (string FirstPath, long MaxAt, HashSet<string> Dirs)>(StringComparer.Ordinal);
        var presentRoles = new HashSet<string>(StringComparer.Ordinal);
        bool hasAntigravity = false;
        bool hasWorkBuddyRecords = false;

        // Single pass over all records instead of four separate LINQ passes.
        for (int i = 0; i < all.Length; i++)
        {
            var e = all[i];
            if (e.IsAntigravity) hasAntigravity = true;
            else if (e.IsWorkBuddy) hasWorkBuddyRecords = true;
            if (!settings.IsEntryIncluded(e)) continue;
            long atVal = e.At ?? long.MinValue;
            if (!modelLatest.TryGetValue(e.Model, out long mMax) || atVal > mMax) modelLatest[e.Model] = atVal;
            presentRoles.Add(e.Agent);
            string pKey = projectLookup.Key(e.Project);
            if (!projectGroupsMap.TryGetValue(pKey, out var pInfo))
                projectGroupsMap[pKey] = (e.Project, atVal, new HashSet<string>(StringComparer.Ordinal) { e.Project });
            else
            {
                pInfo.Dirs.Add(e.Project);
                if (atVal > pInfo.MaxAt) projectGroupsMap[pKey] = (pInfo.FirstPath, atVal, pInfo.Dirs);
            }
        }

        hasWorkBuddy = hasWorkBuddyRecords || Core.WorkBuddyPaths.ResolveHome(home, workbuddyHome, includeWorkBuddy: true) is not null;
        SyncToolOptions();
        hasToolChoices = (hasAntigravity || antigravityHome is not null || hasWorkBuddy) && tools.Items.Count > 1;
        tools.Visible = hasToolChoices;
        // Home always exposes tool choices so an unsampled account can show its empty state.
        if (!hasToolChoices && !viewingHome && tools.SelectedIndex != 0) tools.SelectedIndex = 0;

        var modelNames = ModelOrder.SortNames(modelLatest.Select(kv => (kv.Key, kv.Value)));
        ModelPalette.Register(modelNames);
        Fill(models, "全部模型", modelNames.Select(v => new ChoiceItem(v, v)));

        var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var kv in projectGroupsMap)
        {
            string name = projectLookup.Name(kv.Value.FirstPath);
            nameCounts[name] = nameCounts.GetValueOrDefault(name) + 1;
        }
        var orderedProjects = projectGroupsMap.OrderByDescending(kv => kv.Value.MaxAt).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        ModelPalette.RegisterProjects(orderedProjects.Select(kv => projectLookup.Name(kv.Value.FirstPath)));
        Fill(projects, "全部项目", orderedProjects.Select(kv =>
        {
            string name = projectLookup.Name(kv.Value.FirstPath);
            string originTag = kv.Key == HistorySettings.UncategorizedProjectKey ? $" · 自动归并 / {kv.Value.Dirs.Count} 个目录"
                : kv.Key.StartsWith("group:", StringComparison.Ordinal) ? $" · 分组 / {kv.Value.Dirs.Count} 个目录"
                : " · " + settings.ProjectOrigin(kv.Value.FirstPath);
            string label = name + originTag + (nameCounts[name] > 1 ? " · " + kv.Value.FirstPath : "");
            return new ChoiceItem(label, kv.Key);
        }));

        foreach (Control item in recentProjects.Controls.Cast<Control>().ToArray()) item.Dispose();
        recentProjects.Controls.Clear();
        recentProjects.Controls.Add(new Label { Text = "最近项目", AutoSize = true, ForeColor = DashboardStyle.Subtle, Font = Presentation.TextFont(8), Margin = new Padding(8, 0, 0, 6) });
        foreach (var kv in orderedProjects.Take(3))
        {
            string key = kv.Key, name = projectLookup.Name(kv.Value.FirstPath);
            var recent = new FluentButton { Text = name, Tag = key, Width = 128, Height = 28, Rail = true, Navigation = true, Font = Presentation.TextFont(8.5f),
                AccessibleName = "最近项目：" + name, AccessibleDescription = string.Join("；", kv.Value.Dirs), Margin = new Padding(0, 0, 0, 2) };
            contextTip.SetToolTip(recent, Presentation.ShortTip(name + "\n" + kv.Value.FirstPath));
            recent.Click += (_, _) =>
            {
                if (viewingQuota || viewingHome) { navigateToPage(1); SelectValue(projects, key); }
                else if ((projects.SelectedItem as ChoiceItem)?.Value == key) projects.SelectedIndex = 0;
                else SelectValue(projects, key);
            };
            recentProjects.Controls.Add(recent);
        }
        projects.DropDownWidth = 900;
        contextTip.SetToolTip(projects, "");
        string? previousAgent = (agents.SelectedItem as ChoiceItem)?.Value;
        var roleNames = new[] { new ChoiceItem("主会话", "主会话"), new ChoiceItem("子智能体", "子智能体"), new ChoiceItem("自动审查", "自动审查"), new ChoiceItem("未识别", "实时补采") };
        agents.ReplaceItems(new[] { new ChoiceItem("全部角色", null) }.Concat(roleNames.Where(role => presentRoles.Contains(role.Value!))),
            item => ((ChoiceItem)item).Value == previousAgent);
        binding = false;
        SyncRecentProjectSelection();
        static void Fill(ComboBox combo, string label, IEnumerable<ChoiceItem> items)
        {
            string? previous = (combo.SelectedItem as ChoiceItem)?.Value;
            combo.Items.Clear(); combo.Items.Add(new ChoiceItem(label, null)); combo.Items.AddRange(items.Cast<object>().ToArray());
            combo.SelectedIndex = 0;
            foreach (ChoiceItem item in combo.Items) if (item.Value == previous) { combo.SelectedItem = item; break; }
        }
    }
    private static void SelectValue(ComboBox combo, string value) { foreach (ChoiceItem item in combo.Items) if (item.Value == value) { combo.SelectedItem = item; return; } }
    private DashboardProjection? projection;
    private CancellationTokenSource? queryCancellation;
    private int queryRevision;
    private int appliedQueryRevision = -1;
    private HistorySettings? appliedOptions;
    internal Task PendingPresentation { get; private set; } = Task.CompletedTask;
    internal double LastUiCommitMilliseconds { get; private set; }
    private ModelChartStyle CurrentChartStyle(int tabIndex) => tabIndex switch
    {
        1 => projectView.SelectedIndex switch { 0 => ModelChartStyle.Stacked, 1 => ModelChartStyle.Lines, _ => ModelChartStyle.Single },
        2 => modelView.SelectedIndex switch { 0 => ModelChartStyle.Stacked, 1 => ModelChartStyle.Lines, _ => ModelChartStyle.Single },
        _ => ModelChartStyle.Single
    };
    private static (Func<UsageEntry, string> Selector, string[] Names) BuildProjectSeries(DashboardGroup[] projectGroups, HistorySettings options)
    {
        var lookup = options.CreateProjectLookup();
        var nameByKey = new Dictionary<string, string>(projectGroups.Length, StringComparer.Ordinal);
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>(projectGroups.Length);
        foreach (var group in projectGroups)
        {
            string label = group.Name;
            if (!seenNames.Add(label))
            {
                string suffix = group.Paths.Length > 0 && !string.IsNullOrWhiteSpace(group.Paths[0]) ? group.Paths[0] : group.Key;
                label = $"{group.Name} ({suffix})";
                seenNames.Add(label);
            }
            nameByKey[group.Key] = label;
            names.Add(label);
        }
        ModelPalette.RegisterProjects(names);
        return (e => nameByKey.TryGetValue(lookup.Key(e.Project), out string? label) ? label : lookup.Name(e.Project), names.ToArray());
    }
    private void Render(bool debounce = false)
    {
        if (binding || IsDisposed || stop.IsCancellationRequested) return;
        queryCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        queryCancellation = cancellation;
        int revision = ++queryRevision;
        // Invalidate an in-flight chart immediately, before the next query has completed.
        trendCancellation?.Cancel(); ++trendRevision;
        if (!allDays && first.Value.Date > last.Value.Date) { queryCancellation = null; cancellation.Dispose(); statusDetail = "起始日期应早于或等于结束日期。"; UpdateDetailsState(); UpdateRefreshCaption(); return; }
        var filter = new HistoryFilter(allDays ? null : first.Value.ToString("yyyy-MM-dd"), allDays ? null : last.Value.ToString("yyyy-MM-dd"),
            (models.SelectedItem as ChoiceItem)?.Value, (projects.SelectedItem as ChoiceItem)?.Value, (agents.SelectedItem as ChoiceItem)?.Value, search.Text.Trim(),
            sources.SelectedIndex == 1 ? UsageSource.Logs : sources.SelectedIndex == 2 ? UsageSource.Realtime : null,
            CurrentToolFilter);
        var records = all; var options = settings.Clone(); var names = titles;
        int tabIndex = tabs.SelectedIndex;
        int hours = new[] { -1, 0, 1, 3, 6, 12 }[Math.Max(0, granularity.SelectedIndex)];
        var style = CurrentChartStyle(tabIndex);
        PendingPresentation = PresentQueryAsync(revision, records, filter, options, names, tabIndex, hours, style, trendRevision, debounce, cancellation);
    }
    private async Task PresentQueryAsync(int revision, UsageEntry[] records, HistoryFilter filter, HistorySettings options,
        Dictionary<string, string> names, int tabIndex, int hours, ModelChartStyle style, int initialTrendRevision, bool debounce, CancellationTokenSource cancellation)
    {
        try
        {
            if (debounce)
                // Coalesce fast typing without holding the UI thread or starting obsolete workers.
                await Task.Delay(45, cancellation.Token);
            bool hasChartModelFilter = tabIndex == 2 && style != ModelChartStyle.Single && (onlyMajorModels.Checked || selectedChartModels is not null);
            bool isProjectMulti = tabIndex == 1 && style != ModelChartStyle.Single;
            bool prebuildTrend = tabIndex == 0 || isProjectMulti || (tabIndex == 2 && style != ModelChartStyle.Single && !hasChartModelFilter);
            var sessionSortOrder = CurrentSessionSort;
            var today = DateOnly.FromDateTime(ShanghaiToday());
            string rangeLabel = range.SelectedItem as string ?? "近 30 天";
            bool allDaysSnapshot = allDays;
            var cachedSummary = subscriptionSummary;
            var computed = await Task.Run(() =>
            {
                var proj = DashboardQuery.Build(records, filter, options, names, cancellation.Token, includeSessions: tabIndex == 3, sessionSort: sessionSortOrder);
                UsageBucket[]? buckets = null;
                string[]? seriesNames = null;
                if (prebuildTrend)
                {
                    if (isProjectMulti)
                    {
                        var (selector, projNames) = BuildProjectSeries(proj.Projects, options);
                        buckets = UsageTimeline.Build(proj.Days, proj.Selected, hours, options, byModel: true, seriesKeySelector: selector);
                        seriesNames = projNames;
                    }
                    else
                    {
                        buckets = UsageTimeline.Build(proj.Days, proj.Selected, hours, options, style != ModelChartStyle.Single);
                        seriesNames = style == ModelChartStyle.Single ? [] : proj.Models.Select(m => m.Name).ToArray();
                    }
                }
                cancellation.Token.ThrowIfCancellationRequested();
                bool viewingPreviousCycle = rangeLabel == PreviousSubscriptionRangeLabel;
                var enabledRecords = options.IncludeCodex && options.IncludeAntigravity && options.IncludeWorkBuddy
                    ? records : records.Where(options.IsEntryIncluded).ToArray();
                var summary = cachedSummary is not null && ReferenceEquals(records, cachedSummary.Records)
                    && today == cachedSummary.Day && filter.Tool == cachedSummary.Tool
                    && viewingPreviousCycle == cachedSummary.ViewingPreviousCycle ? cachedSummary
                    : new SubscriptionSummary(records, today, filter.Tool, viewingPreviousCycle,
                        viewingPreviousCycle && SubscriptionTracker.LatestCompletedCycle(options, filter.Tool, today) is { } prev
                            ? [SubscriptionTracker.Evaluate(prev.Plan, prev.Window, enabledRecords, options, today)]
                            : SubscriptionTracker.EvaluateCurrentForView(enabledRecords, options, today, filter.Tool));
                var homeData = BuildHomeOverview(enabledRecords, proj, options, today, filter.Tool, rangeLabel, allDaysSnapshot, summary.Cycles);
                return (Projection: proj, Buckets: buckets, SeriesNames: seriesNames, Summary: summary, Home: homeData);
            }, cancellation.Token);
            Task? pendingTrendTask = null;
            await RunOnUiAsync(() =>
            {
                if (IsDisposed || cancellation.IsCancellationRequested || revision != queryRevision) return;
                var result = computed.Projection;
                if (result.SessionsLoaded && CurrentSessionSort != sessionSortOrder)
                    result = result with { Sessions = HistoryQuery.SortSessionTree(result.Sessions, CurrentSessionSort) };
                long commitStarted = Stopwatch.GetTimestamp();
                projection = result; selected = result.Selected; currentDays = result.Days; tree = result.Sessions;
                appliedOptions = options;
                currentCost = result.Cost;
                bool activeFilter = HasActiveFilter;
                rendering = true;
                try
                {
                    metrics.Totals = result.Totals; metrics.SetPresentation(settings.CompactNumbers, result.Cost);
                    DisplaySubscriptionSummary(computed.Summary);
                    homeOverview.SetData(computed.Home);
                    inspector.SetPreparedData(result.Totals, result.Models.Select(m => (m.Name, m.Totals.Total)).ToArray(), settings.CompactNumbers, "当前筛选");
                    trend.HasActiveFilter = activeFilter;
                    Array.Fill(dirtyTabs, true); EnsureCurrentTab();
                }
                finally { rendering = false; }
                appliedQueryRevision = revision;
                UpdateChartModelsCaption();
                RenderCaption(result.Cost);
                LastUiCommitMilliseconds = Stopwatch.GetElapsedTime(commitStarted).TotalMilliseconds;
                // Apply precomputed chart directly when tab/granularity/style stayed the same to avoid a second worker roundtrip.
                int currentHours = new[] { -1, 0, 1, 3, 6, 12 }[Math.Max(0, granularity.SelectedIndex)];
                var currentStyle = CurrentChartStyle(tabs.SelectedIndex);
                if (prebuildTrend && computed.Buckets is not null && initialTrendRevision == trendRevision
                    && tabs.SelectedIndex == tabIndex && currentHours == hours && currentStyle == style)
                {
                    long trendStart = Stopwatch.GetTimestamp();
                    bool sceneChange = sceneChangeRequested; sceneChangeRequested = false;
                    if (sceneChange) trend.BeginSceneChange();
                    trend.ProjectSeries = isProjectMulti;
                    trend.Scope = "当前筛选"; trend.SetFolding(foldIdle.Checked, expandedGaps);
                    trend.SetPreparedDays(result.Days, result.Selected, options, style, hours, computed.Buckets, computed.SeriesNames!);
                    if (sceneChange) trend.CommitSceneChange();
                    LastTrendCommitMilliseconds = Stopwatch.GetElapsedTime(trendStart).TotalMilliseconds;
                    PendingTrend = Task.CompletedTask;
                }
                else
                {
                    UpdateTrend();
                    pendingTrendTask = PendingTrend;
                }
            });
            if (pendingTrendTask is not null) await pendingTrendTask;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await RunOnUiAsync(() => { if (!IsDisposed && revision == queryRevision) { statusDetail = "查询未完成：" + ex.Message; UpdateDetailsState(); } });
        }
        finally { if (ReferenceEquals(queryCancellation, cancellation)) queryCancellation = null; cancellation.Dispose(); }
    }
    private static HomeOverviewData BuildHomeOverview(UsageEntry[] allRecords, DashboardProjection proj, HistorySettings options,
        DateOnly today, string? toolFilter, string rangeLabel, bool isAllDays, SubscriptionCycleEvaluation[] subscriptions)
    {
        var prices = new ApiPricing.PriceLookup(options);
        var projects = options.CreateProjectLookup();
        // Monday-first, including the current partial week. The heatmap intentionally spans the range filter.
        int weekday = ((int)today.DayOfWeek + 6) % 7;
        DateOnly start = today.AddDays(-23 * 7 - weekday);
        var days = new HomeActivityAccumulator?[168];
        foreach (var entry in allRecords)
        {
            if (entry.At is not long at || toolFilter is not null &&
                !string.Equals(entry.ToolName, toolFilter, StringComparison.OrdinalIgnoreCase)) continue;
            int index = UsageCalendar.StatisticsDayNumber(at, options.UseHistoricalDateMerge) - start.DayNumber;
            if (index < 0 || index > today.DayNumber - start.DayNumber) continue;
            (days[index] ??= new()).Add(entry, prices, projects);
        }
        var heatmap = new HomeHeatmapDay[days.Length];
        for (int i = 0; i < days.Length; i++)
        {
            var day = start.AddDays(i);
            heatmap[i] = days[i]?.Build(day) ?? new(day, 0, CostSummary.Empty, 0, day > today, null, null);
        }
        var current = days[today.DayNumber - start.DayNumber];
        string caption = isAllDays ? "全部历史" : rangeLabel;
        if (proj.Days.Length > 0)
        {
            string first = proj.Days[0].Day.Replace('-', '.');
            string last = proj.Days[^1].Day.Replace('-', '.');
            string end = first.Length == 10 && last.Length == 10 && first[..4] == last[..4] ? last[5..] : last;
            caption += first == last ? $" · {first}" : $" · {first} — {end}";
        }
        int agRequests = 0, wbRequests = 0;
        for (int i = 0; i < proj.Selected.Length; i++)
        {
            if (proj.Selected[i].IsAntigravity) agRequests++;
            else if (proj.Selected[i].IsWorkBuddy) wbRequests++;
        }
        return new(caption, proj.Totals, proj.Cost, current?.Totals.Build() ?? UsageTotals.Empty,
            current?.Cost.Build() ?? CostSummary.Empty, subscriptions, heatmap,
            SpeedTierSummary.Build(proj.Selected, options.TreatAllReviewFree), options.CompactNumbers,
            agRequests, wbRequests,
            options.IncludeCodex, options.IncludeAntigravity, options.IncludeWorkBuddy);
    }
    private void EnsureSessionsMaterialized()
    {
        if (projection is { SessionsLoaded: false } p)
        {
            var computed = HistoryQuery.Sessions(p.Selected, all, appliedOptions ?? settings, CurrentSessionSort);
            projection = p with { Sessions = computed, SessionsLoaded = true };
            tree = computed;
        }
    }
    private void EnsureCurrentTab()
    {
        int index = viewingHome ? 0 : tabs.SelectedIndex;
        if (index < 0) return;
        if (!dirtyTabs[index])
        {
            UpdateTableMeta();
            return;
        }
        bool wasRendering = rendering; rendering = true;
        try
        {
            switch (index)
            {
                case 0: RenderDaily(); break;
                case 1: RenderProjects(); break;
                case 2: RenderModels(); break;
                case 3: EnsureSessionsMaterialized(); RenderSessions(); break;
            }
            dirtyTabs[index] = false;
            UpdateTableMeta();
            UpdateFilterActionStates();
            SyncEmptyOverlays();
        }
        finally { rendering = wasRendering; }
    }
    private void RenderProjects()
    {
        using var rows = new DashboardGridRows(projectGrid);
        var overallTotals = projection?.Totals ?? UsageTotals.Empty;
        var overallCost = projection?.Cost ?? CostSummary.Empty;
        var projectGroups = projection?.Projects ?? [];
        ModelPalette.RegisterProjects(projectGroups.Select(g => g.Name));
        foreach (var group in projectGroups)
        {
            var totals = group.Totals; var paths = group.Paths;
            bool isUncategorized = group.Key == HistorySettings.UncategorizedProjectKey;
            string origin = isUncategorized ? "自动归并" : settings.ProjectOrigin(paths[0]);
            string dirDisplay = isUncategorized && paths.Length > 1 ? $"{paths.Length} 个未指定目录" : string.Join("；", paths);
            int i = rows.Add(group.Name, totals.Total, "", totals.Requests, totals.Input, totals.Cached, totals.Output, dirDisplay, "", origin, "");
            DashboardStyle.SetCost(rows[i].Cells[2], group.Cost);
            DashboardStyle.SetCache(rows[i].Cells[8], totals);
            DashboardStyle.SetShare(rows[i].Cells[10], totals, group.Cost, overallTotals, overallCost);
            rows[i].Cells[7].Style.ForeColor = DashboardStyle.Muted;
            rows[i].Cells[9].Style.ForeColor = DashboardStyle.Muted;
            rows[i].Tag = group.Key;
            rows[i].Cells[0].ToolTipText = Presentation.ShortTip((isUncategorized ? $"已自动归并 {paths.Length} 个临时/未标记目录" : paths[0]) + "\n" + group.Examples + "\n完整目录见项目分组");
        }
    }
    private void RenderModels()
    {
        using var rows = new DashboardGridRows(modelGrid);
        var overallTotals = projection?.Totals ?? UsageTotals.Empty;
        var overallCost = projection?.Cost ?? CostSummary.Empty;
        foreach (var group in projection?.Models ?? [])
        {
            var t = group.Totals;
            int i = rows.Add(group.Name, t.Total, "", t.Requests, t.Input, t.Cached, t.Output, t.Reasoning, "", "");
            rows[i].Tag = group.Key;
            DashboardStyle.SetCost(rows[i].Cells[2], group.Cost);
            DashboardStyle.SetCache(rows[i].Cells[8], t);
            DashboardStyle.SetShare(rows[i].Cells[9], t, group.Cost, overallTotals, overallCost);
        }
    }
    private void RenderNumbers()
    {
        metrics.SetPresentation(settings.CompactNumbers, currentCost);
        homeOverview.SetCompactNumbers(settings.CompactNumbers);
        inspector.SetFormat(settings.CompactNumbers);
        foreach (var grid in new[] { dailyGrid, projectGrid, modelGrid, sessionGrid }) grid.Invalidate();
        RenderCaption(currentCost);
    }
    private string ActiveFilterSummary()
    {
        var tags = new List<string>(5);
        if (tools.SelectedIndex > 0) tags.Add(tools.SelectedItem?.ToString() ?? "工具");
        if (projects.SelectedIndex > 0) tags.Add("项目");
        if (models.SelectedIndex > 0) tags.Add("模型");
        if (agents.SelectedIndex > 0) tags.Add(agents.SelectedItem?.ToString() ?? "角色");
        if (sources.SelectedIndex > 0) tags.Add(sources.SelectedItem?.ToString() ?? "来源");
        string kw = search.Text.Trim();
        if (kw.Length > 0) tags.Add($"“{(kw.Length > 12 ? kw[..12] + "…" : kw)}”");
        return tags.Count == 0 ? "" : "  ·  已筛选：" + string.Join(" / ", tags);
    }
    private void RenderCaption(CostSummary cost)
    {
        if (!allDays && first.Value.Date > last.Value.Date) { statusDetail = "起始日期应早于或等于结束日期。"; UpdateDetailsState(); UpdateRefreshCaption(); return; }
        if (!busy)
        {
            string start = first.Value.ToString("yyyy.MM.dd");
            string period = allDays ? "全部历史" : first.Value.Date == last.Value.Date ? start : $"{start} — {last.Value:yyyy.MM.dd}";
            subtitle.Text = period + ActiveFilterSummary();
        }
        if (refreshError is not null)
        {
            statusDetail = "更新未完成：" + refreshError + "\n仍显示已保存的统计；上次更新：" + (report?.CheckedAt.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss") ?? "尚无成功记录") + "。可点击“更新统计”重试。";
            UpdateDetailsState(); UpdateRefreshCaption(); return;
        }
        if (report is null) { statusDetail = "首次打开会建立全部历史索引；以后自动补齐遗漏日期。"; UpdateDetailsState(); return; }
        int warnings = report.Failed + report.Malformed + report.Oversized + report.InvalidUsage + report.MissingTimestamp + report.PendingRealtime + report.ContextConflicts + report.UsageConflicts + report.UnallocatedBaselines + report.RetainedSourceRecords;
        statusDetail = $"已索引 {report.Files:N0} 个文件（压缩 {report.Compressed:N0}） · 共 {UsageDisplay.Number(all.Length, settings.CompactNumbers)} 条请求 · 上次更新 {report.CheckedAt.ToOffset(TimeSpan.FromHours(8)):MM-dd HH:mm:ss} · 源日志只读\n"
            + $"{(warnings > 0 ? $"数据提示：读取失败 {report.Failed}，损坏行 {report.Malformed}，超长行 {report.Oversized}，缺失/非法用量 {report.InvalidUsage}，缺时间戳 {report.MissingTimestamp}。 " : "")}"
            + $"费用估算（非账单）；免费审批 {cost.FreeReviews:N0} 次，审批计费未知 {cost.ReviewUnknown:N0} 次；* = 未计价 {UsageDisplay.Number(cost.Unpriced)} 次 / {UsageDisplay.Tokens(cost.UnpricedTokens)} Token。已排除继承通知 {report.Inherited:N0} 条；无记录不等于零用量。";
        UpdateDetailsState();
    }
    private void UpdateDetailsState()
    {
        bool warning = refreshError is not null || pendingObservations.Length > 0 || !allDays && first.Value.Date > last.Value.Date
            || report is { } r && r.Failed + r.Malformed + r.Oversized + r.InvalidUsage + r.MissingTimestamp + r.PendingRealtime + r.ContextConflicts + r.UsageConflicts + r.UnallocatedBaselines + r.RetainedSourceRecords > 0;
        statisticsDetails.Text = warning ? "统计提示" : "统计详情";
        statisticsDetails.ForeColor = warning ? DashboardStyle.Warning : DashboardStyle.Ink;
        if (statisticsDetails is FluentButton detailBtn) detailBtn.Symbol = warning ? AppSymbol.Warning : AppSymbol.Details;
        statisticsDetails.Invalidate();
        statisticsDetails.AccessibleDescription = statusDetail;
        statisticsDetails.AccessibleDescription = statusDetail;
    }
    internal string StatisticsDescription(string? creditHistory = null)
    {
        var text = new StringBuilder();
        if (creditHistory is not null) text.Append("Codex 积分 · 账户记录（独立于看板筛选）\n" + creditHistory + "\n\n");
        if (appliedQueryRevision == queryRevision && appliedOptions is not null)
        {
            text.Append("Codex 登录渠道 · 当前筛选\n" + PaymentChannelSummary.Describe(selected, appliedOptions) + "\n\n");
            var speeds = SpeedTierSummary.Build(selected, appliedOptions.TreatAllReviewFree);
            text.Append("Codex 请求档位 · 当前筛选\n" + speeds.Describe() + "\n\n");
        }
        text.Append(statusDetail);
        text.Append("\n" + refresh.AccessibleDescription);
        text.Append($"\n\n当前来源视图：实时已纳入 {sourceReconciliation.Included:N0}；匹配日志 {sourceReconciliation.Matched:N0}；待对账 {pendingObservations.Length:N0}。待对账输入 {sourceReconciliation.PendingInput:N0} / 输出 {sourceReconciliation.PendingOutput:N0}，未加入主总量。可用下方“待对账记录”逐条查看。");
        if (report is { } r)
        {
            text.Append($"\n\n采集时间：{r.CheckedAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}（北京时间）\n空文件：{r.EmptyFiles:N0} · 真正读取失败：{r.Failed:N0}\n");
            text.Append($"本次跳过 {r.Unchanged:N0} 个未变化文件；增量读取 {r.IncrementalFiles:N0} 个，全量读取 {r.FullFiles:N0} 个；读取 {r.SourceBytesRead / 1048576d:N2} MB，耗时 {r.Seconds:N2} 秒。\n");
            text.Append($"来源对账：已匹配实时观测 {r.MatchedRealtime:N0}；待对账 {r.PendingRealtime:N0}（未混入已归属记录总量）；身份冲突 {r.ContextConflicts:N0}；用量冲突 {r.UsageConflicts:N0}。\n");
            text.Append($"保留的源历史记录 {r.RetainedSourceRecords:N0}；修订响应 {r.RevisedResponses:N0}；未分配累计基线 {r.UnallocatedBaselines:N0}（输入 {r.UnallocatedInput:N0} / 输出 {r.UnallocatedOutput:N0}）。基线是逐来源诊断，可含继承或重复上下文，不代表漏计总量，不虚构请求或日期。\n");
            text.Append($"本次成功导入新日志文件 {r.NewFiles:N0} 个，更新已有日志文件 {r.ChangedFiles:N0} 个；检查总数包含已缓存文件，不代表新增数量。\n");
            text.Append("未变化文件通常只检查属性；每天首次更新会校验首尾。按住 Shift 点击更新统计可完整核验来源内容。追加日志从已保存位置继续，压缩文件变化或检测到改写时重新读取该文件。\n");
            if (r.EmptyPaths.Length > 0) text.Append("\n空文件已跳过，保留源文件；后续有内容时重新读取：\n" + string.Join("\n", r.EmptyPaths));
            foreach (var failure in r.Failures) text.Append($"\n\n读取失败：{failure.Path}\n{failure.Kind}：{failure.Reason}");
            if (r.Failed > r.Failures.Length) text.Append("\n\n旧版报告未保存全部失败路径，更新一次统计后可查看。");
        }
        text.Append("\n\n费用口径\n" + currentCost.Description);
        int liveRecords = all.Count(e => e.Evidence.StartsWith("实时", StringComparison.Ordinal));
        text.Append($"\n\n实时补采\n当前已合并 {liveRecords:N0} 条实时用量记录；按响应证据去重，无法确定重叠的观测单列待对账，不擅自加入已归属记录总量。\n历史无日志、也未接收到实时事件的侧聊无法恢复。项目目录未提供时保留未归属，不推测项目。详情和采集状态见“实时补采”。");
        text.Append("\n\n统计范围\n" + (settings.UseHistoricalDateMerge ? "已启用历史归并：2025-11-03 → 2026-04-19，跳过其间的无请求日期，原始时间保留。" : "按原始发生时间的北京时间日期统计。") + "其他日期保留所选范围。无本地记录不代表账号用量为零。");
        return text.ToString();
    }
    private void ToggleGap(DailyRow row) { if (!expandedGaps.Add(row.Key)) expandedGaps.Remove(row.Key); RenderDaily(); trend.SetFolding(foldIdle.Checked, expandedGaps); }
    private void RenderDaily()
    {
        string? previousDay = (dailyGrid.CurrentRow?.Tag as DailyRow)?.First;
        using (var rows = new DashboardGridRows(dailyGrid))
        foreach (var display in DailyRows.Build(currentDays, !viewingHome && foldIdle.Checked, expandedGaps))
        {
            if (display.Gap)
            {
                int gap = rows.Add(display.Label, "", "", "", "", "", "", "", display.First + " — " + display.Last, "");
                var row = rows[gap]; row.Tag = display; row.DefaultCellStyle.BackColor = DashboardStyle.Ground; row.Height = 26;
                row.Cells[0].ToolTipText = display.First + " — " + display.Last + "\n" + display.Label + "\n仅折叠显示，统计和 CSV 保留逐日记录。无本地记录不代表实际零用量。";
                continue;
            }
            var d = display.Usage!;
            string statusText = d.MergedRequests > 0 ? "已合并 " + string.Join("、", d.MergedFromDays) : d.Totals.Requests == 0 ? "无本地记录" : d.Totals.Unknown > 0 ? "存在缺失字段" : "已记录";
            int i = rows.Add(d.Day, d.Totals.Requests, d.Totals.Total, "", d.Totals.Input, d.Totals.Cached, d.Totals.Output, d.Totals.Reasoning, statusText, "");
            rows[i].Tag = display;
            if (d.Totals.Requests == 0)
            {
                rows[i].Cells[3].Value = "—";
                rows[i].Cells[3].ToolTipText = "无本地记录";
            }
            else DashboardStyle.SetCost(rows[i].Cells[3], d.Cost);
            DashboardStyle.SetCache(rows[i].Cells[9], d.Totals);
            rows[i].Cells[8].Style.ForeColor = d.Totals.Unknown > 0 ? DashboardStyle.Warning : DashboardStyle.Muted;
            if (d.MergedRequests > 0) rows[i].Cells[0].ToolTipText = $"{d.Day}\n已并入 {string.Join("、", d.MergedFromDays)} 的 {d.MergedRequests:N0} 次请求\n原始请求时间保留。";
        }
        if (viewingHome)
        {
            if (requestedHomeDay is { } day) TrySelectDailyRow(day);
            else if (previousDay is null || !Equals(previousDay, (dailyGrid.CurrentRow?.Tag as DailyRow)?.First))
                TrySelectDailyRow(ShanghaiToday().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            requestedHomeDay = null;
            homeOverview.SelectDay(dailyGrid.CurrentRow?.Tag is DailyRow { Gap: false } selectedRow &&
                DateOnly.TryParse(selectedRow.First, out var date) ? date : null);
        }
    }
    private CancellationTokenSource? trendCancellation;
    private int trendRevision;
    private bool sceneChangeRequested;
    internal Task PendingTrend { get; private set; } = Task.CompletedTask;
    internal double LastTrendCommitMilliseconds { get; private set; }
    private void UpdateTrend()
    {
        if (rendering || binding || IsDisposed || stop.IsCancellationRequested) return;
        trendCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop.Token); trendCancellation = cancellation;
        int revision = ++trendRevision;
        var style = CurrentChartStyle(tabs.SelectedIndex);
        bool isProjectSeries = tabs.SelectedIndex == 1 && style != ModelChartStyle.Single;
        string caption = "当前筛选"; string? project = null, model = null; HashSet<string>? ids = null;
        if (tabs.SelectedIndex == 1 && style == ModelChartStyle.Single && projectGrid.CurrentRow?.Tag is string key) { project = key; caption = "项目：" + projectGrid.CurrentRow.Cells[0].Value; }
        else if (tabs.SelectedIndex == 2 && style == ModelChartStyle.Single && modelGrid.CurrentRow?.Cells[0].Value is string name) { model = name; caption = "模型：" + name; }
        else if (tabs.SelectedIndex == 3 && sessionGrid.CurrentRow?.Tag is SessionUsage session)
        {
            ids = [session.Id];
            if (includeChildren.Checked) foreach (var child in tree.SkipWhile(t => t.Id != session.Id).Skip(1).TakeWhile(t => t.Depth > session.Depth)) ids.Add(child.Id);
            caption = "会话" + (includeChildren.Checked ? "及子任务：" : "自身：") + (titles.GetValueOrDefault(session.Id) ?? session.Id);
        }
        var records = selected; var days = currentDays; var options = settings.Clone();
        var projectGroups = isProjectSeries ? projection?.Projects ?? [] : [];
        var visibleChartModels = tabs.SelectedIndex == 2 && style != ModelChartStyle.Single ? ResolveVisibleChartModels(projection) : null;
        string? from = days.FirstOrDefault()?.Day, to = days.LastOrDefault()?.Day;
        int hours = new[] { -1, 0, 1, 3, 6, 12 }[Math.Max(0, granularity.SelectedIndex)];
        PendingTrend = PresentTrendAsync(revision, records, days, options, project, model, ids, visibleChartModels, isProjectSeries, projectGroups, caption, style, from, to, hours, cancellation);
    }
    private HashSet<string>? ResolveVisibleChartModels(DashboardProjection? proj)
    {
        if (proj is null || (!onlyMajorModels.Checked && selectedChartModels is null)) return null;
        if (onlyMajorModels.Checked)
        {
            var major = new HashSet<string>(StringComparer.Ordinal);
            decimal total = proj.Totals.Total;
            foreach (var m in proj.Models)
                if (total <= 0 || m.Totals.Total * 100m >= total) major.Add(m.Name);
            return major;
        }
        return new HashSet<string>(selectedChartModels!, StringComparer.Ordinal);
    }
    private void UpdateChartModelsCaption()
    {
        if (projection is null || projection.Models.Length == 0) { chartModelsButton.Text = "图表模型…"; return; }
        int total = projection.Models.Length;
        if (onlyMajorModels.Checked)
        {
            decimal sum = projection.Totals.Total;
            int shown = projection.Models.Count(m => sum <= 0 || m.Totals.Total * 100m >= sum);
            chartModelsButton.Text = shown < total ? $"图表模型 ({shown}/{total})" : "图表模型…";
        }
        else if (selectedChartModels is not null)
        {
            int shown = projection.Models.Count(m => selectedChartModels.Contains(m.Name));
            chartModelsButton.Text = shown < total ? $"图表模型 ({shown}/{total})" : "图表模型…";
        }
        else chartModelsButton.Text = "图表模型…";
    }
    private void OpenChartModelsSelector()
    {
        if (projection is null || projection.Models.Length == 0) return;
        using var dialog = new ChartModelsDialog(projection.Models, projection.Totals.Total, selectedChartModels, onlyMajorModels.Checked);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        binding = true;
        selectedChartModels = dialog.SelectedModels;
        onlyMajorModels.Checked = dialog.OnlyMajorSelected;
        binding = false;
        UpdateChartModelsCaption();
        UpdateTrend();
    }
    private async Task PresentTrendAsync(int revision, UsageEntry[] records, DailyUsage[] days, HistorySettings options,
        string? project, string? model, HashSet<string>? ids, HashSet<string>? visibleChartModels, bool isProjectSeries, DashboardGroup[] projectGroups,
        string caption, ModelChartStyle style, string? from, string? to, int hours, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Yield();
            var result = await Task.Run(() =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                UsageEntry[] entries;
                if (project is not null)
                {
                    var lookup = options.CreateProjectLookup();
                    entries = records.Where(e => lookup.Key(e.Project) == project).ToArray();
                }
                else if (model is not null) entries = records.Where(e => e.Model == model || e.ModelWithEffort == model).ToArray();
                else if (ids is not null) entries = records.Where(e => ids.Contains(e.ThreadId)).ToArray();
                else if (visibleChartModels is not null)
                    entries = records.Where(e => visibleChartModels.Contains(options.SplitModelByEffort ? e.ModelWithEffort : e.Model)).ToArray();
                else entries = records;
                var daily = ReferenceEquals(entries, records) ? days : HistoryQuery.Daily(entries, from, to, options);
                cancellation.Token.ThrowIfCancellationRequested();
                UsageBucket[] buckets;
                string[] names;
                if (isProjectSeries)
                {
                    var (selector, projNames) = BuildProjectSeries(projectGroups, options);
                    buckets = UsageTimeline.Build(daily, entries, hours, options, byModel: true, seriesKeySelector: selector);
                    names = projNames;
                }
                else
                {
                    buckets = UsageTimeline.Build(daily, entries, hours, options, style != ModelChartStyle.Single);
                    names = style == ModelChartStyle.Single ? [] : ModelOrder.Names(entries, options.SplitModelByEffort).ToArray();
                }
                cancellation.Token.ThrowIfCancellationRequested();
                return (Entries: entries, Days: daily, Buckets: buckets, Names: names);
            }, cancellation.Token);
            await RunOnUiAsync(() =>
            {
                if (IsDisposed || cancellation.IsCancellationRequested || revision != trendRevision) return;
                long commitStarted = Stopwatch.GetTimestamp();
                // Capture the currently visible frame only when the latest target is ready.
                // Starting this in Click would fade the old frame before the worker completes.
                bool sceneChange = sceneChangeRequested; sceneChangeRequested = false;
                if (sceneChange) trend.BeginSceneChange();
                trend.HasActiveFilter = HasActiveFilter;
                trend.ProjectSeries = isProjectSeries;
                trend.Scope = caption; trend.SetFolding(foldIdle.Checked, expandedGaps);
                trend.SetPreparedDays(result.Days, result.Entries, options, style, hours, result.Buckets, result.Names);
                if (sceneChange) trend.CommitSceneChange();
                LastTrendCommitMilliseconds = Stopwatch.GetElapsedTime(commitStarted).TotalMilliseconds;
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { await RunOnUiAsync(() => { if (!IsDisposed && revision == trendRevision) { statusDetail = "图表查询未完成：" + ex.Message; UpdateDetailsState(); } }); }
        finally { if (ReferenceEquals(trendCancellation, cancellation)) trendCancellation = null; cancellation.Dispose(); }
    }
    private void RenderSessions()
    {
        string? selectedId = (sessionGrid.CurrentRow?.Tag as SessionUsage)?.Id;
        var projectLookup = settings.CreateProjectLookup();
        var agThreads = new HashSet<string>(StringComparer.Ordinal);
        for (int idx = 0; idx < all.Length; idx++)
            if (all[idx].IsAntigravity) agThreads.Add(all[idx].ThreadId);
        int restoreRowIndex = -1;
        bool wasRendering = rendering;
        rendering = true;
        try
        {
            using (var rows = new DashboardGridRows(sessionGrid))
            {
                int hiddenBelow = int.MaxValue;
                int visibleCount = 0;
                foreach (var row in tree)
                {
                    if (row.Depth > hiddenBelow) continue;
                    hiddenBelow = int.MaxValue;
                    visibleCount++;
                    string prefix = new(' ', Math.Min(row.Depth, 20) * 3);
                    bool isAg = agThreads.Contains(row.Id);
                    string title = (isAg ? "[AG] " : "") + (titles.GetValueOrDefault(row.Id) ?? row.Id);
                    if (title.Length > 48) title = title[..48] + "…";
                    string name = prefix + (row.HasChildren ? collapsed.Contains(row.Id) ? "+ " : "− " : "  ") + title;
                    int i = rows.Add(name, row.ContextOnly ? "父会话（定位）" : row.Agent == "实时补采" ? "未识别" : row.Agent, row.Own.Total, row.Subtree.Total,
                        row.Own.Requests, "", "", projectLookup.Name(row.Project), string.Join(" / ", row.Models), row.Id, "", "");
                    DashboardStyle.SetCost(rows[i].Cells[5], row.OwnCost); DashboardStyle.SetCost(rows[i].Cells[6], row.SubtreeCost);
                    DashboardStyle.SetCache(rows[i].Cells[10], row.Own); DashboardStyle.SetCache(rows[i].Cells[11], row.Subtree);
                    rows[i].Tag = row;
                    rows[i].Cells[0].ToolTipText = (isAg ? "[Antigravity] " : "[Codex] ") + (titles.GetValueOrDefault(row.Id) ?? row.Id);
                    if (row.ContextOnly) rows[i].DefaultCellStyle.ForeColor = DashboardStyle.Muted;
                    if (selectedId is not null && row.Id == selectedId) restoreRowIndex = i;
                    if (collapsed.Contains(row.Id)) hiddenBelow = row.Depth;
                }
                sessionCountLabel.Text = tree.Length == visibleCount ? $"共 {tree.Length:N0} 个会话" : $"显示 {visibleCount:N0} / 共 {tree.Length:N0} 个会话";
            }
            if (restoreRowIndex >= 0 && restoreRowIndex < sessionGrid.Rows.Count)
            {
                sessionGrid.ClearSelection();
                sessionGrid.CurrentCell = sessionGrid.Rows[restoreRowIndex].Cells[0];
                sessionGrid.Rows[restoreRowIndex].Selected = true;
            }
        }
        finally { rendering = wasRendering; }
        string? afterId = (sessionGrid.CurrentRow?.Tag as SessionUsage)?.Id;
        if (!rendering && selectedId != afterId && tabs.SelectedIndex == 3) UpdateTrend();
    }
    private void OpenRequests()
    {
        if (sessionGrid.CurrentRow?.Tag is not SessionUsage row) return;
        using var dialog = new RequestDetailsDialog(titles.GetValueOrDefault(row.Id) ?? row.Id, selected.Where(e => e.ThreadId == row.Id).ToArray(), settings); dialog.ShowDialog(this);
    }
    private void Export(bool details)
    {
        if (appliedQueryRevision != queryRevision || appliedOptions is null || projection is null)
        { MessageBox.Show(this, "当前筛选尚未完成，请在结果更新后导出。"); return; }
        var result = projection;
        var options = appliedOptions;
        using var dialog = new SaveFileDialog { Filter = "CSV 文件|*.csv", FileName = $"codex-{(details ? "requests" : "daily")}-{ShanghaiToday():yyyy-MM-dd}.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true));
            if (details) UsageCsv.Details(writer, result.Selected, options);
            else UsageCsv.Daily(writer, result.Days);
            statusDetail = "已导出：" + dialog.FileName;
            toast.ShowMessage(details ? "已导出请求明细 CSV" : "已导出每日汇总 CSV");
        }
        catch (IOException ex) { MessageBox.Show(this, ex.Message, "导出未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private async Task CheckUpdatesInBackgroundAsync()
    {
        if (!settings.AutoCheckUpdates || capturePath is not null) return;
        long nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (settings.LastUpdateCheckUtcMs > 0
            && nowMs - settings.LastUpdateCheckUtcMs < (long)AppUpdater.AutoCheckInterval.TotalMilliseconds)
            return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), stop.Token);
            var result = await AppUpdater.CheckForUpdateAsync(stop.Token);
            if (IsDisposed || stop.IsCancellationRequested || result.ErrorMessage is not null) return;
            await RunOnUiAsync(() =>
            {
                if (IsDisposed) return;
                settings.LastUpdateCheckUtcMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
                try { settings.Save(dataDirectory); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (!result.UpdateAvailable || result.LatestRelease is not { } latest) return;
                if (string.Equals(settings.SkippedUpdateVersion, latest.Version.ToString(3), StringComparison.OrdinalIgnoreCase)) return;
                pendingUpdateResult = result;
                versionLabel.Text = $"v{ProductVersionLabel} · 有新版";
                versionLabel.ForeColor = DashboardStyle.Accent;
                contextTip.SetToolTip(versionLabel, $"发现新版本 v{latest.Version.ToString(3)}，点击查看更新详情。");
                if (Visible && Enabled && WindowState != FormWindowState.Minimized)
                    OpenUpdateDialog(result);
            });
        }
        catch (OperationCanceledException) { }
    }

    private void OpenUpdateDialog(UpdateCheckResult? initialResult)
    {
        if (IsDisposed) return;
        Action? postCloseAction = null;
        using var dialog = new UpdateDialog(settings, dataDirectory, initialResult, applyStaged: staged =>
        {
            string? processPath = Environment.ProcessPath;
            if (ReleaseHandoff.TryLocateFormalReleaseContext(processPath, dataDirectory, out string rootDir, out string manifestPath, out _))
            {
                string newExe = AppUpdater.ApplyFormalSideBySideUpdate(staged, rootDir, manifestPath);
                var candidate = new ReleaseCandidate(staged.TargetVersion, newExe, rootDir);
                postCloseAction = () =>
                {
                    if (DirectHandoffRequested?.Invoke(candidate) != true)
                        (ApplicationExitRequested ?? Close).Invoke();
                };
                return;
            }

            string installDir = Path.GetDirectoryName(processPath)
                ?? throw new InvalidOperationException("无法确定程序安装目录。");
            string state = ReleaseHandoff.CaptureWindowState(this);
            string[] rawArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
            string[] relaunchArgs = ReleaseHandoff.BuildHandoffArguments(rawArgs, Environment.ProcessId, state);
            string scriptPath = AppUpdater.PreparePortableUpdateScript(staged, installDir, Environment.ProcessId, relaunchArgs);
            AppUpdater.LaunchPortableUpdater(scriptPath);
            postCloseAction = () => (ApplicationExitRequested ?? Close).Invoke();
        });
        dialog.ShowDialog(this);
        if (dialog.SkippedCurrentRelease)
        {
            pendingUpdateResult = null;
            versionLabel.Text = $"v{ProductVersionLabel}";
            versionLabel.ForeColor = DashboardStyle.Subtle;
            contextTip.SetToolTip(versionLabel, "");
        }
        if (dialog.UpdateApplied && postCloseAction is not null && !IsDisposed)
            BeginInvoke(postCloseAction);
    }
}
