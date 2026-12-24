using System.Drawing.Drawing2D;
using System.Globalization;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class SubscriptionDialog : ThemedForm
{
    private sealed record CycleOption(string Label, int CycleMonths, int? CycleDays, bool Recurring);

    private static readonly CycleOption[] CycleOptions =
    [
        new("每月循环", 1, null, true),
        new("每季循环 (3个月)", 3, null, true),
        new("每年循环 (12个月)", 12, null, true),
        new("每 30 天循环", 1, 30, true),
        new("单次 1 个月", 1, null, false),
        new("单次 3 个月", 3, null, false),
        new("单次 1 年 (12个月)", 12, null, false),
        new("单次 30 天", 1, 30, false),
        new("单次 365 天", 1, 365, false)
    ];

    private static readonly string[] ProrationKeys = ["Custom", "TimedDifference", "Difference", "FullTarget", "StandaloneProrated"];
    private static readonly string[] ProrationLabels =
    [
        "原费 + 收据补款",
        "按时段补差（估算）",
        "原费 + 按日差价",
        "原费 + 按日新价",
        "仅升级段按日计价"
    ];

    private readonly SubscriptionTracker.DailyUsageIndex usageByDay;
    private readonly HistorySettings settings;
    private readonly DateOnly today;
    private readonly Dictionary<string, decimal> sessionFxRates = new(StringComparer.OrdinalIgnoreCase);

    // Top bar
    private readonly ChoiceSegments providerTabs = new() { AccessibleName = "订阅平台分组" };
    private readonly ComboBox planPicker = new SearchableComboBox { Width = 320, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "已保存的会员方案" };

    // Hero card
    private readonly SubscriptionHeroCard heroCard = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 10) };

    // Workspace island header
    private readonly ChoiceSegments viewTabs = new() { AccessibleName = "会员视图切换" };
    private readonly Label cyclesSummaryLabel = new() { AutoSize = true, ForeColor = DashboardStyle.Muted, Font = Presentation.TextFont(8.5f), Anchor = AnchorStyles.Right, Margin = new Padding(0, 8, 2, 0) };
    private readonly Button presetButton = DashboardStyle.Button("套用预设 ▾");
    private readonly ContextMenuStrip presetMenu = new();

    // Cycles tab
    private readonly DataGridView cycleGrid;

    // Editor tab
    private readonly Panel editorContainer = new() { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Visible = false };
    private readonly Panel editorHost = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = DashboardStyle.Surface };
    private readonly TextBox nameBox = new() { Width = 180, AccessibleName = "会员名称" };
    private readonly ComboBox scopePicker = new SearchableComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "统计工具范围" };
    private readonly ComboBox cyclePicker = new SearchableComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "计费周期" };
    private readonly DateTimePicker startPicker = new WheelSafeDateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", AccessibleName = "充值或周期起始日期" };

    // Currency & cost fields
    private readonly ComboBox currencyPicker = new SearchableComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "实付币种" };
    private readonly Label costCaptionLabel = new() { Text = "实付金额 (USD)", AutoSize = true, Font = Presentation.TextFont(8.5f), ForeColor = DashboardStyle.Muted, BackColor = DashboardStyle.Surface, Margin = new Padding(0, 0, 0, 5) };
    private readonly TextBox costBox = new() { Width = 120, AccessibleName = "会员费用美元" };
    private readonly Label fxCaptionLabel = new() { Text = "汇率 (1 USD = JPY)", AutoSize = true, Font = Presentation.TextFont(8.5f), ForeColor = DashboardStyle.Muted, BackColor = DashboardStyle.Surface, Margin = new Padding(0, 0, 0, 5) };
    private readonly TextBox fxRateBox = new() { Width = 100, AccessibleName = "参考汇率" };
    private readonly Control fxField;
    private readonly Control equivalentField;
    private readonly Label equivalentValueLabel = new() { AutoSize = true, Font = Presentation.BoldNumberFont(10.5f), ForeColor = DashboardStyle.Ink, BackColor = DashboardStyle.Surface, Margin = Padding.Empty };
    private readonly Label equivalentHintLabel = new() { AutoSize = true, Font = Presentation.TextFont(8f), ForeColor = DashboardStyle.Muted, BackColor = DashboardStyle.Surface, Margin = new Padding(0, 3, 0, 0) };

    // End date controls
    private readonly ModernCheckBox endDateCheck = new() { Text = "已停用 / 设结束日", AutoSize = true, AccessibleName = "设置订阅结束日期", Margin = new Padding(0, 6, 8, 2) };
    private readonly TextBox endDateBox = new() { Width = 116, PlaceholderText = "yyyy-MM-dd", AccessibleName = "订阅结束日期" };
    private readonly Control endDateField;
    private readonly Label endDateHint = new() { AutoSize = true, ForeColor = DashboardStyle.Muted, BackColor = DashboardStyle.Surface, Font = Presentation.TextFont(8f), Visible = false, Margin = new Padding(4, 10, 0, 0), Text = "最后有效日（含）；取消续费保留已付周期，提前终止不改写实付金额" };

    // Mid-cycle prorated upgrade controls
    private readonly ModernCheckBox upgradeCheck = new() { Text = "本周期内升级", AutoSize = true, AccessibleName = "启用周期内中途升级", Margin = new Padding(14, 6, 0, 2) };
    private readonly FlowLayoutPanel upgradeFieldsRow = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Visible = false, BackColor = DashboardStyle.Surface, Margin = new Padding(0, 4, 0, 2) };
    private readonly TextBox upgradeDateBox = new() { Width = 126, PlaceholderText = "yyyy-MM-dd", AccessibleName = "升级生效日期" };
    private readonly TextBox upgradeNameBox = new() { Width = 140, AccessibleName = "升级后套餐名称" };
    private readonly TextBox upgradeMonthlyBox = new() { Width = 88, AccessibleName = "升级目标月价美元" };
    private readonly SearchableComboBox prorationPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "升级折算方式", AccessibleDescription = "已有收据时填写本次补款。按时段估算使用新旧周期价各自的单位时间差；按日估算的剩余天数包含升级当天。" };
    private readonly TextBox customPaidBox = new() { Width = 82, AccessibleName = "手动补付美元" };
    private readonly Control customPaidField;
    private readonly TextBox cycleStartTimeBox = new() { Width = 100, PlaceholderText = "HH:mm:ss", AccessibleName = "周期起始时刻（北京时间）" };
    private readonly TextBox upgradeTimeBox = new() { Width = 100, PlaceholderText = "HH:mm:ss", AccessibleName = "升级时刻（北京时间）" };
    private readonly FlowLayoutPanel timedRow = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Visible = false, BackColor = DashboardStyle.Surface, Margin = new Padding(0, 2, 0, 2) };
    private readonly ModernCheckBox upgradeFollowCheck = new() { Text = "下周期按新价续费", AutoSize = true, Checked = true, AccessibleName = "下周期按升级后套餐续费", Margin = new Padding(4, 26, 0, 0) };
    private readonly Label upgradeSummaryLabel = new() { AutoSize = true, ForeColor = DashboardStyle.Muted, BackColor = DashboardStyle.Surface, Font = Presentation.TextFont(8.5f), Visible = false, Margin = new Padding(0, 4, 0, 2) };

    private readonly Label errorLabel = new() { AutoSize = true, ForeColor = DashboardStyle.Danger, BackColor = DashboardStyle.Surface, Visible = false, Margin = new Padding(0, 6, 0, 2) };
    private readonly Button deleteButton = DashboardStyle.GhostButton("删除方案");
    private readonly Button saveButton = DashboardStyle.Button("保存方案", true);
    private readonly Button jumpButton = DashboardStyle.Button("在主看板查看此周期");
    private readonly TableLayoutPanel root;
    private readonly FlowLayoutPanel optionsRow;
    private List<SubscriptionPlan> visiblePlans = [];
    private string? editingId;
    private bool binding;
    private SubscriptionCycleEvaluation? previewEvaluation;

    internal bool Changed { get; private set; }
    internal (DateOnly Start, DateOnly End, string ToolScope, bool IsActiveCurrent)? JumpRequest { get; private set; }

    public SubscriptionDialog(UsageEntry[] entries, HistorySettings settings, DateOnly today, string? initialToolScope = null)
    {
        usageByDay = new(entries, settings);
        this.settings = settings;
        this.today = today;

        Text = "会员周期 · Token 价值与回本倍数";
        Font = Presentation.TextFont();
        BackColor = DashboardStyle.Ground;
        ForeColor = DashboardStyle.Ink;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(990, 760);
        MinimumSize = new Size(880, 640);
        AutoScaleMode = AutoScaleMode.Dpi;

        providerTabs.Items.AddRange(["全部方案", "GPT / Codex", "Google / Antigravity", "WorkBuddy"]);
        providerTabs.SelectedIndex = initialToolScope switch
        {
            "Codex" => 1,
            "Antigravity" => 2,
            "WorkBuddy" => 3,
            _ => 0
        };

        scopePicker.Items.AddRange(["仅 Codex", "仅 Antigravity", "仅 WorkBuddy", "全部工具"]);
        scopePicker.SelectedIndex = initialToolScope switch
        {
            "Antigravity" => 1,
            "WorkBuddy" => 2,
            _ => 0
        };

        foreach (var opt in CycleOptions) cyclePicker.Items.Add(opt.Label);
        cyclePicker.SelectedIndex = 0;

        foreach (var cur in SubscriptionCurrency.Supported) currencyPicker.Items.Add(cur.DisplayName);
        currencyPicker.SelectedIndex = 0;

        prorationPicker.Items.AddRange(ProrationLabels);
        prorationPicker.Width = prorationPicker.FittedCaptionWidth();
        prorationPicker.SelectedIndex = 0;

        viewTabs.Items.AddRange(["历期回本明细", "方案配置"]);
        viewTabs.SelectedIndex = 0;
        viewTabs.Margin = Padding.Empty;

        presetButton.AccessibleName = "套用预设方案";
        presetButton.MinimumSize = new Size(0, 30);
        presetButton.Height = 30;
        presetButton.Padding = new Padding(12, 2, 12, 2);
        presetButton.Margin = Padding.Empty;
        presetButton.Visible = false;
        presetButton.Click += (_, _) => ShowPresetMenu();
        BuildPresetMenu();

        float dpiScale = DeviceDpi / 96f;
        int S(int px) => (int)Math.Ceiling(px * dpiScale);

        root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(S(20), S(16), S(20), S(14)), ColumnCount = 1, RowCount = 4 };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, S(42)));  // Row 0: clean top header
        root.RowStyles.Add(new(SizeType.Absolute, S(160))); // Row 1: hero ROI island
        root.RowStyles.Add(new(SizeType.Percent, 100));     // Row 2: workspace island (cycles / editor)
        root.RowStyles.Add(new(SizeType.Absolute, S(46)));  // Row 3: footer

        // Row 0: Minimal top bar (left: provider segments, right: saved plan picker + New)
        var topBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        topBar.ColumnStyles.Add(new(SizeType.AutoSize));
        topBar.ColumnStyles.Add(new(SizeType.Percent, 100));
        topBar.RowStyles.Add(new(SizeType.Percent, 100));
        providerTabs.Margin = new Padding(0, 2, 12, 0);
        topBar.Controls.Add(providerTabs, 0, 0);

        var topRight = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var newBtn = DashboardStyle.Button("新建方案");
        newBtn.Margin = new Padding(8, 2, 0, 0);
        newBtn.Click += (_, _) => StartNewDraft();
        planPicker.Margin = new Padding(0, 2, 0, 0);
        topRight.Controls.AddRange([newBtn, planPicker]);
        topBar.Controls.Add(topRight, 1, 0);
        root.Controls.Add(topBar, 0, 0);

        // Row 1: Hero ROI Island
        root.Controls.Add(heroCard, 0, 1);

        // Row 2: Unified Workspace Island (Cycles | Editor)
        var workspaceIsland = new WarmIsland();
        var workspaceLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = DashboardStyle.Surface,
            Margin = Padding.Empty,
            Padding = new Padding(0, S(2), 0, S(2))
        };
        workspaceLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        workspaceLayout.RowStyles.Add(new(SizeType.Absolute, S(40))); // header strip
        workspaceLayout.RowStyles.Add(new(SizeType.Absolute, S(12))); // hairline divider
        workspaceLayout.RowStyles.Add(new(SizeType.Percent, 100));    // swappable body

        var islandHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = DashboardStyle.Surface,
            Margin = Padding.Empty
        };
        islandHeader.ColumnStyles.Add(new(SizeType.AutoSize));
        islandHeader.ColumnStyles.Add(new(SizeType.Percent, 100));
        islandHeader.RowStyles.Add(new(SizeType.Percent, 100));
        islandHeader.Controls.Add(viewTabs, 0, 0);

        var headerRight = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = DashboardStyle.Surface,
            Margin = Padding.Empty,
            Padding = new Padding(0, 3, 0, 0)
        };
        headerRight.Controls.AddRange([presetButton, cyclesSummaryLabel]);
        islandHeader.Controls.Add(headerRight, 1, 0);
        workspaceLayout.Controls.Add(islandHeader, 0, 0);

        var dividerHost = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Margin = Padding.Empty, Padding = new Padding(0, S(5), 0, S(6)) };
        dividerHost.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = DashboardStyle.Line });
        workspaceLayout.Controls.Add(dividerHost, 0, 1);

        // Swappable Body Container
        var bodyHost = new Panel { Dock = DockStyle.Fill, BackColor = DashboardStyle.Surface, Margin = Padding.Empty };

        // Tab 0: Historical Cycles Grid
        cycleGrid = DashboardStyle.Grid(
            ("计费周期（北京时间）", 190, false),
            ("状态", 160, false),
            ("计入 Token", 112, true),
            ("API 等值 · USD", 122, true),
            ("会员费 · USD", 110, true),
            ("回本倍数", 90, true),
            ("净价值", 108, true));
        cycleGrid.AccessibleName = "各计费周期回本明细";
        cycleGrid.AccessibleDescription = "选中行预览该账期，双击或使用下方按钮在主看板查看。";
        cycleGrid.Columns[2].ToolTipText = "本期纳入回本计算的用量，已剔除有 API Key 证据的请求。渠道未知的历史记录继续计入。";
        cycleGrid.Columns[3].ToolTipText = "按基础 API 单价折算本期已计价的用量。";
        cycleGrid.MinimumSize = new Size(0, S(130));
        foreach (DataGridViewColumn col in cycleGrid.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
        cycleGrid.Columns[0].AutoSizeMode = cycleGrid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        DashboardStyle.ConfigureDashboardColumns(cycleGrid, [],
            (196, 160), (156, 108), (92, 68), (106, 76), (96, 74), (78, 60), (98, 74));
        cycleGrid.SelectionChanged += (_, _) =>
        {
            if (cycleGrid.CurrentRow?.Tag is SubscriptionCycleEvaluation ev)
            {
                previewEvaluation = ev;
                heroCard.Evaluation = ev;
            }
        };
        cycleGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && cycleGrid.Rows[e.RowIndex].Tag is SubscriptionCycleEvaluation ev)
                RequestJump(ev);
        };

        // Tab 1: Structured Plan Editor inside WarmIsland (scrollable fields + pinned bottom Save/Delete bar)
        var editorContent = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = DashboardStyle.Surface,
            Padding = new Padding(S(2), S(2), S(2), S(4)),
            Margin = Padding.Empty
        };
        editorContent.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) editorContent.RowStyles.Add(new(SizeType.AutoSize));

        Control GridField(Label caption, Control input, Padding margin)
        {
            int controlH = Math.Max(S(32), scopePicker.PreferredSize.Height);
            int captionH = TextRenderer.MeasureText(caption.Text, caption.Font).Height + S(4);
            var box = new Panel
            {
                Dock = DockStyle.Top,
                Height = captionH + controlH,
                BackColor = DashboardStyle.Surface,
                Margin = margin
            };
            caption.Location = Point.Empty;
            caption.Margin = Padding.Empty;
            box.Controls.Add(caption);
            if (input is TextBox tb)
            {
                var frame = new SurfaceTextFrame(tb)
                {
                    Location = new Point(0, captionH),
                    Height = controlH,
                    Width = box.Width,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Margin = Padding.Empty
                };
                box.Controls.Add(frame);
            }
            else if (input is DateTimePicker dtp)
            {
                int yOff = Math.Max(0, (controlH - dtp.PreferredHeight) / 2);
                dtp.Location = new Point(0, captionH + yOff);
                dtp.Width = box.Width;
                dtp.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                dtp.Margin = Padding.Empty;
                box.Controls.Add(dtp);
            }
            else
            {
                input.Location = new Point(0, captionH);
                input.Height = controlH;
                input.Width = box.Width;
                input.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                input.Margin = Padding.Empty;
                box.Controls.Add(input);
            }
            return box;
        }

        Label FieldCaption(string text) => new()
        {
            Text = text,
            AutoSize = true,
            Font = Presentation.TextFont(8.5f),
            ForeColor = DashboardStyle.Muted,
            BackColor = DashboardStyle.Surface,
            Margin = Padding.Empty
        };

        int fieldRowH = Math.Max(S(32), scopePicker.PreferredSize.Height) + TextRenderer.MeasureText("方案名称", Presentation.TextFont(8.5f)).Height + S(6);

        // Row 0: Basic identity & cycle (4 cleanly aligned proportional columns)
        var basicGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = fieldRowH,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = DashboardStyle.Surface,
            Margin = new Padding(0, S(2), 0, S(12))
        };
        basicGrid.ColumnStyles.Add(new(SizeType.Percent, 32f));
        basicGrid.ColumnStyles.Add(new(SizeType.Percent, 21f));
        basicGrid.ColumnStyles.Add(new(SizeType.Percent, 27f));
        basicGrid.ColumnStyles.Add(new(SizeType.Percent, 20f));
        basicGrid.RowStyles.Add(new(SizeType.Percent, 100));
        basicGrid.Controls.Add(GridField(FieldCaption("方案名称"), nameBox, new Padding(0, 0, S(12), 0)), 0, 0);
        basicGrid.Controls.Add(GridField(FieldCaption("统计范围"), scopePicker, new Padding(0, 0, S(12), 0)), 1, 0);
        basicGrid.Controls.Add(GridField(FieldCaption("计费周期"), cyclePicker, new Padding(0, 0, S(12), 0)), 2, 0);
        basicGrid.Controls.Add(GridField(FieldCaption("周期起始日"), startPicker, Padding.Empty), 3, 0);
        editorContent.Controls.Add(basicGrid, 0, 0);

        // Row 1: Payment & Currency (4 aligned columns; FX & equivalent appear cleanly as needed)
        var costGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = fieldRowH,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = DashboardStyle.Surface,
            Margin = Padding.Empty
        };
        costGrid.ColumnStyles.Add(new(SizeType.Percent, 21f));
        costGrid.ColumnStyles.Add(new(SizeType.Percent, 21f));
        costGrid.ColumnStyles.Add(new(SizeType.Percent, 22f));
        costGrid.ColumnStyles.Add(new(SizeType.Percent, 36f));
        costGrid.RowStyles.Add(new(SizeType.Percent, 100));

        fxField = GridField(fxCaptionLabel, fxRateBox, new Padding(0, 0, S(12), 0));
        fxField.Visible = false;

        int eqCapH = TextRenderer.MeasureText("折算参考", Presentation.TextFont(8.5f)).Height + S(4);
        var eqBox = new Panel
        {
            Dock = DockStyle.Top,
            Height = fieldRowH,
            BackColor = DashboardStyle.Surface,
            Margin = new Padding(S(4), 0, 0, 0)
        };
        var eqCaption = FieldCaption("折算参考");
        eqCaption.Location = Point.Empty;
        equivalentValueLabel.Location = new Point(0, eqCapH);
        equivalentHintLabel.Location = new Point(0, eqCapH + TextRenderer.MeasureText("$96.67", equivalentValueLabel.Font).Height + S(2));
        eqBox.Controls.AddRange([eqCaption, equivalentValueLabel, equivalentHintLabel]);
        equivalentField = eqBox;
        equivalentField.Visible = false;

        costGrid.Controls.Add(GridField(FieldCaption("实付币种"), currencyPicker, new Padding(0, 0, S(12), 0)), 0, 0);
        costGrid.Controls.Add(GridField(costCaptionLabel, costBox, new Padding(0, 0, S(12), 0)), 1, 0);
        costGrid.Controls.Add(fxField, 2, 0);
        costGrid.Controls.Add(equivalentField, 3, 0);
        editorContent.Controls.Add(costGrid, 0, 1);

        // Row 2: Subtle hairline divider before advanced options
        var advDivider = new Panel
        {
            Dock = DockStyle.Top,
            Height = 1,
            BackColor = DashboardStyle.Line,
            Margin = new Padding(0, S(10), 0, S(4))
        };
        editorContent.Controls.Add(advDivider, 0, 2);

        // Row 3: End date & mid-cycle upgrade (compact, expands cleanly inside editor)
        var advancedStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = DashboardStyle.Surface,
            Margin = Padding.Empty
        };

        Control LabeledCompact(string caption, Control input)
        {
            var box = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = DashboardStyle.Surface,
                Margin = new Padding(0, 0, 10, 4)
            };
            box.Controls.Add(new Label { Text = caption, AutoSize = true, Font = Presentation.TextFont(8.5f), ForeColor = DashboardStyle.Muted, BackColor = DashboardStyle.Surface, Margin = new Padding(0, 0, 0, 4) });
            input.Margin = Padding.Empty;
            box.Controls.Add(input is TextBox tb ? new SurfaceTextFrame(tb) : input);
            return box;
        }

        optionsRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = DashboardStyle.Surface,
            Margin = Padding.Empty
        };
        endDateField = new SurfaceTextFrame(endDateBox) { Height = 30, Margin = new Padding(0, 2, 4, 0), Visible = false };
        optionsRow.Controls.AddRange([endDateCheck, endDateField, upgradeCheck, endDateHint]);

        customPaidField = LabeledCompact("收据补款 (USD)", customPaidBox);
        customPaidField.Visible = false;
        upgradeFieldsRow.Controls.AddRange([
            LabeledCompact("升级生效日", upgradeDateBox),
            LabeledCompact("升级后套餐", upgradeNameBox),
            LabeledCompact("新周期价 (USD)", upgradeMonthlyBox),
            LabeledCompact("折算方式", prorationPicker),
            customPaidField,
            upgradeFollowCheck
        ]);
        Label TimeCaption(string text) => new() { Text = text, AutoSize = true, ForeColor = DashboardStyle.Muted, BackColor = DashboardStyle.Surface, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) };
        timedRow.Controls.AddRange([
            TimeCaption("北京时间"),
            TimeCaption("周期起始时刻"), new SurfaceTextFrame(cycleStartTimeBox) { Margin = new Padding(0, 0, 14, 4) },
            TimeCaption("升级时刻"), new SurfaceTextFrame(upgradeTimeBox) { Margin = new Padding(0, 0, 12, 4) },
            TimeCaption("新旧价格各按其账期长度折算，实付以收据为准。")
        ]);
        advancedStack.Controls.AddRange([optionsRow, upgradeFieldsRow, timedRow, upgradeSummaryLabel, errorLabel]);
        editorContent.Controls.Add(advancedStack, 0, 3);

        // Pinned Card Footer Actions (always visible at bottom of editor card: left Delete, right Save)
        var cardFooter = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = S(46),
            ColumnCount = 2,
            RowCount = 1,
            BackColor = DashboardStyle.Surface,
            Padding = new Padding(S(2), S(8), S(2), 0),
            Margin = Padding.Empty
        };
        cardFooter.ColumnStyles.Add(new(SizeType.Percent, 50f));
        cardFooter.ColumnStyles.Add(new(SizeType.Percent, 50f));
        cardFooter.RowStyles.Add(new(SizeType.Percent, 100));
        deleteButton.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        deleteButton.Margin = Padding.Empty;
        deleteButton.Click += (_, _) => DeleteCurrent();
        saveButton.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        saveButton.Margin = Padding.Empty;
        saveButton.Click += (_, _) => SaveCurrent();
        cardFooter.Controls.Add(deleteButton, 0, 0);
        cardFooter.Controls.Add(saveButton, 1, 0);

        editorHost.Controls.Add(editorContent);
        editorContainer.Controls.Add(editorHost);
        editorContainer.Controls.Add(cardFooter);
        bodyHost.Controls.Add(cycleGrid);
        bodyHost.Controls.Add(editorContainer);
        workspaceLayout.Controls.Add(bodyHost, 0, 2);
        workspaceIsland.Controls.Add(workspaceLayout);
        root.Controls.Add(workspaceIsland, 0, 2);

        // Row 3: Dialog Footer
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0, 10, 0, 0),
            Margin = Padding.Empty
        };
        var closeBtn = DashboardStyle.Button("关闭");
        closeBtn.Margin = Padding.Empty;
        closeBtn.DialogResult = DialogResult.Cancel;
        jumpButton.Margin = new Padding(0, 0, 8, 0);
        jumpButton.Click += (_, _) => { if (previewEvaluation is not null) RequestJump(previewEvaluation); };
        footer.Controls.AddRange([closeBtn, jumpButton]);
        root.Controls.Add(footer, 0, 3);

        Controls.Add(root);
        AcceptButton = saveButton;
        CancelButton = closeBtn;

        void SyncLayoutMetrics()
        {
            int needed = heroCard.MeasureRequiredHeight();
            if (Math.Abs(root.RowStyles[1].Height - needed) > 1)
                root.RowStyles[1].Height = needed;
            int maxEditorW = Math.Max(400, editorHost.ClientSize.Width - S(16));
            optionsRow.MaximumSize = new Size(maxEditorW, 0);
            upgradeFieldsRow.MaximumSize = new Size(maxEditorW, 0);
            timedRow.MaximumSize = new Size(maxEditorW, 0);
            upgradeSummaryLabel.MaximumSize = new Size(maxEditorW, 0);
            errorLabel.MaximumSize = new Size(maxEditorW, 0);
        }
        Load += (_, _) => SyncLayoutMetrics();
        SizeChanged += (_, _) => SyncLayoutMetrics();
        DpiChanged += (_, _) => SyncLayoutMetrics();

        // View switcher wiring
        viewTabs.SelectedIndexChanged += (_, _) => SyncViewMode();

        // Live preview wiring
        nameBox.TextChanged += (_, _) => UpdateLivePreview();
        costBox.TextChanged += (_, _) => UpdateLivePreview();
        fxRateBox.TextChanged += (_, _) =>
        {
            if (!binding && TryParsePositiveDecimal(fxRateBox.Text, out decimal rate))
                sessionFxRates[SelectedCurrencyOption.Code] = rate;
            UpdateLivePreview();
        };
        currencyPicker.SelectedIndexChanged += (_, _) =>
        {
            if (!binding) OnCurrencyChanged();
            UpdateLivePreview();
        };
        startPicker.ValueChanged += (_, _) => UpdateLivePreview();
        cyclePicker.SelectedIndexChanged += (_, _) => { UpdateEditorVisibility(); UpdateLivePreview(); };
        scopePicker.SelectedIndexChanged += (_, _) => UpdateLivePreview();
        endDateCheck.CheckedChanged += (_, _) =>
        {
            if (!binding && endDateCheck.Checked && string.IsNullOrWhiteSpace(endDateBox.Text))
            {
                var draftAnchor = startPicker.Value.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var cycle = SelectedCycleOption;
                var probe = new SubscriptionPlan("probe", "probe", 1m, draftAnchor, cycle.CycleMonths, cycle.CycleDays, cycle.Recurring, "Codex");
                var cur = SubscriptionTracker.CurrentCycle(probe, today);
                endDateBox.Text = cur.EndDay;
            }
            UpdateEditorVisibility();
            UpdateLivePreview();
        };
        endDateBox.TextChanged += (_, _) => UpdateLivePreview();
        upgradeCheck.CheckedChanged += (_, _) =>
        {
            if (!binding && upgradeCheck.Checked) EnsureUpgradeDefaults();
            UpdateEditorVisibility();
            UpdateLivePreview();
        };
        upgradeDateBox.TextChanged += (_, _) => UpdateLivePreview();
        upgradeNameBox.TextChanged += (_, _) => UpdateLivePreview();
        upgradeMonthlyBox.TextChanged += (_, _) => UpdateLivePreview();
        prorationPicker.SelectedIndexChanged += (_, _) => { UpdateEditorVisibility(); UpdateLivePreview(); };
        customPaidBox.TextChanged += (_, _) => UpdateLivePreview();
        cycleStartTimeBox.TextChanged += (_, _) => UpdateLivePreview();
        upgradeTimeBox.TextChanged += (_, _) => UpdateLivePreview();
        upgradeFollowCheck.CheckedChanged += (_, _) => UpdateLivePreview();

        providerTabs.SelectedIndexChanged += (_, _) =>
        {
            if (binding) return;
            BindPlanPicker();
            SelectInitialPlanForCurrentTab();
        };
        planPicker.SelectedIndexChanged += (_, _) =>
        {
            if (binding || planPicker.SelectedIndex < 0 || planPicker.SelectedIndex >= visiblePlans.Count) return;
            var picked = visiblePlans[planPicker.SelectedIndex];
            SubscriptionTracker.SetActivePlan(settings, picked);
            Changed = true;
            LoadPlanIntoEditor(picked);
        };

        BindPlanPicker();
        SelectInitialPlanForCurrentTab();
    }

    private CycleOption SelectedCycleOption =>
        CycleOptions[Math.Clamp(cyclePicker.SelectedIndex, 0, CycleOptions.Length - 1)];

    private SubscriptionCurrencyOption SelectedCurrencyOption =>
        SubscriptionCurrency.Supported[Math.Clamp(currencyPicker.SelectedIndex, 0, SubscriptionCurrency.Supported.Length - 1)];

    private string? CurrentTabScopeFilter => providerTabs.SelectedIndex switch
    {
        1 => "Codex",
        2 => "Antigravity",
        3 => "WorkBuddy",
        _ => null
    };

    private void SyncViewMode()
    {
        bool showEditor = viewTabs.SelectedIndex == 1;
        cycleGrid.Visible = !showEditor;
        editorContainer.Visible = showEditor;
        cyclesSummaryLabel.Visible = !showEditor;
        presetButton.Visible = showEditor;
    }

    private void BuildPresetMenu()
    {
        presetMenu.Items.Clear();
        string? lastCategory = null;
        foreach (var preset in SubscriptionPresets.All)
        {
            if (lastCategory != preset.Category)
            {
                if (lastCategory is not null) presetMenu.Items.Add(new ToolStripSeparator());
                presetMenu.Items.Add(new ToolStripMenuItem(preset.Category) { Enabled = false });
                lastCategory = preset.Category;
            }
            var item = new ToolStripMenuItem($"{preset.MenuTitle}    {preset.DetailText}");
            item.Click += (_, _) => ApplyPreset(preset);
            presetMenu.Items.Add(item);
        }
    }

    private void ShowPresetMenu()
    {
        presetMenu.Show(presetButton, new Point(0, presetButton.Height + 2));
    }

    private void OnCurrencyChanged()
    {
        var cur = SelectedCurrencyOption;
        if (!SubscriptionCurrency.IsUsd(cur.Code))
        {
            decimal rate = sessionFxRates.TryGetValue(cur.Code, out decimal saved) ? saved : cur.DefaultFxPerUsd;
            fxRateBox.Text = rate.ToString("0.####", CultureInfo.InvariantCulture);
        }
        UpdateEditorVisibility();
    }

    private void SelectInitialPlanForCurrentTab()
    {
        string? filter = CurrentTabScopeFilter;
        var active = SubscriptionTracker.ActivePlan(settings, filter, asOf: today)
            ?? SubscriptionTracker.ActivePlan(settings, filter);
        if (active is not null)
        {
            LoadPlanIntoEditor(active);
            viewTabs.SelectedIndex = 0;
            SyncViewMode();
            return;
        }
        var defaultPreset = filter == "Antigravity"
            ? SubscriptionPresets.All.First(p => p.PlanName == "Google pro")
            : SubscriptionPresets.All.First(p => p.PlanName == "GPT plus");
        ApplyPreset(defaultPreset, showAppliedHint: false);
        viewTabs.SelectedIndex = 1;
        SyncViewMode();
    }

    private void EnsureUpgradeDefaults()
    {
        if (string.IsNullOrWhiteSpace(upgradeDateBox.Text))
            upgradeDateBox.Text = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool isAg = scopePicker.SelectedIndex == 1;
        if (string.IsNullOrWhiteSpace(upgradeNameBox.Text))
            upgradeNameBox.Text = isAg ? "Google ultra" : "GPT pro";
        if (string.IsNullOrWhiteSpace(upgradeMonthlyBox.Text))
            upgradeMonthlyBox.Text = isAg ? "249.99" : "100";
    }

    private void UpdateEditorVisibility()
    {
        var cur = SelectedCurrencyOption;
        bool nonUsd = !SubscriptionCurrency.IsUsd(cur.Code);
        costCaptionLabel.Text = $"实付金额 ({cur.Code})";
        fxCaptionLabel.Text = $"汇率 (1 USD = {cur.Code})";
        fxField.Visible = nonUsd;

        var cycle = SelectedCycleOption;
        bool multiMonth = cycle.CycleMonths >= 2 || (cycle.CycleDays is >= 60);
        equivalentField.Visible = nonUsd || multiMonth;

        bool endOn = endDateCheck.Checked;
        endDateField.Visible = endOn;
        endDateHint.Visible = endOn;

        bool upOn = upgradeCheck.Checked;
        upgradeFieldsRow.Visible = upOn;
        string? mode = upOn && prorationPicker.SelectedIndex >= 0 ? ProrationKeys[prorationPicker.SelectedIndex] : null;
        customPaidField.Visible = mode == "Custom";
        timedRow.Visible = mode == "TimedDifference";
        upgradeFollowCheck.Visible = upOn && cycle.Recurring;
        if (!upOn) upgradeSummaryLabel.Visible = false;

        deleteButton.Visible = editingId is not null;
    }

    private void SetStatusMessage(string text, Color? color = null)
    {
        if (color.HasValue) errorLabel.ForeColor = color.Value;
        errorLabel.Text = text;
        errorLabel.Visible = !string.IsNullOrEmpty(text);
    }

    private void BindPlanPicker()
    {
        binding = true;
        planPicker.Items.Clear();
        string? filter = CurrentTabScopeFilter;
        visiblePlans = filter is null
            ? [.. settings.Subscriptions]
            : settings.Subscriptions.Where(s => SubscriptionTracker.NormalizeScope(s.ToolScope) == filter).ToList();

        foreach (var p in visiblePlans)
        {
            string scopeTag = filter is null ? $" · {SubscriptionTracker.ToolScopeLabel(p.ToolScope)}" : "";
            string name = SubscriptionCycleEvaluation.DisplayPlanName(p.Name, p.ToolScope);
            string upTag = p.Upgrade is not null ? $" → {SubscriptionCycleEvaluation.DisplayPlanName(p.Upgrade.TargetName, p.ToolScope)}" : "";
            string costTag = SubscriptionCurrency.FormatOriginalPaid(p) is string orig
                ? orig
                : $"${p.CostUsd:0.##}";
            string endedTag = SubscriptionTracker.IsEndedOn(p, today)
                ? (SubscriptionTracker.TryGetEndDate(p, out _) ? " · 已停用" : " · 已到期")
                : !string.IsNullOrWhiteSpace(p.EndDate) ? $" · 止 {p.EndDate}" : "";
            planPicker.Items.Add($"{name}{upTag} ({costTag}){scopeTag}{endedTag}");
        }
        if (visiblePlans.Count == 0)
        {
            planPicker.Items.Add(filter is null ? "（尚未保存方案）" : $"（尚未保存 {SubscriptionTracker.ToolScopeLabel(filter)} 方案）");
            planPicker.SelectedIndex = 0;
            planPicker.Enabled = false;
            deleteButton.Enabled = false;
        }
        else
        {
            planPicker.Enabled = true;
            deleteButton.Enabled = true;
            int idx = editingId is not null ? visiblePlans.FindIndex(s => s.Id == editingId) : -1;
            if (idx < 0)
            {
                var active = SubscriptionTracker.ActivePlan(settings, filter, asOf: today)
                    ?? SubscriptionTracker.ActivePlan(settings, filter);
                idx = active is null ? 0 : visiblePlans.FindIndex(s => s.Id == active.Id);
            }
            planPicker.SelectedIndex = Math.Max(0, idx);
        }
        binding = false;
    }

    private static int FindCycleOptionIndex(SubscriptionPlan plan)
    {
        int months = Math.Max(1, plan.CycleMonths);
        for (int i = 0; i < CycleOptions.Length; i++)
        {
            var opt = CycleOptions[i];
            if (opt.Recurring == plan.Recurring && opt.CycleDays == plan.CycleDays && (plan.CycleDays is not null || opt.CycleMonths == months))
                return i;
        }
        return plan.Recurring ? 0 : 4;
    }

    private void LoadPlanIntoEditor(SubscriptionPlan plan)
    {
        binding = true;
        editingId = plan.Id;
        nameBox.Text = plan.Name;

        string currency = SubscriptionCurrency.Normalize(plan.PaidCurrency);
        int curIdx = Array.FindIndex(SubscriptionCurrency.Supported, c => c.Code == currency);
        currencyPicker.SelectedIndex = Math.Max(0, curIdx);
        if (!SubscriptionCurrency.IsUsd(currency) && plan.PaidAmount is > 0m)
        {
            costBox.Text = plan.PaidAmount.Value.ToString("0.##", CultureInfo.InvariantCulture);
            decimal rate = plan.FxPerUsd is > 0m ? plan.FxPerUsd.Value : SubscriptionCurrency.Get(currency).DefaultFxPerUsd;
            fxRateBox.Text = rate.ToString("0.####", CultureInfo.InvariantCulture);
            sessionFxRates[currency] = rate;
        }
        else
        {
            costBox.Text = plan.CostUsd.ToString("0.##", CultureInfo.InvariantCulture);
            fxRateBox.Text = "";
        }

        startPicker.Value = SubscriptionTracker.TryParseDate(plan.StartDate, out var d)
            ? d.ToDateTime(TimeOnly.MinValue)
            : today.ToDateTime(TimeOnly.MinValue);
        cyclePicker.SelectedIndex = FindCycleOptionIndex(plan);
        scopePicker.SelectedIndex = SubscriptionTracker.NormalizeScope(plan.ToolScope) switch
        {
            "Antigravity" => 1,
            "WorkBuddy" => 2,
            "All" => 3,
            _ => 0
        };

        if (SubscriptionTracker.TryGetEndDate(plan, out var parsedEnd))
        {
            endDateCheck.Checked = true;
            endDateBox.Text = parsedEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        else
        {
            endDateCheck.Checked = false;
            endDateBox.Text = "";
        }

        if (plan.Upgrade is { } up)
        {
            upgradeCheck.Checked = true;
            upgradeDateBox.Text = up.UpgradeDate;
            upgradeNameBox.Text = up.TargetName;
            upgradeMonthlyBox.Text = up.TargetMonthlyUsd.ToString("0.##", CultureInfo.InvariantCulture);
            int pIdx = Array.IndexOf(ProrationKeys, up.ProrationMode);
            prorationPicker.SelectedIndex = pIdx >= 0 ? pIdx : Array.IndexOf(ProrationKeys, "FullTarget");
            customPaidBox.Text = up.CustomPaidUsd?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
            cycleStartTimeBox.Text = up.CycleStartTime ?? "";
            upgradeTimeBox.Text = up.UpgradeTime ?? "";
            upgradeFollowCheck.Checked = up.ApplyToFollowingCycles;
        }
        else
        {
            upgradeCheck.Checked = false;
            upgradeDateBox.Text = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            upgradeNameBox.Text = "";
            upgradeMonthlyBox.Text = "";
            prorationPicker.SelectedIndex = 0;
            customPaidBox.Text = "";
            cycleStartTimeBox.Clear();
            upgradeTimeBox.Clear();
            upgradeFollowCheck.Checked = true;
        }

        SetStatusMessage("");
        UpdateEditorVisibility();
        binding = false;
        UpdateEquivalentReadout(plan);
        RefreshEvaluations(plan);
    }

    private void StartNewDraft()
    {
        bool isAg = CurrentTabScopeFilter == "Antigravity";
        binding = true;
        editingId = null;
        nameBox.Text = isAg ? "Google pro" : "GPT plus";
        currencyPicker.SelectedIndex = 0;
        costBox.Text = isAg ? "19.99" : "20";
        fxRateBox.Text = "";
        startPicker.Value = today.ToDateTime(TimeOnly.MinValue);
        cyclePicker.SelectedIndex = 0;
        scopePicker.SelectedIndex = isAg ? 1 : 0;
        endDateCheck.Checked = false;
        endDateBox.Text = "";
        upgradeCheck.Checked = false;
        upgradeDateBox.Text = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        upgradeNameBox.Text = "";
        upgradeMonthlyBox.Text = "";
        prorationPicker.SelectedIndex = 0;
        customPaidBox.Text = "";
        cycleStartTimeBox.Clear();
        upgradeTimeBox.Clear();
        upgradeFollowCheck.Checked = true;
        UpdateEditorVisibility();
        SetStatusMessage("可点右上角「套用预设 ▾」快速填入常见年付/月付方案，填好后点击「保存方案」。", DashboardStyle.Muted);
        binding = false;
        viewTabs.SelectedIndex = 1;
        SyncViewMode();
        UpdateLivePreview();
        nameBox.Focus();
        nameBox.SelectAll();
    }

    internal void ApplyPreset(SubscriptionPreset preset, bool showAppliedHint = true)
    {
        binding = true;
        // Switching providers starts a fresh draft so a preset never overwrites another provider's saved plan.
        if (editingId is not null)
        {
            var existing = settings.Subscriptions.FirstOrDefault(s => s.Id == editingId);
            if (existing is not null && SubscriptionTracker.NormalizeScope(existing.ToolScope) != SubscriptionTracker.NormalizeScope(preset.ToolScope))
                editingId = null;
        }
        nameBox.Text = preset.PlanName;
        string currency = SubscriptionCurrency.Normalize(preset.Currency);
        currencyPicker.SelectedIndex = Math.Max(0, Array.FindIndex(SubscriptionCurrency.Supported, c => c.Code == currency));
        costBox.Text = preset.PaidAmount.ToString("0.##", CultureInfo.InvariantCulture);
        if (!SubscriptionCurrency.IsUsd(currency))
        {
            decimal rate = preset.FxPerUsd ?? SubscriptionCurrency.Get(currency).DefaultFxPerUsd;
            fxRateBox.Text = rate.ToString("0.####", CultureInfo.InvariantCulture);
            sessionFxRates[currency] = rate;
        }
        else
        {
            fxRateBox.Text = "";
        }

        if (editingId is null && settings.Subscriptions.Count == 0)
            startPicker.Value = today.ToDateTime(TimeOnly.MinValue);

        var probe = new SubscriptionPlan("preset", preset.PlanName, preset.CostUsd, "2026-01-01",
            preset.CycleMonths, preset.CycleDays, preset.Recurring, preset.ToolScope);
        cyclePicker.SelectedIndex = FindCycleOptionIndex(probe);
        scopePicker.SelectedIndex = preset.ToolScope switch { "Antigravity" => 1, "WorkBuddy" => 2, "All" => 3, _ => 0 };
        endDateCheck.Checked = false;
        endDateBox.Text = "";
        upgradeCheck.Checked = false;
        UpdateEditorVisibility();
        SetStatusMessage(showAppliedHint
            ? $"已套用「{preset.MenuTitle}」，核对起始日{(SubscriptionCurrency.IsUsd(currency) ? "" : "与参考汇率")}后点击「保存方案」。"
            : "", DashboardStyle.Muted);
        binding = false;
        viewTabs.SelectedIndex = 1;
        SyncViewMode();
        UpdateLivePreview();
    }

    private static bool TryParsePositiveDecimal(string? text, out decimal value) =>
        decimal.TryParse(text?.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value) && value > 0m;

    private bool TryBuildDraft(out SubscriptionPlan? plan, out string error)
    {
        plan = null;
        string name = nameBox.Text.Trim();
        if (name.Length == 0) { error = "请填写方案名称（例如 Google pro 黑五年卡 或 GPT plus）。"; return false; }

        var cur = SelectedCurrencyOption;
        bool isUsd = SubscriptionCurrency.IsUsd(cur.Code);
        decimal costUsd;
        string? paidCurrency = null;
        decimal? paidAmount = null;
        decimal? fxPerUsd = null;

        if (isUsd)
        {
            if (!TryParsePositiveDecimal(costBox.Text, out decimal usd) || usd > 100_000m)
            {
                error = "请输入大于 0 且不超过 100,000 的美元金额（例如 20 或 199.99）。";
                return false;
            }
            costUsd = Math.Round(usd, 2, MidpointRounding.AwayFromZero);
        }
        else
        {
            if (!TryParsePositiveDecimal(costBox.Text, out decimal rawAmount) || rawAmount > 50_000_000m)
            {
                error = $"请输入大于 0 的 {cur.Code} 实付金额（例如 14500）。";
                return false;
            }
            if (!TryParsePositiveDecimal(fxRateBox.Text, out decimal rate) || rate > 100_000m)
            {
                error = $"请输入大于 0 的参考汇率（1 USD 等于多少 {cur.Code}，例如 {cur.DefaultFxPerUsd:0.##}）。";
                return false;
            }
            costUsd = SubscriptionCurrency.ConvertToUsd(cur.Code, rawAmount, rate);
            if (costUsd <= 0m || costUsd > 100_000m)
            {
                error = "按当前汇率折算后的美元金额超出有效范围，请检查金额与汇率。";
                return false;
            }
            paidCurrency = cur.Code;
            paidAmount = rawAmount;
            fxPerUsd = rate;
        }

        var cycle = SelectedCycleOption;
        string toolScope = scopePicker.SelectedIndex switch { 1 => "Antigravity", 2 => "WorkBuddy", 3 => "All", _ => "Codex" };
        string start = startPicker.Value.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var startDay = DateOnly.FromDateTime(startPicker.Value.Date);

        string? endDate = null;
        if (endDateCheck.Checked)
        {
            string endText = endDateBox.Text.Trim();
            if (!SubscriptionTracker.TryParseDate(endText, out var parsedEnd))
            {
                error = "结束日期请按 yyyy-MM-dd 格式填写（最后一个有效日，例如 2026-11-30）。";
                return false;
            }
            if (parsedEnd < startDay)
            {
                error = "结束日期不能早于起始日期。";
                return false;
            }
            endDate = parsedEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        SubscriptionUpgrade? upgrade = null;
        if (upgradeCheck.Checked)
        {
            string upDateText = upgradeDateBox.Text.Trim();
            if (!SubscriptionTracker.TryParseDate(upDateText, out var upgradeDay))
            {
                error = "升级生效日请按 yyyy-MM-dd 格式填写（例如 2026-11-30）。";
                return false;
            }
            string targetName = upgradeNameBox.Text.Trim();
            if (targetName.Length == 0)
            {
                error = "请填写升级后套餐名称（例如 GPT pro）。";
                return false;
            }
            string mode = ProrationKeys[Math.Clamp(prorationPicker.SelectedIndex, 0, ProrationKeys.Length - 1)];
            decimal targetMonthly = 0m;
            decimal? customPaid = null;
            if (mode == "Custom")
            {
                if (!decimal.TryParse(customPaidBox.Text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal paid)
                    || paid < 0m || paid > 100_000m)
                {
                    error = string.IsNullOrWhiteSpace(customPaidBox.Text)
                        ? "填写收据上的本次升级补款，或选择估算方式。"
                        : "请输入 0 到 100,000 的实际补付金额（USD）。";
                    return false;
                }
                customPaid = paid;
            }
            bool renewAtNewPrice = cycle.Recurring && upgradeFollowCheck.Checked;
            if (mode != "Custom" || renewAtNewPrice || upgradeMonthlyBox.Text.Trim().Length > 0)
            {
                if (!decimal.TryParse(upgradeMonthlyBox.Text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out targetMonthly)
                    || targetMonthly <= 0m || targetMonthly > 100_000m)
                {
                    error = mode == "Custom" && renewAtNewPrice ? "按新价续费需要填写下周期的价格（USD）。" : "请输入大于 0 且不超过 100,000 的升级价格（USD）。";
                    return false;
                }
            }
            string? cycleStartTime = null, upgradeTime = null;
            if (mode == "TimedDifference")
            {
                cycleStartTime = cycleStartTimeBox.Text.Trim();
                upgradeTime = upgradeTimeBox.Text.Trim();
                if (!TimeOnly.TryParseExact(cycleStartTime, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startClock)
                    || !TimeOnly.TryParseExact(upgradeTime, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var upgradeClock))
                {
                    error = "请按 HH:mm:ss 输入两个北京时间，例如 09:30:00。";
                    return false;
                }
                if (upgradeDay < startDay || (upgradeDay == startDay && upgradeClock < startClock))
                {
                    error = "升级时间早于方案首次生效时间。";
                    return false;
                }
            }
            upgrade = new SubscriptionUpgrade(upDateText, targetName, targetMonthly, mode, customPaid, renewAtNewPrice,
                CycleStartTime: cycleStartTime, UpgradeTime: upgradeTime);
        }

        plan = new SubscriptionPlan(editingId ?? Guid.NewGuid().ToString("N")[..10], name, costUsd, start,
            cycle.CycleMonths, cycle.CycleDays, cycle.Recurring, toolScope, upgrade, endDate,
            paidCurrency, paidAmount, fxPerUsd);
        error = "";
        return true;
    }

    private void UpdateEquivalentReadout(SubscriptionPlan? draft)
    {
        var cur = SelectedCurrencyOption;
        bool nonUsd = !SubscriptionCurrency.IsUsd(cur.Code);
        var cycle = SelectedCycleOption;
        bool multiMonth = cycle.CycleMonths >= 2 || (cycle.CycleDays is >= 60);
        bool showEquivalent = nonUsd || multiMonth;
        equivalentField.Visible = showEquivalent;
        if (!showEquivalent) return;

        decimal? resolvedUsd = draft?.CostUsd;
        if (resolvedUsd is null && TryParsePositiveDecimal(costBox.Text, out decimal rawAmount))
        {
            if (!nonUsd) resolvedUsd = Math.Round(rawAmount, 2, MidpointRounding.AwayFromZero);
            else if (TryParsePositiveDecimal(fxRateBox.Text, out decimal rate))
                resolvedUsd = SubscriptionCurrency.ConvertToUsd(cur.Code, rawAmount, rate);
        }

        if (resolvedUsd is not decimal usd || usd <= 0m)
        {
            equivalentValueLabel.Text = "—";
            equivalentHintLabel.Text = nonUsd ? "填入金额与汇率后自动折算美元" : "";
            return;
        }

        decimal? monthly = cycle.CycleDays is int d and >= 60
            ? Math.Round(usd * 30m / d, 2, MidpointRounding.AwayFromZero)
            : cycle.CycleMonths >= 2 ? Math.Round(usd / cycle.CycleMonths, 2, MidpointRounding.AwayFromZero) : null;

        if (nonUsd)
        {
            equivalentValueLabel.Text = monthly is decimal m
                ? $"≈ ${usd:0.00} USD · 月均 ${m:0.00}"
                : $"≈ ${usd:0.00} USD";
            equivalentHintLabel.Text = "参考汇率可按信用卡实扣调整";
        }
        else if (monthly is decimal m)
        {
            equivalentValueLabel.Text = $"折合月均 ${m:0.00} / 月";
            equivalentHintLabel.Text = $"{cycle.Label} · 按整期 ${usd:0.##} 计算回本";
        }
    }

    private void UpdateLivePreview()
    {
        if (binding) return;
        if (!TryBuildDraft(out var draft, out string error) || draft is null)
        {
            UpdateEquivalentReadout(null);
            SetStatusMessage(error, DashboardStyle.Danger);
            upgradeSummaryLabel.Visible = false;
            jumpButton.Enabled = false;
            return;
        }
        UpdateEquivalentReadout(draft);
        if (errorLabel.ForeColor == DashboardStyle.Danger) SetStatusMessage("");
        RefreshEvaluations(draft);
    }

    private void RefreshEvaluations(SubscriptionPlan plan)
    {
        var cycles = SubscriptionTracker.ListCycles(plan, today);
        var evals = cycles.Select(w => usageByDay.Evaluate(plan, w, today)).ToArray();

        if (plan.Upgrade is not null)
        {
            var upgraded = evals.FirstOrDefault(e => e.Pricing?.HasUpgradeInCycle == true);
            if (upgraded?.Pricing is { } pr)
            {
                bool hasReceipt = plan.Upgrade.ProrationMode == "Custom";
                upgradeSummaryLabel.ForeColor = hasReceipt ? DashboardStyle.Success : DashboardStyle.Muted;
                string basis = hasReceipt ? "收据实付" : plan.Upgrade.ProrationMode == "TimedDifference" ? "按时段估算" : "按整日估算";
                upgradeSummaryLabel.Text = $"{basis} · {pr.CostBreakdown} · 本期合计 ${pr.EffectiveCostUsd:0.##}";
            }
            else
            {
                upgradeSummaryLabel.ForeColor = DashboardStyle.Warning;
                upgradeSummaryLabel.Text = "提示：升级生效日不在已列出的周期范围内；请确认起始日与升级日期。";
            }
            upgradeSummaryLabel.Visible = true;
        }
        else
        {
            upgradeSummaryLabel.Visible = false;
        }

        string? fxDetail = SubscriptionCurrency.FormatOriginalPaidDetail(plan);
        cycleGrid.Rows.Clear();
        foreach (var ev in evals)
        {
            string rangeText = ev.EffectiveStart > ev.Window.Start
                ? $"{ev.EffectiveStart:yyyy-MM-dd} — {ev.Window.End:yyyy-MM-dd}"
                : ev.Window.FullRange;
            string status = ev.Window.IsCurrent ? $"本周期 ({ev.ElapsedDays}/{ev.EffectiveTotalDays}天)"
                : ev.Window.IsFuture ? "未开始" : "已结束";
            if (ev.Window.ClampedByEndDate) status += " · 提前终止";
            if (ev.Pricing?.HasUpgradeInCycle == true) status += " · 升级";
            string netText = ev.NetValueUsd >= 0m
                ? $"+${ev.NetValueUsd.ToString("N2", CultureInfo.InvariantCulture)}"
                : $"-${Math.Abs(ev.NetValueUsd).ToString("N2", CultureInfo.InvariantCulture)}";
            int row = cycleGrid.Rows.Add(
                rangeText,
                status,
                UsageDisplay.Tokens(ev.Totals.Total, settings.CompactNumbers),
                "$" + ev.UsageUsd.ToString("N2", CultureInfo.InvariantCulture) + (ev.Cost.Unpriced > 0 ? " *" : ""),
                "$" + ev.PlanCostUsd.ToString("0.##", CultureInfo.InvariantCulture),
                ev.FormatMultiplier(),
                netText);
            cycleGrid.Rows[row].Tag = ev;
            string? tip = fxDetail is not null && !string.IsNullOrEmpty(ev.CostBreakdown)
                ? $"{fxDetail}\n{ev.CostBreakdown}"
                : fxDetail ?? ev.CostBreakdown;
            if (!string.IsNullOrEmpty(tip))
                cycleGrid.Rows[row].Cells[4].ToolTipText = tip;
            cycleGrid.Rows[row].Cells[5].Style.ForeColor = ev.HasBrokenEven ? DashboardStyle.Success : DashboardStyle.Muted;
            cycleGrid.Rows[row].Cells[6].Style.ForeColor = ev.HasBrokenEven ? DashboardStyle.Success : DashboardStyle.Muted;
        }
        cyclesSummaryLabel.Text = $"共 {evals.Length} 个账期 · 双击行可在主看板查看";
        previewEvaluation = evals.FirstOrDefault();
        heroCard.Evaluation = previewEvaluation;
        jumpButton.Enabled = previewEvaluation is not null;
    }

    private void SaveCurrent()
    {
        if (!TryBuildDraft(out var draft, out string error) || draft is null)
        {
            SetStatusMessage(error, DashboardStyle.Danger);
            return;
        }
        int existing = settings.Subscriptions.FindIndex(s => s.Id == draft.Id);
        if (existing >= 0) settings.Subscriptions[existing] = draft;
        else settings.Subscriptions.Add(draft);
        bool ended = SubscriptionTracker.IsEndedOn(draft, today);
        if (!ended) SubscriptionTracker.SetActivePlan(settings, draft);
        editingId = draft.Id;
        Changed = true;

        string savedScope = SubscriptionTracker.NormalizeScope(draft.ToolScope);
        if (CurrentTabScopeFilter is not null && CurrentTabScopeFilter != savedScope)
        {
            binding = true;
            providerTabs.SelectedIndex = savedScope switch { "Codex" => 1, "Antigravity" => 2, "WorkBuddy" => 3, _ => 0 };
            binding = false;
        }
        BindPlanPicker();
        UpdateEditorVisibility();
        RefreshEvaluations(draft);

        string scopeText = SubscriptionTracker.ToolScopeLabel(draft.ToolScope);
        string endedDisplay = SubscriptionTracker.TryGetEffectiveEndDate(draft, out var effEnd)
            ? effEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : (draft.EndDate ?? "");
        string endedKind = SubscriptionTracker.TryGetEndDate(draft, out _) ? "停用" : "已到期";
        SetStatusMessage(ended
            ? $"已保存{endedKind}方案「{draft.Name}」（截至 {endedDisplay}），历史账期保留，已自动退出「会员本周期」。"
            : $"已保存方案「{draft.Name}」（{scopeText} · {SubscriptionTracker.CycleSummaryLabel(draft)} · 起始 {draft.StartDate}）。", DashboardStyle.Success);
    }

    private void DeleteCurrent()
    {
        if (editingId is null) return;
        int idx = settings.Subscriptions.FindIndex(s => s.Id == editingId);
        if (idx < 0) return;
        var target = settings.Subscriptions[idx];
        if (!ConfirmDestructiveDelete(target)) return;
        string removedScope = SubscriptionTracker.NormalizeScope(target.ToolScope);
        settings.Subscriptions.RemoveAt(idx);
        if (settings.ActiveSubscriptionId == target.Id)
            settings.ActiveSubscriptionId = settings.Subscriptions.FirstOrDefault()?.Id;
        if (settings.ActiveSubscriptionByScope is not null
            && settings.ActiveSubscriptionByScope.TryGetValue(removedScope, out string? currentId)
            && currentId == target.Id)
        {
            var replacement = settings.Subscriptions.FirstOrDefault(s => SubscriptionTracker.NormalizeScope(s.ToolScope) == removedScope);
            if (replacement is not null) settings.ActiveSubscriptionByScope[removedScope] = replacement.Id;
            else settings.ActiveSubscriptionByScope.Remove(removedScope);
        }
        Changed = true;
        BindPlanPicker();
        SelectInitialPlanForCurrentTab();
    }

    private bool ConfirmDestructiveDelete(SubscriptionPlan target)
    {
        string costSummary = SubscriptionCurrency.FormatOriginalPaid(target) is string orig
            ? $"{orig} ≈ ${target.CostUsd:0.##}"
            : $"${target.CostUsd:0.##}";
        using var confirm = new ThemedForm
        {
            Text = "删除会员方案",
            Font = Presentation.TextFont(),
            BackColor = DashboardStyle.Ground,
            ForeColor = DashboardStyle.Ink,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new Size(420, 168),
            AutoScaleMode = AutoScaleMode.Dpi
        };
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 3 };
        body.ColumnStyles.Add(new(SizeType.Percent, 100));
        body.RowStyles.Add(new(SizeType.AutoSize));
        body.RowStyles.Add(new(SizeType.Percent, 100));
        body.RowStyles.Add(new(SizeType.Absolute, 44));
        body.Controls.Add(new Label
        {
            Text = $"确认删除「{target.Name}」（{costSummary}）？",
            Font = Presentation.BoldTextFont(10.5f),
            AutoSize = true,
            MaximumSize = new Size(372, 0),
            Margin = new Padding(0, 0, 0, 8)
        }, 0, 0);
        body.Controls.Add(new Label
        {
            Text = "删除后仅移除本地订阅方案配置，不会删除任何 Token 历史记录。",
            ForeColor = DashboardStyle.Muted,
            AutoSize = true,
            MaximumSize = new Size(372, 0),
            Margin = new Padding(0, 0, 0, 12)
        }, 0, 1);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        var confirmBtn = DashboardStyle.DangerButton("确认删除"); confirmBtn.Margin = Padding.Empty; confirmBtn.DialogResult = DialogResult.OK;
        var cancelBtn = DashboardStyle.Button("取消"); cancelBtn.Margin = new Padding(0, 0, 8, 0); cancelBtn.DialogResult = DialogResult.Cancel;
        footer.Controls.AddRange([confirmBtn, cancelBtn]);
        body.Controls.Add(footer, 0, 2);
        confirm.Controls.Add(body);
        confirm.AcceptButton = confirmBtn;
        confirm.CancelButton = cancelBtn;
        return confirm.ShowDialog(this) == DialogResult.OK;
    }

    private void RequestJump(SubscriptionCycleEvaluation ev)
    {
        if (TryBuildDraft(out var draft, out _) && draft is not null && !settings.Subscriptions.Any(s => s.Id == draft.Id))
        {
            settings.Subscriptions.Add(draft);
            if (!SubscriptionTracker.IsEndedOn(draft, today))
                SubscriptionTracker.SetActivePlan(settings, draft);
            editingId = draft.Id;
            Changed = true;
        }
        string scope = SubscriptionTracker.NormalizeScope(ev.Plan.ToolScope);
        bool isActiveCurrent = ev.Window.IsCurrent
            && !SubscriptionTracker.IsEndedOn(ev.Plan, today)
            && SubscriptionTracker.ActivePlan(settings, scope, asOf: today)?.Id == ev.Plan.Id;
        DateOnly jumpEnd = SubscriptionTracker.DisplayEndDate(ev.Window, ev.EffectiveStart, today);
        JumpRequest = (ev.EffectiveStart, jumpEnd, ev.Plan.ToolScope, isActiveCurrent);
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal sealed class SubscriptionHeroCard : Control
{
    private SubscriptionCycleEvaluation? evaluation;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal SubscriptionCycleEvaluation? Evaluation { get => evaluation; set { evaluation = value; Invalidate(); } }

    public SubscriptionHeroCard()
    {
        DoubleBuffered = true;
        TabStop = false;
    }

    internal int MeasureRequiredHeight()
    {
        using var g = CreateGraphics();
        float s = Math.Max(1f, g.DpiY / 96f);
        using var titleFont = Presentation.BoldTextFont(10.5f);
        using var labelFont = Presentation.TextFont(8.5f);
        using var bigFont = Presentation.BoldNumberFont(21f);
        float y = 14f * s;
        y += titleFont.GetHeight(g) + 8f * s;
        y += labelFont.GetHeight(g) + 3f * s;
        y += bigFont.GetHeight(g) + 4f * s;
        y += labelFont.GetHeight(g) + 12f * s;
        y += 5f * s + 14f * s;
        return (int)Math.Ceiling(y) + Margin.Vertical;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(DashboardStyle.Ground);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1f, g.DpiY / 96f);
        if (Width < 4 || Height < 6) return;
        var box = new RectangleF(.5f, .5f, Width - 1, Height - 1 - 3f * s);
        WarmIsland.DrawSurface(g, box, 18f * s);

        using var titleFont = Presentation.BoldTextFont(10.5f);
        using var labelFont = Presentation.TextFont(8.5f);
        using var bigFont = Presentation.BoldNumberFont(21f);
        using var valueFont = Presentation.BoldNumberFont(14f);
        using var ink = new SolidBrush(DashboardStyle.Ink);
        using var muted = new SolidBrush(DashboardStyle.Muted);
        using var trim = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        float Ascent(Font f) => f.SizeInPoints * g.DpiY / 72f * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);

        if (evaluation is null)
        {
            g.DrawString("填入会员金额与起始日期即可查看本周期消耗 Token 估算价值与回本倍数", labelFont, muted, new RectangleF(18 * s, 18 * s, Width - 36 * s, 30 * s), trim);
            return;
        }

        var ev = evaluation;
        Color accent = ev.HasBrokenEven ? DashboardStyle.Success : DashboardStyle.Accent;
        using var accentBrush = new SolidBrush(accent);

        float padX = 20f * s;
        float headerY = 14f * s;
        float titleH = titleFont.GetHeight(g);
        float labelH = labelFont.GetHeight(g);
        float bigH = bigFont.GetHeight(g);

        string scopeLabel = SubscriptionTracker.ToolScopeLabel(ev.Plan.ToolScope);
        string rangeLabel = ev.EffectiveStart > ev.Window.Start
            ? $"{ev.EffectiveStart:yyyy-MM-dd} — {ev.Window.End:yyyy-MM-dd}"
            : ev.Window.FullRange;
        string status = ev.Window.IsCurrent
            ? $"当前周期 · 已过 {ev.ElapsedDays}/{ev.EffectiveTotalDays} 天 · 剩 {ev.RemainingDays} 天"
            : ev.Window.IsFuture ? "尚未开始"
            : SubscriptionTracker.TryGetEndDate(ev.Plan, out var endedAt) && ev.Window.End == endedAt
                ? $"已结束 · 截至 {endedAt:yyyy-MM-dd}"
                : $"已结束 · 共 {ev.EffectiveTotalDays} 天";
        float statusY = headerY + Ascent(titleFont) - Ascent(labelFont);
        float statusW = g.MeasureString(status, labelFont).Width + 16f * s;
        g.DrawString($"{ev.EffectivePlanName} · {rangeLabel} · {scopeLabel}", titleFont, ink, new RectangleF(padX, headerY, Math.Max(40f, Width - padX * 2 - statusW), titleH + 4f), trim);
        using var rightAlign = new StringFormat { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(status, labelFont, muted, new RectangleF(padX, statusY, Width - padX * 2, labelH + 4f), rightAlign);

        float colW = (Width - padX * 2) / 4f;
        float labelY = headerY + titleH + 8f * s;
        float bigY = labelY + labelH + 3f * s;
        float valueY = bigY + Ascent(bigFont) - Ascent(valueFont);
        float subY = bigY + bigH + 4f * s;
        float subH = labelH + 2f;

        // Col 0: Multiplier + cycle/upgrade subtitle
        g.DrawString("相当于充值金额", labelFont, muted, padX, labelY);
        g.DrawString(ev.FormatMultiplier(), bigFont, accentBrush, padX - 2f, bigY);
        string col0Sub = ev.Pricing?.HasUpgradeInCycle == true
            ? ev.Plan.Upgrade?.ProrationMode switch
            {
                "TimedDifference" => "含按时段估算的补差",
                "Custom" => "含收据升级补款",
                _ => $"含中途升级（剩 {ev.Pricing.UpgradeRemainingDays} 天）"
            }
            : SubscriptionTracker.CycleSummaryLabel(ev.Plan);
        g.DrawString(col0Sub, labelFont, muted, new RectangleF(padX, subY, colW - 8f * s, subH), trim);

        // Col 1: Consumed Value
        float x1 = padX + colW;
        g.DrawString("本期 API 等值", labelFont, muted, x1, labelY);
        string usageText = "$" + ev.UsageUsd.ToString("N2", CultureInfo.InvariantCulture) + (ev.Cost.Unpriced > 0 ? " *" : "");
        g.DrawString(usageText, valueFont, ink, x1, valueY);
        g.DrawString($"{UsageDisplay.Tokens(ev.Totals.Total)} Token · {ev.Totals.Requests:N0} 次", labelFont, muted, new RectangleF(x1, subY, colW - 8f * s, subH), trim);

        // Col 2: Plan cost & Original currency / Monthly average / Net delta
        float x2 = padX + colW * 2;
        g.DrawString("会员成本", labelFont, muted, x2, labelY);
        g.DrawString("$" + ev.PlanCostUsd.ToString("0.##", CultureInfo.InvariantCulture), valueFont, ink, x2, valueY);
        string? origPaid = SubscriptionCurrency.FormatOriginalPaid(ev.Plan);
        string col2Sub;
        bool col2Positive = false;
        if (ev.Pricing?.HasUpgradeInCycle == true && ev.Pricing.UpgradeExtraUsd > 0m && ev.Pricing.EffectiveStart == ev.Window.Start)
        {
            col2Sub = $"原 ${ev.Pricing.BaseCostUsd:0.##} + 升级 ${ev.Pricing.UpgradeExtraUsd:0.##}";
        }
        else if (origPaid is not null && ev.MonthlyEquivalentUsd is decimal monthlyOrig)
        {
            col2Sub = $"实付 {origPaid} · 月均 ${monthlyOrig:0.00}";
        }
        else if (origPaid is not null)
        {
            col2Sub = ev.HasBrokenEven
                ? $"实付 {origPaid} · 超值 +${ev.NetValueUsd.ToString("N2", CultureInfo.InvariantCulture)}"
                : $"实付 {origPaid} · 差 ${(ev.PlanCostUsd - ev.UsageUsd).ToString("N2", CultureInfo.InvariantCulture)}";
            col2Positive = ev.HasBrokenEven;
        }
        else if (ev.MonthlyEquivalentUsd is decimal monthlyUsd)
        {
            col2Sub = ev.HasBrokenEven
                ? $"月均 ${monthlyUsd:0.00} · 超值 +${ev.NetValueUsd.ToString("N2", CultureInfo.InvariantCulture)}"
                : $"月均 ${monthlyUsd:0.00} · 差 ${(ev.PlanCostUsd - ev.UsageUsd).ToString("N2", CultureInfo.InvariantCulture)}";
            col2Positive = ev.HasBrokenEven;
        }
        else
        {
            col2Sub = ev.HasBrokenEven
                ? $"已超值 +${ev.NetValueUsd.ToString("N2", CultureInfo.InvariantCulture)}"
                : $"距回本还差 ${(ev.PlanCostUsd - ev.UsageUsd).ToString("N2", CultureInfo.InvariantCulture)}";
            col2Positive = ev.HasBrokenEven;
        }
        g.DrawString(col2Sub, labelFont, col2Positive ? accentBrush : muted, new RectangleF(x2, subY, colW - 8f * s, subH), trim);

        // Col 3: Projected pace
        float x3 = padX + colW * 3;
        g.DrawString(ev.ProjectedUsd.HasValue ? "按当前节奏整期预计" : "回本进度", labelFont, muted, x3, labelY);
        if (ev.ProjectedUsd is decimal proj && ev.ProjectedMultiplier is decimal projMul)
        {
            g.DrawString("$" + proj.ToString("N2", CultureInfo.InvariantCulture), valueFont, ink, x3, valueY);
            g.DrawString($"预计 {SubscriptionCycleEvaluation.FormatMultiple(projMul)}", labelFont, muted, new RectangleF(x3, subY, colW - 8f * s, subH), trim);
        }
        else
        {
            string pct = ev.PlanCostUsd > 0 ? (ev.BreakEvenProgress * 100m).ToString("0.#", CultureInfo.InvariantCulture) + "%" : "—";
            g.DrawString(ev.HasBrokenEven ? "已回本" : pct, valueFont, ev.HasBrokenEven ? accentBrush : ink, x3, valueY);
            g.DrawString(ev.Totals.CachePercent is decimal c ? $"缓存命中 {c:F1}%" : "本地单价估算 · 非账单", labelFont, muted, new RectangleF(x3, subY, colW - 8f * s, subH), trim);
        }

        // Bottom break-even progress track
        float trackH = Math.Max(5f, 5f * s);
        float barY = Math.Min(Height - trackH - 11f * s, subY + subH + 10f * s);
        float barW = Math.Max(20f, Width - padX * 2);
        using var trackBg = new SolidBrush(DashboardStyle.Line);
        using var trackPath = FluentGeometry.Rounded(new RectangleF(padX, barY, barW, trackH), trackH / 2f);
        g.FillPath(trackBg, trackPath);
        float fillW = barW * (float)ev.BreakEvenProgress;
        if (fillW > 1f)
        {
            using var fillPath = FluentGeometry.Rounded(new RectangleF(padX, barY, Math.Max(trackH, fillW), trackH), trackH / 2f);
            g.FillPath(accentBrush, fillPath);
        }
    }
}
