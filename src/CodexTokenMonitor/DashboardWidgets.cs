using System.Drawing.Drawing2D;
using System.ComponentModel;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

// Ignore wheel movement over the closed selector; keep native scrolling in its open list.
internal class WheelSafeComboBox : ComboBox
{
    protected override void WndProc(ref Message m)
    { if ((m.Msg is 0x020A or 0x020E) && !DroppedDown) { m.Result = IntPtr.Zero; return; } base.WndProc(ref m); }
}
internal sealed class WheelSafeDateTimePicker : DateTimePicker
{
    private bool calendarOpen;

    // Keep the actual common control for editing, check boxes, spinners and high contrast.
    // Windows does not honor BackColor for the closed date field even in dark mode.
    private bool PaintCaption => !ContainsFocus && !calendarOpen && !ShowUpDown && !ShowCheckBox
        && RightToLeft != RightToLeft.Yes && !SystemInformation.HighContrast;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is 0x020A or 0x020E) { m.Result = IntPtr.Zero; return; }
        if (m.Msg is 0x000F or 0x0317 or 0x0318) // WM_PAINT / WM_PRINT / WM_PRINTCLIENT
        {
            bool paintCaption = PaintCaption;
            SetStyle(ControlStyles.UserPaint, paintCaption);
            if (paintCaption && (m.Msg is 0x0317 or 0x0318) && m.WParam != IntPtr.Zero)
            {
                using var graphics = Graphics.FromHdc(m.WParam);
                DrawCaption(graphics);
                m.Result = IntPtr.Zero;
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnDropDown(EventArgs e) { calendarOpen = true; base.OnDropDown(e); Invalidate(); }
    protected override void OnCloseUp(EventArgs e) { calendarOpen = false; base.OnCloseUp(e); Invalidate(); }
    protected override void OnValueChanged(EventArgs e) { base.OnValueChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e) => DrawCaption(e.Graphics);

    private void DrawCaption(Graphics g)
    {
        if (Width < 2 || Height < 2) return;
        g.Clear(Parent?.BackColor ?? DashboardStyle.Canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), LogicalToDeviceUnits(7));
        using var fill = new SolidBrush(Enabled ? DashboardStyle.Surface : DashboardStyle.Canvas);
        using var edge = new Pen(DashboardStyle.Line);
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
        int pad = LogicalToDeviceUnits(8), arrowWidth = LogicalToDeviceUnits(22);
        var textRect = new Rectangle(pad, 0, Math.Max(0, Width - pad - arrowWidth), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? DashboardStyle.Ink : DashboardStyle.Muted,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        float x = Width - arrowWidth / 2f, y = Height / 2f, r = LogicalToDeviceUnits(4);
        using var arrow = new Pen(DashboardStyle.Muted, DeviceDpi / 96f * 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLines(arrow, new PointF[] { new(x - r, y - r / 2), new(x, y + r / 2), new(x + r, y - r / 2) });
    }
}

internal sealed record ShareInfo(decimal TokenPercent, decimal? CostPercent, decimal RequestPercent, decimal Tokens, decimal TotalTokens)
{
    public string Display => TotalTokens <= 0 ? "—"
        : Tokens > 0 && TokenPercent < 0.05m ? "<0.1%"
        : TokenPercent.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "%";
    public string Tooltip => TotalTokens <= 0 ? ""
        : $"Token 占比：{TokenPercent:F2}%（{UsageDisplay.Tokens(Tokens)} / {UsageDisplay.Tokens(TotalTokens)}）\n"
          + $"请求占比：{RequestPercent:F2}%"
          + (CostPercent is decimal c ? $" · 费用占比：{c:F2}%" : "");
}

internal static class DashboardStyle
{
    internal static bool IsDark { get; set; }
    internal static Color Tone(Color light, Color dark) => IsDark ? dark : light;
    internal readonly record struct ThemePair(Color Light, Color Dark)
    {
        public Color Current => Tone(Light, Dark);
        public bool Matches(Color color) => color == Light || color == Dark;
    }
    // Home overview materials. Small text also has to read on the darker pill track.
    internal static readonly ThemePair MutedTone = new(Color.FromArgb(96, 94, 88), Color.FromArgb(184, 184, 192));
    internal static readonly ThemePair SubtleTone = new(Color.FromArgb(105, 103, 97), Color.FromArgb(161, 161, 170));
    internal static readonly ThemePair RailTextTone = new(Color.FromArgb(82, 81, 75), Color.FromArgb(196, 196, 201));
    internal static readonly ThemePair SurfaceTone = new(Color.White, Color.FromArgb(30, 32, 37));
    internal static readonly ThemePair CanvasTone = new(Color.FromArgb(245, 244, 240), Color.FromArgb(21, 22, 25));
    public static Color Ink => Tone(Color.FromArgb(24, 24, 27), Color.FromArgb(244, 244, 245));
    public static Color Muted => MutedTone.Current;
    public static Color Subtle => SubtleTone.Current;
    public static Color Accent => Tone(Color.FromArgb(19, 111, 70), Color.FromArgb(74, 222, 128));
    public static Color AccentBadgeText => Tone(Color.FromArgb(39, 84, 62), Color.FromArgb(170, 215, 188));
    public static Color AccentTint => Tone(Color.FromArgb(232, 239, 231), Color.FromArgb(41, 54, 47));
    public static Color Canvas => CanvasTone.Current;
    public static Color Ground => Canvas;
    public static Color Surface => SurfaceTone.Current;
    public static Color Line => Tone(Color.FromArgb(232, 230, 224), Color.FromArgb(46, 49, 58));
    public static Color Hairline => Tone(Color.FromArgb(240, 238, 232), Color.FromArgb(42, 45, 54));
    public static Color IslandShadow => Tone(Color.FromArgb(14, 24, 24, 27), Color.FromArgb(40, 0, 0, 0));
    public static Color Rail => Tone(Color.FromArgb(239, 238, 233), Color.FromArgb(26, 27, 31));
    public static Color PillTrack => Tone(Color.FromArgb(234, 232, 225), Color.FromArgb(37, 39, 46));
    public static Color PillActive => Tone(Color.White, Color.FromArgb(52, 56, 68));
    public static Color Pressed => Tone(Color.FromArgb(221, 219, 212), Color.FromArgb(56, 59, 67));
    public static Color RailText => RailTextTone.Current;
    public static Color Input => Tone(Color.FromArgb(0,103,192), Color.FromArgb(82,156,230));
    public static Color Output => Tone(Color.FromArgb(139,99,189), Color.FromArgb(174,137,217));
    public static Color PrimaryFill => Tone(Color.FromArgb(49, 64, 54), Color.FromArgb(62, 85, 73));
    public static Color Success => Tone(Color.FromArgb(19,109,64), Color.FromArgb(92,208,152));
    public static Color SuccessTint => Tone(Color.FromArgb(234, 247, 240), Color.FromArgb(22, 52, 38));
    public static Color Warning => Tone(Color.FromArgb(144,86,28), Color.FromArgb(213,173,109));
    public static Color Danger => Tone(Color.FromArgb(176,46,38), Color.FromArgb(239,126,120));
    public static Color DangerFill => Tone(Color.FromArgb(190,48,40), Color.FromArgb(182,54,48));
    public static Color DangerHover => Tone(Color.FromArgb(164,38,32), Color.FromArgb(202,66,58));
    public static Color DangerPressed => Tone(Color.FromArgb(142,31,26), Color.FromArgb(156,44,39));
    public static Color Selection => AccentTint;
    public static Color Header => Tone(Color.FromArgb(249, 248, 245), Color.FromArgb(35, 37, 42));
    // Zebra striping removed: hairline rules carry row separation.
    public static Color Alternate => Surface;
    public static Button Button(string text, bool primary = false)
    {
        var button = new FluentButton { Primary = primary, Text = text, AutoSize = true, MinimumSize = new Size(0, 34), Height = 34, Padding = new Padding(12, 4, 12, 4),
            FlatStyle = FlatStyle.Flat, BackColor = primary ? PrimaryFill : Surface, ForeColor = primary ? Color.White : Ink,
            Cursor = Cursors.Hand, Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderColor = primary ? Accent : Line;
        return button;
    }
    public static FluentButton GhostButton(string text)
    {
        var button = new FluentButton { Ghost = true, Text = text, AutoSize = true, MinimumSize = new Size(0, 34), Height = 34, Padding = new Padding(10, 4, 10, 4),
            FlatStyle = FlatStyle.Flat, BackColor = Ground, ForeColor = Muted,
            Cursor = Cursors.Hand, Margin = new Padding(0, 0, 6, 0), UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }
    public static FluentButton DangerButton(string text)
    {
        var button = new FluentButton { Danger = true, Text = text, AutoSize = true, MinimumSize = new Size(0, 34), Height = 34, Padding = new Padding(14, 4, 14, 4),
            FlatStyle = FlatStyle.Flat, BackColor = DangerFill, ForeColor = Color.White,
            Cursor = Cursors.Hand, Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }
    public static DataGridView Grid(params (string Title, int Width, bool Numeric)[] columns)
    {
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, AllowUserToResizeRows = false, BackgroundColor = DashboardStyle.Surface, BorderStyle = BorderStyle.None,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, GridColor = Hairline,
            ColumnHeadersHeight = 40, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing };
        grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = DashboardStyle.Surface, ForeColor = Ink,
            SelectionBackColor = Selection, SelectionForeColor = Ink, Padding = new Padding(8, 0, 8, 0) };
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Header, ForeColor = Muted,
            Font = Presentation.TextFont(8.5f), Padding = new Padding(8, 0, 8, 0), SelectionBackColor = Header, SelectionForeColor = Muted };
        grid.RowTemplate.Height = 36;
        grid.DefaultCellStyle.Font = Presentation.TextFont(9);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Alternate;
        foreach (var (title, width, numeric) in columns)
        {
            var col = new DataGridViewTextBoxColumn { HeaderText = title, Name = title, Width = width, SortMode = DataGridViewColumnSortMode.Automatic };
            col.MinimumWidth = width; col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; col.FillWeight = width;
            if (numeric) { col.DefaultCellStyle.Font = Presentation.TextFont(9); col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight; col.DefaultCellStyle.Format = "N0"; col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight; }
            grid.Columns.Add(col);
        }
        return grid;
    }
    // Reserve room for the same exact Token format on all four dashboard pages.
    // Fill distributes the rest using stable weights, including after showing or hiding detail columns.
    public static void ConfigureDashboardColumns(DataGridView grid, int[] tokenColumns, params (int Weight, int Minimum)[] sizes)
    {
        grid.AllowUserToResizeColumns = false;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        // Native headers also reserve room for a sort glyph. A modest inset keeps
        // a ten-column numeric table readable without paying a large gutter twice per column.
        grid.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(3, 0, 3, 0);
        void ApplySizes()
        {
            using var graphics = grid.CreateGraphics();
            var font = grid.DefaultCellStyle.Font ?? grid.Font;
            int tokenWidth = TextRenderer.MeasureText(graphics, "9,999,999,999", font, Size.Empty, TextFormatFlags.SingleLine).Width
                + grid.DefaultCellStyle.Padding.Horizontal + 3;
            for (int i = 0; i < sizes.Length; i++)
            {
                var column = grid.Columns[i];
                // Some ledgers need their billing period and status to fit the complete text.
                if (column.AutoSizeMode == DataGridViewAutoSizeColumnMode.AllCells) continue;
                int minimum = Math.Max(grid.LogicalToDeviceUnits(sizes[i].Minimum),
                    column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, true));
                column.MinimumWidth = tokenColumns.Contains(i) ? Math.Max(minimum, tokenWidth) : minimum;
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                column.FillWeight = sizes[i].Weight;
            }
        }
        grid.HandleCreated += (_, _) => ApplySizes();
        grid.DpiChangedAfterParent += (_, _) => ApplySizes();
        if (grid.IsHandleCreated) ApplySizes();
    }

    // Distribute available horizontal space proportionally across all visible columns so wide screens
    // avoid a single oversized blank column while preventing numeric truncation (e.g. "1,135.04 万").
    public static void ConfigureProportionalSizing(DataGridView grid, params (int Column, int Weight, int MinWidth)[] specs)
    {
        var map = specs.ToDictionary(s => s.Column);
        var headerFont = grid.ColumnHeadersDefaultCellStyle.Font ?? Presentation.TextFont(8.5f);
        for (int i = 0; i < grid.Columns.Count; i++)
        {
            var col = grid.Columns[i];
            int headerMin = TextRenderer.MeasureText(col.HeaderText, headerFont).Width + 28;
            col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            if (map.TryGetValue(i, out var spec))
            {
                col.MinimumWidth = Math.Max(spec.MinWidth, headerMin);
                col.FillWeight = Math.Max(10, spec.Weight);
            }
            else
            {
                col.MinimumWidth = Math.Max(col.MinimumWidth, headerMin);
                col.FillWeight = Math.Max(80, col.MinimumWidth);
            }
        }
    }

    // Owner-draw model/project color dot and inline share progress bar while keeping native sorting,
    // selection, dark mode, High Contrast, and exact accessibility values intact.
    public static void AttachVisualCellPainting(DataGridView grid, int? colorDotColumn, int? shareBarColumn, Func<DataGridViewRow, Color>? rowColor)
    {
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Graphics is null) return;
            bool isDot = colorDotColumn.HasValue && e.ColumnIndex == colorDotColumn.Value;
            bool isShare = shareBarColumn.HasValue && e.ColumnIndex == shareBarColumn.Value;
            if (!isDot && !isShare) return;

            var row = grid.Rows[e.RowIndex];
            var cell = row.Cells[e.ColumnIndex];
            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            Color bg = selected ? e.CellStyle!.SelectionBackColor : e.CellStyle!.BackColor;
            Color fg = selected ? e.CellStyle!.SelectionForeColor : e.CellStyle!.ForeColor;
            var g = e.Graphics;
            using var bgBrush = new SolidBrush(bg);
            g.FillRectangle(bgBrush, e.CellBounds);

            using var gridPen = new Pen(grid.GridColor);
            g.DrawLine(gridPen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right - 1, e.CellBounds.Bottom - 1);

            float scale = grid.DeviceDpi / 96f;
            var savedMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (isDot)
            {
                string text = Convert.ToString(e.FormattedValue) ?? "";
                Color dotColor = rowColor?.Invoke(row) ?? Accent;
                int dotSize = (int)Math.Round(8.5f * scale);
                int padLeft = (int)Math.Round(10 * scale);
                int dotX = e.CellBounds.Left + padLeft;
                int dotY = e.CellBounds.Top + (e.CellBounds.Height - dotSize) / 2;
                using var dotBrush = new SolidBrush(SystemInformation.HighContrast ? fg : dotColor);
                g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);

                int textLeft = dotX + dotSize + (int)Math.Round(8 * scale);
                var textRect = new Rectangle(textLeft, e.CellBounds.Top, Math.Max(0, e.CellBounds.Right - textLeft - (int)Math.Round(8 * scale)), e.CellBounds.Height);
                TextRenderer.DrawText(g, text, e.CellStyle.Font ?? grid.Font, textRect, fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                g.SmoothingMode = savedMode;
                e.Handled = true;
                return;
            }

            if (isShare)
            {
                string text = Convert.ToString(e.FormattedValue) ?? "";
                float pct = cell.Tag is ShareInfo info ? (float)info.TokenPercent : 0f;
                int padX = (int)Math.Round(10 * scale);
                int textW = (int)Math.Round(48 * scale);
                int gap = (int)Math.Round(8 * scale);
                int availBarW = e.CellBounds.Width - padX * 2 - textW - gap;
                if (availBarW >= (int)Math.Round(24 * scale) && !SystemInformation.HighContrast)
                {
                    int barH = Math.Max(3, (int)Math.Round(4 * scale));
                    var track = new RectangleF(e.CellBounds.Left + padX, e.CellBounds.Top + (e.CellBounds.Height - barH) / 2, availBarW, barH);
                    Color trackColor = PillTrack;
                    Color barColor = rowColor?.Invoke(row) ?? Accent;
                    using var trackBrush = new SolidBrush(trackColor);
                    using var fillBrush = new SolidBrush(Color.FromArgb(220, barColor));
                    g.FillRectangle(trackBrush, track);
                    FluentGeometry.FillShare(g, fillBrush, track, pct);
                }
                var textRect = new Rectangle(e.CellBounds.Right - padX - textW, e.CellBounds.Top, textW, e.CellBounds.Height);
                TextRenderer.DrawText(g, text, e.CellStyle.Font ?? grid.Font, textRect, fg,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                g.SmoothingMode = savedMode;
                e.Handled = true;
            }
        };
    }
    public static string Compact(decimal value) => UsageDisplay.Number(value);
    public static void ConfigureNumbers(DataGridView grid, Func<bool> compact, Func<bool>? overviewFormat = null)
    {
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (cell.Tag is CostSummary cost) { e.Value = cost.Display; e.FormattingApplied = true; }
            else if (cell.Tag is UsageTotals cache) { e.Value = cache.CachePercent is decimal pct ? pct.ToString("F2") + "%" : "—"; e.FormattingApplied = true; }
            else if (cell.Tag is ShareInfo share) { e.Value = share.Display; e.FormattingApplied = true; }
            else if (grid.Columns[e.ColumnIndex].DefaultCellStyle.Alignment == DataGridViewContentAlignment.MiddleRight
                && e.Value is not null && e.Value is not string)
            {
                decimal number = Convert.ToDecimal(e.Value);
                cell.ToolTipText = grid.Columns[e.ColumnIndex].HeaderText.Contains("请求") ? UsageDisplay.Number(number, false) : UsageDisplay.TokenTooltip(number, compact());
                bool grouped = overviewFormat?.Invoke() == true;
                bool compactCell = compact() && !(grouped && grid.Columns[e.ColumnIndex].HeaderText.Contains("请求"));
                e.Value = UsageDisplay.Number(number, compactCell, groupUnits: grouped);
                e.FormattingApplied = true;
            }
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (cell.Tag is CostSummary cost) e.ToolTipText = Presentation.CostTip(cost);
            else if (cell.Tag is UsageTotals cache) e.ToolTipText = Presentation.CacheTip(cache);
            else if (cell.Tag is ShareInfo share) e.ToolTipText = share.Tooltip;
            else if (cell.Value is not null && cell.Value is not string)
                e.ToolTipText = grid.Columns[e.ColumnIndex].HeaderText.Contains("请求") ? UsageDisplay.Number(Convert.ToDecimal(cell.Value), false) : UsageDisplay.TokenTooltip(Convert.ToDecimal(cell.Value), compact());
        };
        grid.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0) e.ToolTipText = Presentation.ShortTip(e.ToolTipText ?? grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText); };

        // FeelCurve subtle row hover feedback without mutating row styles or triggering layout.
        int hoveredRow = -1;
        void SetHoveredRow(int next)
        {
            if (next == hoveredRow) return;
            int prev = hoveredRow;
            hoveredRow = next;
            if (prev >= 0 && prev < grid.Rows.Count) grid.InvalidateRow(prev);
            if (hoveredRow >= 0 && hoveredRow < grid.Rows.Count) grid.InvalidateRow(hoveredRow);
        }
        grid.CellMouseEnter += (_, e) => SetHoveredRow(e.RowIndex >= 0 ? e.RowIndex : -1);
        grid.MouseLeave += (_, _) => SetHoveredRow(-1);
        grid.RowsRemoved += (_, _) => hoveredRow = -1;
        grid.RowPrePaint += (_, e) =>
        {
            if (e.RowIndex != hoveredRow || e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count) return;
            var row = grid.Rows[e.RowIndex];
            if (row.Selected || row.Tag is DailyRow { Gap: true }) return;
            using var hoverFill = new SolidBrush(Header);
            e.Graphics.FillRectangle(hoverFill, e.RowBounds);
            e.PaintCells(e.ClipBounds, DataGridViewPaintParts.ContentForeground | DataGridViewPaintParts.Border);
            e.Handled = true;
        };
    }
    public static void SetCost(DataGridViewCell cell, CostSummary cost)
    {
        cell.Value = cost.Priced == 0 && cost.Unpriced > 0 ? null : cost.Usd;
        cell.Tag = cost; cell.ToolTipText = Presentation.CostTip(cost);
    }
    public static void SetCache(DataGridViewCell cell, UsageTotals total)
    { cell.Value = total.CachePercent; cell.Tag = total; cell.ToolTipText = Presentation.CacheTip(total); }
    public static void SetShare(DataGridViewCell cell, UsageTotals item, CostSummary itemCost, UsageTotals allTotals, CostSummary allCost)
    {
        decimal tokenPct = allTotals.Total > 0 ? 100m * item.Total / allTotals.Total : 0m;
        decimal reqPct = allTotals.Requests > 0 ? 100m * item.Requests / allTotals.Requests : 0m;
        decimal? costPct = allCost.Usd > 0 && (itemCost.Priced > 0 || itemCost.Unpriced == 0) ? 100m * itemCost.Usd / allCost.Usd : null;
        var info = new ShareInfo(tokenPct, costPct, reqPct, item.Total, allTotals.Total);
        cell.Value = allTotals.Total > 0 ? tokenPct : null;
        cell.Tag = info;
        cell.ToolTipText = info.Tooltip;
    }
    public static string CacheDescription(UsageTotals total) => $"缓存命中率 = 有效缓存输入 / 对应输入。\n{UsageDisplay.Tokens(total.Cached)} / {UsageDisplay.Tokens(total.CacheEligibleInput)} Token。\n字段完整的请求 {total.CacheRequests:N0} / {total.Requests:N0}；缺失或非法缓存字段不进入分母。";
}

internal sealed class MetricsStrip : Control
{
    private UsageTotals totals = UsageTotals.Empty;
    private CostSummary cost = CostSummary.Empty;
    private bool compact = true;
    private readonly HoverTip tooltip = new();
    private int hovered = -1;
    private bool TwoRows => Width < 1180;

    // UI Moments Odometer KPI roll + gliding hover spotlight.
    private const double RollDurationSeconds = 0.22;
    private bool hasPresentedData;
    private double rollElapsed = RollDurationSeconds;
    private decimal fromTotal, curTotal, fromUsd, curUsd, fromRequests, curRequests;
    private decimal? fromCache, curCache;
    private string[]? fromDisplayValues;
    private string[]? targetDisplayValues;
    private int[] rollDirections = [1, 1, 1, 1];
    private readonly UiSpring numberMotion;
    private readonly SpringValue hoverSpotX = new(0, response: .16, tolerance: .15, damping: .84);
    private readonly SpringValue hoverSpotAlpha = new(0, response: .15, tolerance: .01);
    private bool hoverSpotReady;
    private readonly UiSpring hoverMotion;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Professional { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CardGrid { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool DetailRow { get; set; }
    internal float RenderedValuePointSize { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public UsageTotals Totals { get => totals; set { totals = value; Describe(); } }

    private string[] FormatDisplayValues(UsageTotals t, CostSummary c, bool abbreviated) =>
        [UsageDisplay.Tokens(t.Total, abbreviated), c.Display,
            t.CachePercent is decimal rate ? rate.ToString("F2") + "%" : "—", UsageDisplay.Number(t.Requests, abbreviated)];

    public void SetPresentation(bool compact, CostSummary cost)
    {
        bool formatChanged = this.compact != compact;
        var previousCost = this.cost;
        string[]? previous = targetDisplayValues;
        string[] next = FormatDisplayValues(totals, cost, compact);
        targetDisplayValues = next;
        this.compact = compact; this.cost = cost; hovered = -1; hoverSpotReady = false; hoverSpotAlpha.Snap(0); hoverMotion.Finish(); Describe();
        if (numberMotion.Running && !formatChanged && previous is not null && previous.SequenceEqual(next))
        { Invalidate(); return; }
        if (numberMotion.Running && previous is not null && fromDisplayValues is { } origin)
        {
            string[] intermediate = [UsageDisplay.Tokens(curTotal, compact),
                ((curUsd is > 0 and < .01m ? "<$0.01" : "$" + curUsd.ToString("N2", System.Globalization.CultureInfo.InvariantCulture))
                    + (previousCost.Unpriced > 0 ? " *" : "")),
                curCache is decimal r ? r.ToString("F2") + "%" : "—", UsageDisplay.Number(curRequests, compact)];
            previous = previous.Select((value, i) => ProfessionalSummary.CanRoll(origin[i], value) ? intermediate[i] : value).ToArray();
        }
        if (!hasPresentedData || formatChanged || !Professional || !numberMotion.CanAnimate || previous is null
            || !previous.Zip(next, ProfessionalSummary.CanRoll).Any(roll => roll))
        {
            SnapDisplayValues();
            hasPresentedData = true;
            numberMotion.Finish();
            Invalidate();
            return;
        }
        // Mid-flight retarget: roll smoothly along the sign of change for each KPI column.
        rollDirections =
        [
            totals.Total >= curTotal ? 1 : -1,
            cost.Usd >= curUsd ? 1 : -1,
            (totals.CachePercent ?? 0m) >= (curCache ?? 0m) ? 1 : -1,
            totals.Requests >= curRequests ? 1 : -1
        ];
        fromDisplayValues = previous;
        fromTotal = curTotal; fromUsd = curUsd; fromCache = curCache; fromRequests = curRequests;
        rollElapsed = 0;
        numberMotion.Start(true);
        Invalidate();
    }

    internal void RefreshTheme()
    {
        numberMotion.Finish();
        hoverSpotReady = false; hovered = -1; hoverSpotAlpha.Snap(0); hoverMotion.Finish();
    }

    private void SnapDisplayValues()
    {
        fromTotal = curTotal = totals.Total;
        fromUsd = curUsd = cost.Usd;
        fromCache = curCache = totals.CachePercent;
        fromRequests = curRequests = totals.Requests;
        fromDisplayValues = null;
        rollElapsed = RollDurationSeconds;
    }

    private bool StepNumbers(double seconds, bool immediate)
    {
        if (immediate)
        {
            SnapDisplayValues();
            Invalidate();
            return false;
        }
        rollElapsed += seconds;
        double progress = Math.Clamp(rollElapsed / RollDurationSeconds, 0, 1);
        double eased = FeelCurves.Decelerate(progress);
        if (progress >= 1)
        {
            SnapDisplayValues();
            Invalidate();
            return false;
        }
        decimal e = (decimal)eased;
        curTotal = Math.Round(fromTotal + (totals.Total - fromTotal) * e);
        curUsd = fromUsd + (cost.Usd - fromUsd) * e;
        curRequests = Math.Round(fromRequests + (totals.Requests - fromRequests) * e);
        curCache = fromCache.HasValue && totals.CachePercent.HasValue
            ? fromCache.Value + (totals.CachePercent.Value - fromCache.Value) * e
            : totals.CachePercent;
        Invalidate();
        return true;
    }

    private bool StepHover(double seconds, bool immediate)
    {
        bool moving = hoverSpotX.Advance(seconds, immediate) | hoverSpotAlpha.Advance(seconds, immediate);
        if (hoverSpotAlpha.Value == 0 && hoverSpotAlpha.Target == 0) hoverSpotReady = false;
        Invalidate();
        return moving;
    }

    private void RetargetHoverSpot(int item)
    {
        if (!Professional) return;
        float cell = Width / 4f;
        if (CardGrid)
        {
            // The fee opens subscription details; the other readings only have tooltips.
            hoverSpotAlpha.Retarget(item == 1 ? 1 : 0);
        }
        else if (item is >= 0 and < 4)
        {
            float targetX = item * cell + 3f;
            if (!hoverSpotReady || !UiMotion.Allowed) { hoverSpotX.Snap(targetX); hoverSpotReady = true; }
            else hoverSpotX.Retarget(targetX);
            hoverSpotAlpha.Retarget(1.0);
        }
        else
        {
            hoverSpotAlpha.Retarget(0.0);
        }
        hoverMotion.Start();
    }

    private SubscriptionCycleEvaluation[] subscriptions = [];
    private bool viewingSubscriptionCycle;
    internal event Action? CostCardClicked;
    internal string? SubscriptionBadgeText => subscriptions.Length == 0 ? null
        : subscriptions.Length == 1 ? subscriptions[0].BadgeText()
        : string.Join(" · ", subscriptions.Select(s => s.BadgeText()));

    internal void SetSubscription(SubscriptionCycleEvaluation? value, bool viewingThisCycle) =>
        SetSubscriptions(value is null ? [] : [value], viewingThisCycle);

    internal void SetSubscriptions(SubscriptionCycleEvaluation[] values, bool viewingThisCycle)
    {
        subscriptions = values ?? [];
        viewingSubscriptionCycle = viewingThisCycle;
        Describe();
        Invalidate();
    }

    private int HitColumn(Point pt)
    {
        if (CardGrid)
        {
            for (int i = 0; i < 4; i++)
                if (ProfessionalSummary.SidebarCell(ClientRectangle, i, subscriptions.Length > 0, DeviceDpi / 96f).Contains(pt)) return i;
            return -1;
        }
        return Math.Clamp(pt.X * 4 / Math.Max(1, Width), 0, 3);
    }

    private string CostCardTooltip()
    {
        string head = $"{cost.Display} · 费用估算（非账单）" + (cost.Unpriced > 0 ? $" · 未计价 {cost.Unpriced:N0} 次" : "");
        if (subscriptions.Length == 0)
            return $"{head}\n已计价 {cost.Priced:N0} 次\n点击配置会员订阅周期与回本倍数";
        string subLines = string.Join("\n", subscriptions.Select(s => s.CompactTooltipLine()));
        return $"{head}\n{subLines}\n点击查看会员回本与明细";
    }

    private void Describe()
    {
        string subDesc = subscriptions.Length > 0
            ? " " + string.Join(" ", subscriptions.Select(s => s.TooltipLine(viewingSubscriptionCycle && subscriptions.Length == 1) + "。"))
            : "";
        AccessibleDescription = $"总 Token {totals.Total:N0}；输入（含缓存）{totals.Input:N0}；缓存输入 {totals.Cached:N0}；缓存命中率 {totals.CachePercent?.ToString("F2") ?? "—"}%；输出（含推理）{totals.Output:N0}；推理 {totals.Reasoning:N0}；模型请求 {totals.Requests:N0}。缓存和推理已包含在对应总量内。{DashboardStyle.CacheDescription(totals)} 费用估算：{cost.Display}。{cost.Description}{subDesc}";
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
    }
    private RectangleF Cell(int index)
    {
        int row = TwoRows && index >= 4 ? 1 : 0;
        int columns = TwoRows ? row == 0 ? 4 : 3 : 7;
        int column = row == 1 ? index - 4 : index;
        float height = Height / (TwoRows ? 2f : 1f), width = Width / (float)columns;
        return new(column * width, row * height, width, height);
    }
    public MetricsStrip()
    {
        numberMotion = new(this, StepNumbers);
        hoverMotion = new(this, StepHover);
        DoubleBuffered = true; Height = 88; Dock = DockStyle.Fill; BackColor = DashboardStyle.Surface;
        AccessibleName = "筛选范围内的 Token、缓存命中率和费用汇总";
        Resize += (_, _) => { hovered = -1; hoverSpotReady = false; hoverSpotAlpha.Snap(0); hoverMotion.Finish(); Cursor = Cursors.Default; Invalidate(); };
        MouseLeave += (_, _) => { Cursor = Cursors.Default; if (hovered != -1) { hovered = -1; RetargetHoverSpot(-1); } };
        MouseClick += (_, e) =>
        {
            if (Professional && e.Button == MouseButtons.Left && HitColumn(e.Location) == 1)
                CostCardClicked?.Invoke();
        };
        MouseMove += (_, e) =>
        {
            if (Professional)
            {
                int item = HitColumn(e.Location);
                Cursor = item == 1 && CostCardClicked is not null ? Cursors.Hand : Cursors.Default;
                if (item == hovered) return; hovered = item;
                tooltip.SetToolTip(this, item switch
                {
                    1 => CostCardTooltip(),
                    2 => $"缓存输入 {totals.Cached:N0} Token\n缓存字段覆盖 {totals.CacheRequests:N0} / {totals.Requests:N0} 次",
                    3 => $"{totals.Requests:N0} 条本地完成用量记录"
                        + (totals.Requests > 0 ? $"\n均次 {UsageDisplay.Tokens(Math.Round(totals.Total / totals.Requests), compact)} Token" : "")
                        + "\n一次用户消息可能包含多次模型请求。",
                    _ => UsageDisplay.TokenTooltip(totals.Total, compact)
                        + $"\n输入 {UsageDisplay.Tokens(totals.Input, compact)} · 输出 {UsageDisplay.Tokens(totals.Output, compact)}"
                });
                RetargetHoverSpot(item);
                return;
            }
            int index = Enumerable.Range(0, 7).FirstOrDefault(i => Cell(i).Contains(e.Location), -1);
            if (index == hovered) return; hovered = index;
            decimal[] values = [totals.Total, totals.Input, totals.Cached, 0, totals.Output, totals.Reasoning];
            tooltip.SetToolTip(this, index < 0 ? "" : index == 6 ? Presentation.CostTip(cost) : index == 3
                ? Presentation.CacheTip(totals) : UsageDisplay.Tokens(values[index], compact) + " Token\n精确：" + values[index].ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
                    + (index == 0 && cost.ReviewRequests > 0 ? $"\n含审批 {UsageDisplay.Tokens(cost.ReviewTokens)}；免费 {UsageDisplay.Tokens(cost.FreeReviewTokens)}" : ""));
        };
    }
    protected override void Dispose(bool disposing) { if (disposing) { numberMotion.Dispose(); hoverMotion.Dispose(); tooltip.Dispose(); } base.Dispose(disposing); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Professional)
        {
            double progress = Math.Clamp(rollElapsed / RollDurationSeconds, 0, 1);
            var badges = subscriptions.Select(s => (s.BadgeText(), s.HasBrokenEven)).ToArray();
            if (CardGrid)
            {
                RenderedValuePointSize = ProfessionalSummary.PaintSidebar(e.Graphics, ClientRectangle, totals, cost, compact,
                    hovered, fromDisplayValues, progress, rollDirections, badges, Parent?.BackColor ?? DashboardStyle.Ground,
                    (float)hoverSpotAlpha.Value);
                return;
            }
            float spotAlpha = (float)Math.Clamp(hoverSpotAlpha.Value, 0, 1);
            RenderedValuePointSize = ProfessionalSummary.Paint(e.Graphics, ClientRectangle, totals, cost, compact, DetailRow,
                hovered, fromDisplayValues, progress, rollDirections,
                (float)hoverSpotX.Value, spotAlpha,
                badges, Parent?.BackColor ?? DashboardStyle.Ground);
            return;
        }
        base.OnPaint(e); var g = e.Graphics; g.Clear(DashboardStyle.Ground); FluentGeometry.Surface(g, ClientRectangle);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        string[] names = ["总 Token", "输入 · 含缓存", "缓存 · 输入子集", "缓存命中率", "输出 · 含推理", "推理 · 输出子集", "费用估算 · USD"];
        decimal[] values = [totals.Total, totals.Input, totals.Cached, 0, totals.Output, totals.Reasoning];
        using var labelFont = Presentation.TextFont(8.5f);
        using var muted = new SolidBrush(DashboardStyle.Muted); using var ink = new SolidBrush(DashboardStyle.Ink);
        using var accent = new SolidBrush(DashboardStyle.Accent); using var line = new Pen(DashboardStyle.Line);
        (string Value, string Unit)[] Parts(bool abbreviate) => Enumerable.Range(0, 7).Select(i =>
        {
            string n = i == 6 ? cost.Display : i == 3 ? totals.CachePercent is decimal pct ? pct.ToString("F2") + "%" : "—" : UsageDisplay.Tokens(values[i], abbreviate);
            return n.EndsWith(" 万") || n.EndsWith(" 亿") ? (n[..^2], n[^1..]) : (n, "");
        }).ToArray();
        var shortParts = Parts(true); var fullParts = Parts(false);
        var parts = compact ? shortParts : fullParts;
        // Fit both representations together so the format toggle cannot change typography.
        float valueTop = TwoRows ? 26 : 30, pointSize = 11;
        foreach (float candidate in new float[] { 20, 18, 16, 14, 12, 11 })
        {
            using var measured = Presentation.NumberFont(candidate);
            using var measuredUnit = Presentation.TextFont(Math.Max(9, candidate * .64f));
            if (Enumerable.Range(0, 7).All(i => new[] { shortParts[i], fullParts[i] }.All(part =>
                g.MeasureString(part.Value, measured).Width + (part.Unit.Length > 0 ? g.MeasureString(part.Unit, measuredUnit).Width + 4 : 0) <= Cell(i).Width - 30)
                && measured.GetHeight(g) <= Cell(i).Height - valueTop - 2)) { pointSize = candidate; break; }
        }
        RenderedValuePointSize = pointSize;
        using var fitted = Presentation.NumberFont(pointSize);
        using var unitFont = Presentation.TextFont(Math.Max(9, pointSize * .64f));
        float Ascent(Font font) => font.SizeInPoints * g.DpiY / 72 * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);
        if (TwoRows) g.DrawLine(line, 16, Height / 2f, Width - 16, Height / 2f);
        for (int i = 0; i < 7; i++)
        {
            var cell = Cell(i); float x = cell.X + 16;
            if (cell.X > 0) g.DrawLine(line, cell.X, cell.Y + 16, cell.X, cell.Bottom - 16);
            g.DrawString(names[i], labelFont, muted, x, cell.Y + 10);
            var brush = i is 0 or 3 or 6 ? accent : ink;
            g.DrawString(parts[i].Value, fitted, brush, x, cell.Y + valueTop, StringFormat.GenericTypographic);
            if (parts[i].Unit.Length > 0)
            {
                float w = g.MeasureString(parts[i].Value, fitted, PointF.Empty, StringFormat.GenericTypographic).Width;
                g.DrawString(parts[i].Unit, unitFont, muted, x + w + 4, cell.Y + valueTop + Ascent(fitted) - Ascent(unitFont), StringFormat.GenericTypographic);
            }
        }
    }

}

internal enum UsageSeries { Combined, Input, Output }

internal sealed partial class UsageTrend : Control
{
    private DailyUsage[] days = [];
    private UsageEntry[] entries = [];
    private UsageBucket[] rawBuckets = [], buckets = [];
    private ModelChartSeries[] modelSeries = [];
    private ModelChartStyle modelStyle;
    private (string Name, RectangleF Bounds)[] modelLegend = [];
    private (string Name, decimal Tokens)[] legendTotals = [];
    private RectangleF collapsedLegendBounds = RectangleF.Empty;
    private string collapsedLegendLabel = "";
    private string collapsedLegendTip = "";
    private bool hoveredCollapsedLegend;
    private string? hoveredModel;
    private decimal modelPeakInput, modelPeakOutput, modelPeakTotal;
    private decimal[] accumulatedTokens = [];
    private CostSummary[] accumulatedCosts = [];
    private decimal peakInput, peakOutput, peakTotal, totalOutput, totalTokens;
    private Bitmap? snapshot;
    private bool snapshotDirty;
    private bool marksCached;
    private readonly List<MarkLayer> markLayers = [];
    // Geometry, pens and brushes are prepared once per data/layout change. An animation frame
    // reuses the static axis/label bitmap and reads only the spring presentation coordinates.
    private sealed class MarkLayer(Color color, float stroke = 0, bool dashed = false) : IDisposable
    {
        internal readonly List<SpringBounds?> States = [];
        internal PointF? Origin;
        internal float Dots;
        internal bool LastDotOnly;
        internal bool Smooth { get; set; }
        private readonly SolidBrush brush = new(color);
        private readonly Pen? pen = stroke > 0 ? new Pen(color, stroke) { LineJoin = LineJoin.Round, DashStyle = dashed ? DashStyle.Dash : DashStyle.Solid } : null;
        private RectangleF[] rectangles = [];
        private PointF[] points = [];
        private PointF[] beziers = [];
        private float[] slopes = [], tangents = [];
        internal void Prepare()
        {
            if (pen is null) rectangles = new RectangleF[States.Count];
            else
            {
                int count = States.Count + 1; points = new PointF[count];
                if (Smooth) { beziers = new PointF[3 * count - 2]; slopes = new float[count]; tangents = new float[count]; }
            }
        }
        private void Stroke(Graphics graphics, int count)
        {
            if (count < 2) return;
            if (Smooth)
            {
                int length = SmoothCurve.Write(points.AsSpan(0, count), beziers, slopes, tangents);
                graphics.DrawBeziers(pen!, beziers.AsSpan(0, length));
            }
            else graphics.DrawLines(pen!, points.AsSpan(0, count));
        }
        internal void Paint(Graphics graphics)
        {
            // Batch same-colored bars and connected curves into one GDI+ call per layer.
            // Reuse arrays: hundreds of tiny interop calls were the remaining dense-plot cost.
            if (pen is null)
            {
                int count = 0;
                foreach (var state in States) if (state is not null && state.Value is var bounds && bounds.Width > 0 && bounds.Height > 0) rectangles[count++] = bounds;
                if (count > 0) graphics.FillRectangles(brush, rectangles.AsSpan(0, count));
                return;
            }
            int length = 0;
            var previousSmoothing = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (Origin is PointF origin) points[length++] = origin;
            foreach (var state in States)
            {
                if (state is null)
                {
                    Stroke(graphics, length);
                    length = 0; continue;
                }
                var bounds = state.Value;
                PointF point = bounds.Location;
                // Axes already show the new time bins; animate height while keeping time ordered.
                if (Smooth) point.X = state.TargetX;
                points[length++] = point;
                if (Dots > 0 && !LastDotOnly && bounds.Width > 0) graphics.FillEllipse(brush, point.X - Dots, point.Y - Dots, Dots * 2, Dots * 2);
            }
            Stroke(graphics, length);
            if (Dots > 0 && LastDotOnly && length > 0)
            { var last = points[length - 1]; graphics.FillEllipse(brush, last.X - Dots, last.Y - Dots, Dots * 2, Dots * 2); }
            graphics.SmoothingMode = previousSmoothing;
        }
        public void Dispose() { brush.Dispose(); pen?.Dispose(); }
    }
    private MarkLayer Layer(Color color, float stroke = 0, bool dashed = false)
    { var layer = new MarkLayer(color, stroke, dashed); markLayers.Add(layer); return layer; }
    private void ClearLayers() { foreach (var layer in markLayers) layer.Dispose(); markLayers.Clear(); }
    private readonly UiSpring transition;
    // UI Moments Scrub Wave inspired gliding hover band across time buckets (drawn over cached bitmap).
    private readonly SpringValue hoverBandX = new(0, response: .14, tolerance: .15, damping: .84);
    private readonly SpringValue hoverBandW = new(0, response: .14, tolerance: .15, damping: .86);
    private readonly SpringValue hoverBandAlpha = new(0, response: .14, tolerance: .01);
    private bool hoverBandReady;
    private readonly UiSpring hoverMotion;
    private readonly Dictionary<(long At, string Series), RectangleF> positions = [];
    private readonly Dictionary<(long At, string Series), SpringBounds> motionStates = [];
    private readonly List<(long At, string Series)> staleMarks = [];
    private bool pendingRetarget;
    private double waitingForPaint;
    internal int MotionFrames { get; private set; }
    internal bool AnimationRunning => transition.Running || SceneRunning;
    internal void RefreshTheme()
    {
        CancelScene(); transition.Finish();
        modelSeries = modelSeries.Select(m => m with { Color = ModelPalette.ForSeries(m.Name, ProjectSeries) }).ToArray();
        ClearHover(); InvalidateSnapshot();
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Professional { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HasActiveFilter { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool ProjectSeries { get; set; }
    private string SeriesNoun => ProjectSeries ? "项目" : "模型";
    private string SeriesDisplayLabel(string name) => ProjectSeries ? name : ModelChartSeries.Label(name);
    private bool layoutDirty = true;
    private RectangleF plotRectangle;
    private Rectangle animationArea;
    private float tokenAxisX, costAxisX, axisTextHeight, axisTitleY;
    private float tokenLegendWidth, costLegendWidth;
    private float layoutDpi;
    private HistorySettings settings = new();
    private readonly HoverTip tooltip = new();
    private int hovered = -1, bucketHours = -1;
    private bool cumulative, cumulativeCost, foldIdle;
    private HashSet<string> expandedGaps = [];
    private UsageSeries series;
    private string scope = "当前筛选";
    private static Color Green => DashboardStyle.Accent;
    private static Color Amber => DashboardStyle.Warning;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Cumulative { get => cumulative; set { if (cumulative == value) return; cumulative = value; RefreshPresentation(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CumulativeCost { get => cumulativeCost; set { if (cumulativeCost == value) return; cumulativeCost = value; RefreshPresentation(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public UsageSeries Series { get => series; set { if (series == value) return; series = value; RefreshPresentation(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Scope { get => scope; set { if (scope == value) return; scope = value; RefreshPresentation(false); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int BucketHours { get => bucketHours; set { if (bucketHours == value) return; bucketHours = value; BuildData(); } }
    private int Hours => UsageTimeline.ResolveHours(days.Length, bucketHours);
    internal int DisplayedBuckets => buckets.Length;
    internal int FoldedDates => buckets.Sum(b => b.FoldedDays);
    internal ModelChartStyle ModelStyle => modelStyle;
    internal ModelChartSeries[] AlignedModels => modelSeries;
    internal DateTimeOffset[] DisplayedStarts => buckets.Select(b => b.Start).ToArray();
    public event Action<string>? DaySelected;
    public event Action<string>? GapSelected;
    public event Action? LegendSelectRequested;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CollapseMinorLegend { get; set; } = true;
    public UsageTrend()
    {
        DoubleBuffered = true; Dock = DockStyle.Fill; BackColor = DashboardStyle.Ground;
        InitializeInteraction();
        transition = new(this, (seconds, immediate) =>
        {
            bool moving = false;
            foreach (var mark in motionStates.Values) moving |= mark.Advance(seconds, immediate);
            if (!immediate) MotionFrames++;
            waitingForPaint += seconds;
            if (!animationArea.IsEmpty) Invalidate(animationArea); else Invalidate();
            return !immediate && (pendingRetarget && waitingForPaint < .12 || moving);
        });
        hoverMotion = new(this, (seconds, immediate) =>
        {
            bool moving = hoverBandX.Advance(seconds, immediate)
                | hoverBandW.Advance(seconds, immediate)
                | hoverBandAlpha.Advance(seconds, immediate);
            if (hoverBandAlpha.Value == 0 && hoverBandAlpha.Target == 0) hoverBandReady = false;
            if (!animationArea.IsEmpty) Invalidate(animationArea); else Invalidate();
            return moving;
        });
        AccessibleName = "输入与输出趋势；支持按天或按小时分组，明细表保留日总量";
        Resize += (_, _) => { positions.Clear(); motionStates.Clear(); transition.Finish(); ClearHover(); InvalidateSnapshot(keepLastFrame: true); };
        DpiChangedAfterParent += (_, _) => { CancelScene(); transition.Finish(); positions.Clear(); motionStates.Clear(); ClearHover(); InvalidateSnapshot(); };
        MouseMove += (_, e) =>
        {
            if (!collapsedLegendBounds.IsEmpty && collapsedLegendBounds.Contains(e.Location))
            {
                if (!hoveredCollapsedLegend)
                {
                    hovered = -1; hoveredModel = null; hoveredCollapsedLegend = true;
                    RetargetHoverBand(-1);
                    Cursor = ProjectSeries ? Cursors.Default : Cursors.Hand;
                    tooltip.SetToolTip(this, collapsedLegendTip);
                    Invalidate();
                }
                return;
            }
            if (hoveredCollapsedLegend)
            {
                hoveredCollapsedLegend = false;
                Cursor = days.Length > 1 ? Cursors.Hand : Cursors.Default;
                tooltip.Dismiss(); tooltip.SetToolTip(this, "");
                Invalidate();
            }
            var plot = PlotBounds();
            int index = plot.Contains(e.Location) && buckets.Length > 0
                ? Math.Min(buckets.Length - 1, (int)((e.X - plot.Left) * buckets.Length / Math.Max(1, plot.Width))) : -1;
            if (index >= 0 && modelStyle != ModelChartStyle.Lines) index = SpanAt(index).Peak;
            string? model = ModelAt(index, e.Y);
            if (index == hovered && model == hoveredModel) return;
            hovered = index; hoveredModel = model; tooltip.SetToolTip(this, HoverText(index, model));
            RetargetHoverBand(index);
        };
        MouseLeave += (_, _) => { ClearHover(fadeOut: true); };
        MouseClick += (_, e) =>
        {
            if (!collapsedLegendBounds.IsEmpty && collapsedLegendBounds.Contains(e.Location))
            {
                if (!ProjectSeries) LegendSelectRequested?.Invoke();
                return;
            }
            if (hovered < 0 || hovered >= buckets.Length) return;
            if (buckets[hovered].FoldedDays > 0) GapSelected?.Invoke(buckets[hovered].GapKey);
            else if (days.Length > 1) DaySelected?.Invoke(buckets[hovered].Start.ToString("yyyy-MM-dd"));
        };
    }
    private void RetargetHoverBand(int index)
    {
        if (index >= 0 && index < buckets.Length && buckets[index].FoldedDays == 0)
        {
            var plot = PlotBounds();
            float slot = plot.Width / Math.Max(1, buckets.Length);
            var span = SpanAt(index);
            float tx = plot.Left + span.First * slot;
            float tw = Math.Max(3f, (span.Last - span.First + 1) * slot);
            if (!hoverBandReady || !UiMotion.Allowed) { hoverBandX.Snap(tx); hoverBandW.Snap(tw); hoverBandReady = true; }
            else { hoverBandX.Retarget(tx); hoverBandW.Retarget(tw); }
            hoverBandAlpha.Retarget(1.0);
        }
        else
        {
            hoverBandAlpha.Retarget(0.0);
        }
        hoverMotion.Start();
    }

    private void ClearHover(bool fadeOut = false)
    {
        hovered = -1; hoveredModel = null; hoveredCollapsedLegend = false; tooltip.Dismiss(); tooltip.SetToolTip(this, "");
        if (fadeOut && hoverBandAlpha.Value > 0.02 && UiMotion.Allowed && IsHandleCreated && Visible)
        {
            hoverBandAlpha.Retarget(0.0);
            hoverMotion.Start(true);
        }
        else
        {
            hoverBandReady = false;
            hoverBandAlpha.Snap(0.0);
            hoverMotion.Finish();
            Invalidate();
        }
    }
    private string? ModelAt(int index, float y)
    {
        if (modelStyle == ModelChartStyle.Single || index < 0 || index >= buckets.Length || buckets[index].FoldedDays > 0) return null;
        var plot = PlotBounds(); var (step, count) = UsageDisplay.AxisScale(Peak); decimal max = step * count;
        decimal value = (decimal)((plot.Bottom - y) / plot.Height) * max, sum = 0;
        if (modelStyle == ModelChartStyle.Stacked)
        {
            foreach (var model in modelSeries)
            { decimal amount = ModelChartSeries.Value(model.Buckets[index], Series); sum += amount; if (amount > 0 && value >= sum - amount && value <= sum) return model.Name; }
        }
        else
        {
            ModelChartSeries? nearest = null; decimal distance = decimal.MaxValue;
            foreach (var candidate in modelSeries)
            { decimal d = Math.Abs(ModelChartSeries.Value(candidate.Buckets[index], Series) - value); if (d < distance) { nearest = candidate; distance = d; } }
            if (nearest is not null && distance / max * (decimal)plot.Height < 12) return nearest.Name;
        }
        return null;
    }
    internal string HoverText(int index, string? model = null)
    {
        if (index < 0 || index >= buckets.Length) return "";
        var b = buckets[index]; var total = b.Totals;
        var span = SpanAt(index);
        if (span.First != span.Last && modelStyle != ModelChartStyle.Lines)
        {
            decimal sum = 0; long requests = 0;
            for (int i = span.First; i <= span.Last; i++) { sum += ModelChartSeries.Value(buckets[i].Totals, Series); requests += buckets[i].Totals.Requests; }
            return Presentation.ShortTip($"{buckets[span.First].Start:MM-dd HH:mm} — {buckets[span.Last].End:MM-dd HH:mm}\n峰值 {b.Start:MM-dd HH:mm} · {UsageDisplay.Tokens(ModelChartSeries.Value(total, Series))} Token\n时段合计 {UsageDisplay.Tokens(sum)} · {requests:N0} 次");
        }
        if (b.FoldedDays > 0) return $"{b.Start:yyyy-MM-dd} — {b.End.AddDays(-1):yyyy-MM-dd}\n已折叠 {b.FoldedDays} 天无请求空档\n点击展开；前后日期与统计保持不变";
        string label = Hours == 0 ? b.Start.ToString("yyyy-MM-dd") : $"{b.Start:yyyy-MM-dd HH:mm} — {b.End:MM-dd HH:mm}";
        if (modelStyle != ModelChartStyle.Single)
        {
            decimal sum = ModelChartSeries.Value(total, Series);
            string Item((string Name, decimal Value) row) => $"{SeriesDisplayLabel(row.Name)} {UsageDisplay.Tokens(row.Value)} ({(sum > 0 ? 100 * row.Value / sum : 0):0.#}%)";
            string coverage = Cumulative || CumulativeCost
                ? (Cumulative ? "累计 " + UsageDisplay.Tokens(accumulatedTokens[index]) + " Token" : "") + (CumulativeCost ? (Cumulative ? " · 费用 " : "累计费用 ") + accumulatedCosts[index].Display : "")
                : $"{total.Requests:N0} 次请求";
            if (model is not null && modelSeries.FirstOrDefault(m => m.Name == model) is { } selectedModel)
                return Presentation.ShortTip($"{label}\n{Item((model, ModelChartSeries.Value(selectedModel.Buckets[index], Series)))}\n时段合计 {UsageDisplay.Tokens(sum)} · {coverage}");
            var rows = modelSeries.Select(m => (m.Name, Value: ModelChartSeries.Value(m.Buckets[index], Series))).Where(m => m.Value > 0).OrderByDescending(m => m.Value).ToArray();
            string firstRow = rows.Length > 0 ? Item(rows[0]) : total.Requests == 0 ? "无本地请求记录" : Series switch
            {
                UsageSeries.Input => "输入 0 Token", UsageSeries.Output => "输出 0 Token", _ => "用量 0 Token"
            };
            return Presentation.ShortTip($"{label} · 合计 {UsageDisplay.Tokens(sum)}\n{firstRow}\n"
                + (rows.Length > 1 ? Item(rows[1]) + (rows.Length > 2 ? $" · 另 {rows.Length - 2} 个{SeriesNoun}" : "") : coverage));
        }
        string last = Cumulative ? $"范围内累计 {UsageDisplay.Tokens(CumulativeTotals()[index])} Token" : $"{total.Requests:N0} 次请求 · 缓存 {total.CachePercent?.ToString("F2") ?? "—"}%";
        if (CumulativeCost) last = (Cumulative ? last + " · " : "累计 ") + "费用 " + CumulativeCosts()[index].Display;
        return Presentation.ShortTip($"{label}\n分时 {UsageDisplay.Tokens(total.Total)} · 输入 {UsageDisplay.Tokens(total.Input)} / 输出 {UsageDisplay.Tokens(total.Output)}\n{last}");
    }
    internal decimal[] CumulativeTotals() => accumulatedTokens;
    internal CostSummary[] CumulativeCosts() => accumulatedCosts;
    public void SetDays(DailyUsage[] value, UsageEntry[]? source = null, HistorySettings? prices = null, ModelChartStyle style = ModelChartStyle.Single)
    {
        if (ReferenceEquals(value, days) && ReferenceEquals(source, entries) && ReferenceEquals(prices, settings) && style == modelStyle) return;
        bool presentationOnly = ReferenceEquals(value, days) && ReferenceEquals(source, entries) && ReferenceEquals(prices, settings);
        bool reuseAlignedModels = modelStyle != ModelChartStyle.Single && style != ModelChartStyle.Single;
        days = value; entries = source ?? []; settings = prices ?? new(); modelStyle = style;
        if (presentationOnly)
        {
            if (style != ModelChartStyle.Single && !modelsAvailable)
            {
                rawBuckets = UsageTimeline.AddModels(rawBuckets, entries, Hours, settings);
                modelNames = ModelOrder.Names(entries, settings.SplitModelByEffort).ToArray(); modelsAvailable = true;
                buckets = UsageTimeline.Fold(rawBuckets, foldIdle, expandedGaps);
            }
            if (reuseAlignedModels) RefreshPresentation(); else RebuildSeries(true);
        }
        else BuildData();
    }
    // Worker-built immutable bins avoid parsing, grouping or pricing on the window thread.
    internal void SetPreparedDays(DailyUsage[] value, UsageEntry[] source, HistorySettings prices,
        ModelChartStyle style, int requestedHours, UsageBucket[] prepared, string[] names)
    {
        days = value; entries = source; settings = prices; modelStyle = style; bucketHours = requestedHours;
        modelsAvailable = style != ModelChartStyle.Single; modelNames = names; rawBuckets = prepared;
        ProjectData();
    }
    public void SetFolding(bool enabled, IReadOnlySet<string> expanded)
    {
        if (foldIdle == enabled && expandedGaps.SetEquals(expanded)) return;
        foldIdle = enabled; expandedGaps = new HashSet<string>(expanded); ProjectData();
    }
    private void BuildData()
    {
        modelsAvailable = modelStyle != ModelChartStyle.Single;
        rawBuckets = UsageTimeline.Build(days, entries, bucketHours, settings, byModel: modelsAvailable);
        modelNames = modelsAvailable ? ModelOrder.Names(entries, settings.SplitModelByEffort).ToArray() : [];
        ProjectData();
    }
    private void ProjectData()
    {
        buckets = UsageTimeline.Fold(rawBuckets, foldIdle, expandedGaps);
        accumulatedTokens = new decimal[buckets.Length]; accumulatedCosts = new CostSummary[buckets.Length];
        decimal tokens = 0; var cost = CostSummary.Empty; totalOutput = 0;
        for (int i = 0; i < buckets.Length; i++)
        {
            tokens += buckets[i].Totals.Total; cost = cost.Plus(buckets[i].Cost);
            accumulatedTokens[i] = tokens; accumulatedCosts[i] = cost; totalOutput += buckets[i].Totals.Output;
        }
        totalTokens = tokens; RebuildSeries(true);
    }
    private void RefreshPresentation(bool animate = true)
    {
        // Keep motion for cumulative and dense charts without interpolating statistics
        // or stroking every historical point on each frame. Existing scene capture
        // also makes rapid reversals continue from the currently blended picture.
        bool sceneBlend = Cumulative || CumulativeCost || buckets.Length > 400
            || buckets.Length * Math.Max(2, modelSeries.Length) > 1200 || SceneRunning;
        bool ownScene = animate && sceneBlend && !scenePending;
        if (ownScene) BeginSceneChange();
        ClearHover(); Cursor = days.Length > 1 ? Cursors.Hand : Cursors.Default;
        var cost = accumulatedCosts.LastOrDefault() ?? CostSummary.Empty;
        AccessibleDescription = $"左轴{(modelStyle == ModelChartStyle.Lines ? "曲线" : "柱状图")}为{(Series == UsageSeries.Output ? "输出" : Series == UsageSeries.Input ? "输入" : "输入与输出")}分时用量。"
            + (Cumulative ? "右轴绿线平滑连接桶末累计 Token 数据点，连接为视觉插值，不表示桶内精确发生时间。" : "") + (CumulativeCost ? $"右轴橙色虚线平滑连接桶末累计费用估算 USD；{cost.Description}" : "")
            + $" {Scope}；{(Hours == 0 ? "每天" : "每 " + Hours + " 小时")}一组；北京时间；{buckets.Length} 个显示时间段；折叠 {FoldedDates} 天空档，前后日期未合并。总量按输入加输出，缓存和推理为子集。";
        if (modelStyle != ModelChartStyle.Single) AccessibleDescription += $" {SeriesNoun}{(modelStyle == ModelChartStyle.Stacked ? "堆叠柱状图，柱高为实际总量" : "对比曲线，共用时间轴和 Token 刻度")}；{SeriesNoun}颜色固定。" + string.Join("、", modelSeries.Select(m => m.Name));
        if (animate)
        {
            pendingRetarget = true; waitingForPaint = 0;
            transition.Start(!scenePending && !sceneBlend && positions.Count > 0
                && buckets.Length <= 400 && buckets.Length * Math.Max(2, modelSeries.Length) <= 1200);
        }
        // Binding the scope and then changing views can both occur before WM_PAINT.
        // Reuse only a complete, same-sized raster; the next paint still builds the new target.
        InvalidateSnapshot(keepLastFrame: marksCached && snapshot?.Size == ClientSize);
        if (ownScene) CommitSceneChange();
    }
    private void InvalidateSnapshot(bool keepLastFrame = false)
    {
        // A navigation can resize twice before WM_PAINT. Its asynchronous commit still
        // needs the last painted plot as the origin of the next scene transition.
        snapshotDirty = keepLastFrame && snapshot is not null;
        if (!snapshotDirty) { snapshot?.Dispose(); snapshot = null; }
        renderSpans = []; sampleForBucket = []; layoutDirty = true; Invalidate();
    }
    protected override void Dispose(bool disposing)
    { if (disposing) { transition.Dispose(); hoverMotion.Dispose(); sceneTransition.Dispose(); previousScene?.Dispose(); sceneAttributes.Dispose(); snapshot?.Dispose(); ClearLayers(); tooltip.Dispose(); } base.Dispose(disposing); }
    internal RectangleF PlotRectangle => PlotBounds();
    private RectangleF PlotBounds(Graphics? canvas = null)
    {
        if (!layoutDirty && (canvas is null || canvas.DpiY == layoutDpi)) return plotRectangle;
        using var controlGraphics = canvas is null ? CreateGraphics() : null;
        var graphics = canvas ?? controlGraphics!;
        layoutDpi = graphics.DpiY;
        using var font = Presentation.TextFont(8.5f);
        float WidthOf(string text) => (float)Math.Ceiling(graphics.MeasureString(text, font).Width);
        axisTextHeight = (float)Math.Ceiling(font.GetHeight(graphics));
        float left, tokenWidth, usdWidth;
        if (Professional)
        {
            // All three dashboard pages share a grid. Reserve the axis columns
            // even when the corresponding line is hidden or a filter has no rows.
            tokenWidth = Math.Max(WidthOf("99999万"), WidthOf("9.9E+28"));
            usdWidth = WidthOf("$99999999");
            left = Math.Max(62, tokenWidth + 16);
        }
        else
        {
            var (leftStep, leftCount) = UsageDisplay.AxisScale(Peak);
            float leftWidth = Enumerable.Range(0, leftCount + 1).Max(i => WidthOf(TokenTick(leftStep * i, Peak)));
            left = Math.Clamp(leftWidth + 28, 62, 94);
            var (tokenStep, tokenCount) = UsageDisplay.AxisScale(totalTokens);
            var (usdStep, usdCount) = MoneyScale(accumulatedCosts.LastOrDefault()?.Usd ?? 0);
            tokenWidth = Cumulative ? Math.Max(WidthOf("Token"), Enumerable.Range(0, tokenCount + 1).Max(i => WidthOf(TokenTick(tokenStep * i, totalTokens)))) : 0;
            usdWidth = CumulativeCost ? Math.Max(WidthOf("USD *"), Enumerable.Range(0, usdCount + 1).Max(i => WidthOf(Money(usdStep * i)))) : 0;
        }
        float tokenColumn = tokenWidth > 0 ? tokenWidth + 8 : 0;
        float right = Math.Max(24, tokenColumn + (usdWidth > 0 ? usdWidth + 8 : 0) + 14);
        tokenLegendWidth = Cumulative ? Math.Max(130, WidthOf("累计 Token") + 36) : 0;
        costLegendWidth = CumulativeCost ? Math.Max(135, WidthOf("累计费用 · USD") + 36) : 0;
        int legendRowHeight = Math.Max(18, (int)axisTextHeight + 2);
        float gap = (float)Math.Ceiling(4 * layoutDpi / 96);
        bool hasRightAxis = Professional || Cumulative || CumulativeCost;
        // The highest tick is centered on plotTop. Leave a full line and two gaps
        // between that tick and the legend for the Token / USD headings.
        float baseTop = 8 + legendRowHeight + gap + axisTextHeight / 2
            + (hasRightAxis ? axisTextHeight + gap : 0);
        // Leave room for the axes and at least 100 pixels of marks even on short charts.
        int maxRows = Professional ? 1 : Math.Clamp(1 + (int)Math.Floor((Height - baseTop - 42f - 100f) / legendRowHeight), 1, 3);
        int rows = LayoutLegend(maxRows, legendRowHeight, WidthOf);
        float plotTop = baseTop + Math.Max(0, rows - 1) * legendRowHeight;
        axisTitleY = plotTop - axisTextHeight * 1.5f - gap;
        var nextPlot = new RectangleF(left, plotTop, Math.Max(1, Width - left - right), Math.Max(1, Height - plotTop - 42f));
        animationArea = Rectangle.Inflate(Rectangle.Ceiling(plotRectangle.IsEmpty ? nextPlot : RectangleF.Union(plotRectangle, nextPlot)), 4, 4);
        plotRectangle = nextPlot;
        tokenAxisX = plotRectangle.Right + 8; costAxisX = tokenAxisX + tokenColumn;
        layoutDirty = false; return plotRectangle;
    }
    private int LayoutLegend(int maxRows, int rowHeight, Func<string, float> widthOf)
    {
        modelLegend = [];
        collapsedLegendBounds = RectangleF.Empty;
        collapsedLegendLabel = collapsedLegendTip = "";
        if (legendTotals.Length == 0) return 0;

        decimal total = legendTotals.Sum(entry => entry.Tokens);
        bool IsMinor((string Name, decimal Tokens) entry) => entry.Tokens * 100m < total;
        int minorCount = CollapseMinorLegend ? legendTotals.Count(IsMinor) : 0;
        bool foldMinor = minorCount >= 2 && minorCount < legendTotals.Length;
        var candidates = foldMinor ? legendTotals.Where(entry => !IsMinor(entry)).ToArray() : legendTotals;
        var hidden = foldMinor ? legendTotals.Where(IsMinor).ToList() : [];
        var placed = new List<(string Name, RectangleF Bounds)>();
        const float left = 21;
        int row = 0;
        float x = left;
        float overlays = tokenLegendWidth + costLegendWidth;
        float RowEnd() => Width - (row == 0 && overlays > 0 ? overlays + 26 : 20);
        bool Fit(float width)
        {
            if (x + width <= RowEnd()) return true;
            if (row + 1 < maxRows && (x > left || row == 0 && RowEnd() - x < 80))
            {
                row++;
                x = left;
            }
            // An individually long name can take a complete available row and ellipsize.
            return x == left && RowEnd() - left >= 26;
        }
        foreach (var entry in candidates)
        {
            float width = widthOf(SeriesDisplayLabel(entry.Name)) + 26;
            if (!Fit(width)) break;
            var rect = new RectangleF(x, 8 + row * rowHeight, Math.Min(width, RowEnd() - x), rowHeight);
            placed.Add((entry.Name, rect));
            x = rect.Right;
        }
        if (placed.Count < candidates.Length) hidden.AddRange(candidates.Skip(placed.Count));
        if (hidden.Count > 0)
        {
            bool minorOnly = foldMinor && placed.Count == candidates.Length;
            float pillWidth;
            while (true)
            {
                collapsedLegendLabel = minorOnly ? $"+{hidden.Count} 个 <1% {SeriesNoun}" : $"另 {hidden.Count} 个{SeriesNoun}";
                pillWidth = widthOf(collapsedLegendLabel) + 26;
                if (Fit(pillWidth) || placed.Count == 0) break;
                var (lastName, lastBounds) = placed[^1];
                float spaceForName = RowEnd() - pillWidth - lastBounds.X;
                // A short chart may have a single legend row. Share it with the disclosure
                // rather than dropping a long leading name that still fits with an ellipsis.
                if (lastBounds.X == left && spaceForName >= widthOf("WWW…") + 26)
                {
                    lastBounds.Width = spaceForName;
                    placed[^1] = (lastName, lastBounds);
                    x = lastBounds.Right;
                    break;
                }
                x = lastBounds.X;
                hidden.Add(candidates[placed.Count - 1]);
                placed.RemoveAt(placed.Count - 1);
                minorOnly = false;
            }
            if (RowEnd() - x >= 26)
                collapsedLegendBounds = new RectangleF(x, 8 + row * rowHeight, Math.Min(pillWidth, RowEnd() - x), rowHeight);
            decimal share = total > 0 ? 100m * hidden.Sum(entry => entry.Tokens) / total : 0;
            string preview = string.Join("、", hidden.OrderByDescending(entry => entry.Tokens).Take(5).Select(entry =>
                total > 0 ? $"{SeriesDisplayLabel(entry.Name)}({100m * entry.Tokens / total:0.##}%)" : SeriesDisplayLabel(entry.Name)));
            if (hidden.Count > 5) preview += $" 等 {hidden.Count} 个";
            collapsedLegendTip = Presentation.ShortTip($"已折叠 {hidden.Count} 个{(minorOnly ? "低占比" : "")}{SeriesNoun}图例（共 {share:0.##}%）\n{preview}"
                + (ProjectSeries ? "" : "\n点击可勾选图表中显示的模型"));
        }
        modelLegend = placed.ToArray();
        return row + 1;
    }
    private decimal Peak => modelStyle == ModelChartStyle.Lines
        ? Series == UsageSeries.Output ? modelPeakOutput : Series == UsageSeries.Input ? modelPeakInput : modelPeakTotal
        : Series == UsageSeries.Output ? peakOutput : Series == UsageSeries.Input ? peakInput : peakTotal;
    internal (decimal Distribution, decimal Cumulative) ScaleMaxima()
    {
        var (step, count) = UsageDisplay.AxisScale(Peak);
        var (sumStep, sumCount) = UsageDisplay.AxisScale(totalTokens);
        return (step * count, sumStep * sumCount);
    }
    private static (decimal Step, int Count) MoneyScale(decimal maximum)
    {
        if (maximum <= 0) return (.01m, 1);
        decimal target = maximum / 4, power = 1;
        while (power * 10 <= target) power *= 10;
        while (power > target && power > .00000001m) power /= 10;
        decimal step = new[] { 1m, 2m, 2.5m, 5m, 10m }.Select(n => n * power).First(n => n >= target);
        return (step, Math.Max(1, (int)Math.Ceiling(maximum / step)));
    }
    private static string TokenTick(decimal value, decimal maximum) => value >= 10_000_000_000_000m
        ? value.ToString("0.#E+0", System.Globalization.CultureInfo.InvariantCulture) : UsageDisplay.Axis(value, maximum);
    private static string Money(decimal value) => "$" + value.ToString(value >= 100_000_000m || value is > 0 and < .000001m
        ? "0.#E+0" : "0.######", System.Globalization.CultureInfo.InvariantCulture);
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        PaintScene(e.Graphics);
    }
    private void PaintScene(Graphics canvas)
    {
        if (Width <= 0 || Height <= 0) return;
        if (snapshot is null || snapshotDirty)
        {
            snapshot?.Dispose(); snapshotDirty = false;
            marksCached = false;
            ClearLayers();
            snapshot = new Bitmap(Width, Height); snapshot.SetResolution(canvas.DpiX, canvas.DpiY);
            using var graphics = Graphics.FromImage(snapshot); PaintChart(graphics);
            foreach (var layer in markLayers) layer.Prepare();
            pendingRetarget = false;
            staleMarks.Clear();
            foreach (var key in motionStates.Keys) if (!positions.ContainsKey(key)) staleMarks.Add(key);
            foreach (var key in staleMarks) motionStates.Remove(key);
        }
        DrawCachedScene(canvas, snapshot, presented: true);
    }
    private void DrawCachedScene(Graphics canvas, Bitmap rendered, bool presented)
    {
        // Reuse the complete settled plot, including cumulative curves. Only an active
        // transition paints moving marks; pointer hover never re-strokes dense geometry.
        if (!transition.Running && !marksCached)
        {
            using var graphics = Graphics.FromImage(rendered);
            foreach (var layer in markLayers) layer.Paint(graphics);
            marksCached = true;
        }
        canvas.DrawImageUnscaled(rendered, Point.Empty);
        canvas.SmoothingMode = Professional ? SmoothingMode.Default : SmoothingMode.AntiAlias;
        if (!marksCached) foreach (var layer in markLayers) layer.Paint(canvas);
        PaintPreviousScene(canvas, rendered.Size, presented);
        float bandAlpha = (float)Math.Clamp(hoverBandAlpha.Value, 0, 1);
        if (bandAlpha > 0.02f && buckets.Length > 0)
        {
            var plot = PlotBounds();
            float bx = (float)hoverBandX.Value;
            float bw = Math.Max(2f, (float)hoverBandW.Value);
            int fillAlpha = (int)Math.Round((DashboardStyle.IsDark ? 22 : 14) * bandAlpha);
            int capAlpha = (int)Math.Round((DashboardStyle.IsDark ? 160 : 120) * bandAlpha);
            using var highlight = new SolidBrush(Color.FromArgb(fillAlpha, DashboardStyle.Accent));
            canvas.FillRectangle(highlight, bx, plot.Top, bw, plot.Height);
            using var cap = new SolidBrush(Color.FromArgb(capAlpha, DashboardStyle.Accent));
            canvas.FillRectangle(cap, bx, plot.Top, bw, 2f);
        }
    }
    private void PaintChart(Graphics g)
    {
        g.Clear(Professional ? Parent?.BackColor ?? DashboardStyle.Ground : DashboardStyle.Ground);
        if (!Professional) FluentGeometry.Surface(g, ClientRectangle);
        positions.Clear();
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var font = Presentation.TextFont(8.5f);
        using var title = Presentation.BoldTextFont(10.5f);
        using var ink = new SolidBrush(DashboardStyle.Ink); using var muted = new SolidBrush(DashboardStyle.Muted);
        using var input = new SolidBrush(DashboardStyle.Input); using var output = new SolidBrush(DashboardStyle.Output);
        using var green = new SolidBrush(Green); using var amber = new SolidBrush(Amber); using var pen = new Pen(DashboardStyle.Line);
        float legendTextY = 8f;
        float legendDotY = legendTextY + (font.GetHeight(g) - 8f) / 2f;
        float legendLineY = legendTextY + font.GetHeight(g) / 2f;
        var plot = PlotBounds(g);
        renderSpans = ChartSampling.Bars(buckets, plot.Width, Series);
        sampleForBucket = new int[buckets.Length];
        for (int sample = 0; sample < renderSpans.Length; sample++)
            for (int i = renderSpans[sample].First; i <= renderSpans[sample].Last; i++) sampleForBucket[i] = sample;
        using var trim = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        bool showInput = modelStyle == ModelChartStyle.Single && Series != UsageSeries.Output;
        bool showOutput = modelStyle == ModelChartStyle.Single && Series != UsageSeries.Input;
        decimal share = totalTokens > 0 ? 100 * totalOutput / totalTokens : 0;
        string inputText = "输入（含缓存）", outputText = Series == UsageSeries.Combined ? $"输出 · {share:0.##}%" : "输出";
        float KeyWidth(bool shown, string text) => shown ? g.MeasureString(text, font).Width + 26 : 0;
        float legendWidth = tokenLegendWidth + costLegendWidth + KeyWidth(showInput, inputText) + KeyWidth(showOutput, outputText);
        if (legendWidth + 32 > Width)
        {
            inputText = "输入"; outputText = "输出";
            legendWidth = tokenLegendWidth + costLegendWidth + KeyWidth(showInput, inputText) + KeyWidth(showOutput, outputText);
        }
        if (modelStyle == ModelChartStyle.Single)
        {
            if (!string.IsNullOrWhiteSpace(Scope) && Scope != "当前筛选")
                g.DrawString(Scope, font, muted, new RectangleF(20, legendTextY, Math.Max(1, Width - legendWidth - 40), 20), trim);
        }
        else
        {
            foreach (var entry in modelLegend)
            {
                using var brush = new SolidBrush(ModelPalette.ForSeries(entry.Name, ProjectSeries));
                g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(brush, entry.Bounds.X, entry.Bounds.Y + (axisTextHeight - 8) / 2, 8, 8); g.SmoothingMode = SmoothingMode.Default;
                g.DrawString(SeriesDisplayLabel(entry.Name), font, muted, new RectangleF(entry.Bounds.X + 13, entry.Bounds.Y, entry.Bounds.Width - 18, entry.Bounds.Height), trim);
            }
            if (!collapsedLegendBounds.IsEmpty)
            {
                using var pillBg = new SolidBrush(DashboardStyle.PillTrack);
                using var pillPen = new Pen(DashboardStyle.Line);
                using var pillDot = new SolidBrush(ModelPalette.ForSeries(ProjectSeries ? "其他项目" : "其他模型", ProjectSeries));
                using var path = FluentGeometry.Rounded(new RectangleF(collapsedLegendBounds.X, collapsedLegendBounds.Y, collapsedLegendBounds.Width - 6, axisTextHeight), axisTextHeight / 2);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(pillBg, path); g.DrawPath(pillPen, path);
                g.FillEllipse(pillDot, collapsedLegendBounds.X + 6, collapsedLegendBounds.Y + (axisTextHeight - 7) / 2, 7, 7);
                g.SmoothingMode = SmoothingMode.Default;
                g.DrawString(collapsedLegendLabel, font, muted, new RectangleF(collapsedLegendBounds.X + 16, collapsedLegendBounds.Y, collapsedLegendBounds.Width - 22, collapsedLegendBounds.Height), trim);
            }
        }
        float legend = Width - legendWidth - 18;
        void LegendDot(Brush brush, string text)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(brush, legend, legendDotY, 8, 8);
            g.SmoothingMode = SmoothingMode.Default; g.DrawString(text, font, muted, legend + 14, legendTextY);
            legend += KeyWidth(true, text);
        }
        if (showInput) LegendDot(input, inputText);
        if (showOutput) LegendDot(output, outputText);
        void LegendLine(Brush brush, string text, bool dashed)
        { using var line = new Pen(brush, 2) { DashStyle = dashed ? DashStyle.Dash : DashStyle.Solid }; g.DrawLine(line, legend, legendLineY, legend + 17, legendLineY); g.DrawString(text, font, brush, legend + 24, legendTextY); legend += dashed ? costLegendWidth : tokenLegendWidth; }
        if (Cumulative) LegendLine(green, "累计 Token", false);
        if (CumulativeCost) LegendLine(amber, "累计费用 · USD", true);
        if (buckets.Length == 0 || buckets.All(b => b.Totals.Requests == 0))
        {
            g.DrawLine(pen, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            string headline = HasActiveFilter ? "当前筛选条件下无匹配记录" : "这段时间无本地用量记录";
            string hint = HasActiveFilter ? "尝试调整项目、模型、来源或搜索关键词，或点击“重置”恢复默认范围" : "无本地记录不代表账户零用量；可切换其他时间范围查看历史";
            var centerBox = new RectangleF(plot.Left, plot.Top, plot.Width, plot.Height);
            g.DrawString(headline, title, ink, new RectangleF(centerBox.Left, centerBox.Top + centerBox.Height / 2 - 22, centerBox.Width, 24), center);
            g.DrawString(hint, font, muted, new RectangleF(centerBox.Left, centerBox.Top + centerBox.Height / 2 + 4, centerBox.Width, 22), center);
            return;
        }
        decimal[] accumulated = CumulativeTotals(); var costs = CumulativeCosts();
        var (step, intervals) = UsageDisplay.AxisScale(Peak); decimal maximum = step * intervals;
        var (sumStep, sumIntervals) = UsageDisplay.AxisScale(totalTokens); decimal sumMaximum = sumStep * sumIntervals;
        var (costStep, costIntervals) = MoneyScale(accumulatedCosts[^1].Usd); decimal costMaximum = costStep * costIntervals;
        using var gridPen = new Pen(DashboardStyle.Hairline);
        for (int i = 0; i <= intervals; i++)
        {
            float y = plot.Bottom - plot.Height * i / intervals;
            g.DrawLine(i == 0 ? pen : gridPen, plot.Left, y, plot.Right, y);
            string text = TokenTick(step * i, Peak); var size = g.MeasureString(text, font);
            g.DrawString(text, font, muted, plot.Left - size.Width - 10, y - axisTextHeight / 2);
        }
        if (Cumulative)
        {
            g.DrawString("Token", font, green, tokenAxisX, axisTitleY);
            for (int i = 0; i <= sumIntervals; i++) g.DrawString(TokenTick(sumStep * i, totalTokens), font, green, tokenAxisX, plot.Bottom - plot.Height * i / sumIntervals - axisTextHeight / 2);
        }
        if (CumulativeCost)
        {
            float x = costAxisX;
            g.DrawString(costs[^1].Unpriced > 0 ? "USD *" : "USD", font, amber, x, axisTitleY);
            for (int i = 0; i <= costIntervals; i++) g.DrawString(Money(costStep * i), font, amber, x, plot.Bottom - plot.Height * i / costIntervals - axisTextHeight / 2);
        }
        float slot = plot.Width / buckets.Length, nextLabelX = plot.Left;
        int labelEvery = Math.Max(1, (int)Math.Ceiling(buckets.Length / Math.Max(2d, plot.Width / 140d)));
        if (Hours > 0 && days.Length > 1) { int perDay = 24 / Hours; labelEvery = Math.Max(perDay, (int)Math.Ceiling(labelEvery / (double)perDay) * perDay); }
        var finalAt = Hours == 0 ? buckets[^1].End.AddDays(-1) : buckets[^1].End.AddHours(-Hours);
        string finalLabel = finalAt.ToString(Hours == 0 ? "MM-dd" : days.Length == 1 ? "HH:mm" : "MM-dd HH:mm");
        float finalLabelX = Math.Max(plot.Left, plot.Right - g.MeasureString(finalLabel, font).Width);
        var inputLayer = modelStyle == ModelChartStyle.Single ? Layer(DashboardStyle.Input) : null;
        var outputLayer = modelStyle == ModelChartStyle.Single ? Layer(DashboardStyle.Output) : null;
        for (int i = 0; i < buckets.Length; i++)
        {
            if (buckets[i].FoldedDays > 0)
            {
                float mid = plot.Left + (i + .5f) * slot;
                using var gapPen = new Pen(DashboardStyle.Muted, 1.3f);
                g.DrawLine(gapPen, mid - 4, plot.Bottom - 4, mid, plot.Bottom + 4); g.DrawLine(gapPen, mid + 2, plot.Bottom - 4, mid + 6, plot.Bottom + 4);
                continue;
            }
            if (i < buckets.Length - 1 && (i % labelEvery == 0 || i > 0 && buckets[i - 1].FoldedDays > 0))
            {
                string label = Hours == 0 ? buckets[i].Start.ToString("MM-dd") : days.Length == 1 ? buckets[i].Start.ToString("HH:mm") : buckets[i].Start.ToString("MM-dd HH:mm");
                float labelWidth = g.MeasureString(label, font).Width;
                float anchor = plot.Left + (i + .5f) * slot - labelWidth / 2;
                float labelX = Math.Clamp(anchor, plot.Left, Math.Max(plot.Left, plot.Right - labelWidth));
                if (labelX >= nextLabelX && (i == 0 || labelX + labelWidth + 22 <= finalLabelX))
                {
                    g.DrawString(label, font, muted, labelX, plot.Bottom + 12); nextLabelX = labelX + labelWidth + 22;
                }
            }
        }
        g.DrawString(finalLabel, font, muted, finalLabelX, plot.Bottom + 12);
        foreach (var span in renderSpans)
        {
            int i = span.Peak;
            if (buckets[i].FoldedDays > 0) continue;
            float cell = (span.Last - span.First + 1) * slot;
            float width = Math.Min(22, cell * .58f), x = plot.Left + span.First * slot + (cell - width) / 2;
            float top = plot.Bottom;
            if (modelStyle == ModelChartStyle.Single)
            {
                var t = buckets[i].Totals;
                float a = Series == UsageSeries.Output ? 0 : (float)(t.Input / maximum) * plot.Height;
                float b = Series == UsageSeries.Input ? 0 : (float)(t.Output / maximum) * plot.Height;
                if (a > 0) AddBar(inputLayer!, i, "input", new(x, top - a, width, a), plot.Bottom);
                if (b > 0) AddBar(outputLayer!, i, "output", new(x, top - a - b, width, b), plot.Bottom);
            }
        }
        if (modelStyle == ModelChartStyle.Stacked)
        {
            var tops = Enumerable.Repeat(plot.Bottom, renderSpans.Length).ToArray();
            foreach (var model in modelSeries)
            {
                var layer = Layer(model.Color);
                for (int sample = 0; sample < renderSpans.Length; sample++)
                {
                    var span = renderSpans[sample]; int i = span.Peak;
                    float height = (float)(ModelChartSeries.Value(model.Buckets[i], Series) / maximum) * plot.Height;
                    if (height <= 0) continue;
                    float cell = (span.Last - span.First + 1) * slot, width = Math.Min(22, cell * .58f);
                    float x = plot.Left + span.First * slot + (cell - width) / 2;
                    tops[sample] -= height; AddBar(layer, i, "model:" + model.Name, new(x, tops[sample], width, height), plot.Bottom);
                }
            }
        }
        else if (modelStyle == ModelChartStyle.Lines)
            foreach (var model in modelSeries)
            {
                var layer = Layer(model.Color, 1.8f); layer.Dots = slot >= 12 ? 2 : 0;
                foreach (int i in ChartSampling.Curve(model.Buckets.Select(b => ModelChartSeries.Value(b, Series)).ToArray(), renderSpans))
                {
                    if (buckets[i].FoldedDays > 0) { layer.States.Add(null); continue; }
                    decimal value = ModelChartSeries.Value(model.Buckets[i], Series);
                    layer.States.Add(PointState(i, "model-line:" + model.Name, new(plot.Left + (i + .5f) * slot, plot.Bottom - (float)(value / maximum) * plot.Height), value > 0));
                }
            }
        void Curve(decimal[] values, decimal max, Color color, bool dashed)
        {
            var layer = Layer(color, 2.3f, dashed); layer.Smooth = true; layer.Origin = new(plot.Left, plot.Bottom); layer.Dots = 2.5f; layer.LastDotOnly = true;
            // Preserve every bucket endpoint; monotone interpolation only softens display geometry.
            for (int i = 0; i < values.Length; i++)
            {
                layer.States.Add(PointState(i, dashed ? "usd" : "tokens", new(plot.Left + (i + 1) * slot, plot.Bottom - (float)(values[i] / max) * plot.Height)));
            }
        }
        if (Cumulative) Curve(accumulated, sumMaximum, Green, false);
        if (CumulativeCost && costs[^1].Priced > 0) Curve(costs.Select(c => c.Usd).ToArray(), costMaximum, Amber, true);
    }
    private void AddBar(MarkLayer layer, int index, string seriesKey, RectangleF target, float baseline)
    {
        var key = (buckets[index].Start.ToUnixTimeMilliseconds(), seriesKey);
        var state = DisplayState(key, target, new(target.X, baseline, target.Width, 0));
        positions[key] = state.Value; layer.States.Add(state);
    }
    private SpringBounds PointState(int index, string seriesKey, PointF target, bool dot = false)
    {
        var key = (buckets[index].Start.ToUnixTimeMilliseconds(), seriesKey);
        var rectangle = new RectangleF(target.X, target.Y, dot ? 1 : 0, 0);
        var state = DisplayState(key, rectangle, rectangle);
        positions[key] = state.Value; return state;
    }
    private SpringBounds DisplayState((long At, string Series) key, RectangleF target, RectangleF initial)
    {
        if (!motionStates.TryGetValue(key, out var state)) motionStates[key] = state = new(initial);
        if (transition.Running) state.Retarget(target); else state.Snap(target);
        return state;
    }
}
