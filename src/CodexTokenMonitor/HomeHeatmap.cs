using System.Drawing.Drawing2D;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class HomeHeatmap : HomeOverviewCard
{
    private readonly ChoiceSegments metric = new() { AccessibleName = "热力图指标" };
    private readonly SearchableComboBox weeks = new() { AccessibleName = "热力图周数", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly HoverTip tip = new();
    private readonly Rectangle[] cells = new Rectangle[168];
    private readonly GraphicsPath?[] tilePaths = new GraphicsPath?[168];
    private (int X, int Y, int W, int H, int Gap, int Weeks, int First, int Dpi) tileLayout;
    private readonly double[] tokenIntensity = new double[168], costIntensity = new double[168];
    private readonly SpringValue costMix = new(0, response: .18, tolerance: .004);
    private readonly UiSpring metricMotion;
    private readonly UiSpring hoverMotion;
    private RectangleF hoverRect;
    private float hoverAlpha;
    private bool hoverRectInitialized;
    private Rectangle gridBounds;
    private HomeHeatmapDay? tipDay;
    private HomeOverviewData? data;
    private DateOnly? selected;
    private int hovered = -1;
    private int activeDays;
    private Rectangle summaryBounds;
    internal int DisplayWeeks => weeks.SelectedIndex switch { 0 => 8, 2 => 24, _ => 12 };
    private int FirstVisible => Math.Max(0, (data?.HeatmapDays.Length ?? 0) - DisplayWeeks * 7);
    internal bool ByCost => metric.SelectedIndex == 1;
    internal DateOnly? SelectedDay => selected;
    internal event Action<DateOnly>? DaySelected;

    internal HomeHeatmap()
    {
        AccessibleName = "活跃热力图";
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        metricMotion = new(this, (seconds, immediate) =>
        {
            bool moving = costMix.Advance(seconds, immediate);
            if (!gridBounds.IsEmpty) Invalidate(gridBounds);
            return moving;
        });
        hoverMotion = new(this, StepHover, () => hoverAlpha > 0.01f && hovered < 0);
        metric.Items.AddRange(["按 Token", "按费用"]);
        metric.SelectedIndex = 0;
        metric.SelectedIndexChanged += (_, _) =>
        {
            costMix.Retarget(ByCost ? 1 : 0);
            metricMotion.Start(data is not null && !gridBounds.IsEmpty);
        };
        weeks.Items.AddRange(["近 8 周", "近 12 周", "近 24 周"]);
        weeks.SelectedIndex = 1;
        weeks.SelectedIndexChanged += (_, _) => UpdateWindow();
        Controls.AddRange([weeks, metric]);
    }

    internal void SetData(HomeOverviewData value)
    {
        bool changed = !ReferenceEquals(data?.HeatmapDays, value.HeatmapDays);
        if (data?.CompactNumbers != value.CompactNumbers)
        {
            tipDay = null;
            tip.SetToolTip(this, null);
        }
        data = value;
        if (changed)
        {
            if (!selected.HasValue)
                selected = value.HeatmapDays.LastOrDefault(d => !d.IsFuture && d.Requests > 0)?.Day
                    ?? value.HeatmapDays.LastOrDefault(d => !d.IsFuture)?.Day;
            UpdateWindow();
            return;
        }
        Describe();
        Invalidate();
    }

    private void UpdateWindow()
    {
        decimal peakTokens = 0, peakCost = 0;
        activeDays = 0;
        if (data is { } model)
        {
            foreach (var day in model.HeatmapDays.AsSpan(FirstVisible))
            {
                if (day.IsFuture || day.Requests == 0) continue;
                activeDays++;
                peakTokens = Math.Max(peakTokens, day.Tokens);
                peakCost = Math.Max(peakCost, day.Cost.Usd);
            }
            for (int i = FirstVisible; i < model.HeatmapDays.Length; i++)
            {
                var day = model.HeatmapDays[i];
                tokenIntensity[i] = Intensity(day.Tokens, peakTokens);
                costIntensity[i] = Intensity(day.Cost.Usd, peakCost);
            }
        }
        if (metricMotion.Running) metricMotion.Finish();
        hoverMotion.Finish();
        hovered = -1;
        hoverAlpha = 0f;
        hoverRectInitialized = false;
        Array.Clear(cells);
        tipDay = null;
        tip.SetToolTip(this, null);
        Describe();
        Invalidate();
    }

    internal void SelectDay(DateOnly? day)
    {
        if (selected == day) return;
        selected = day;
        Describe();
        Invalidate();
    }

    private HomeHeatmapDay? SelectedEntry()
    {
        if (selected is not { } day || data is not { HeatmapDays.Length: > 0 } model) return null;
        int index = day.DayNumber - model.HeatmapDays[0].Day.DayNumber;
        return index >= FirstVisible && index < model.HeatmapDays.Length && !model.HeatmapDays[index].IsFuture
            ? model.HeatmapDays[index] : null;
    }
    private void Describe()
    {
        AccessibleDescription = $"近 {DisplayWeeks} 周活跃 {activeDays} 天" +
            (SelectedEntry() is { } day ? $"；{day.Day:yyyy-MM-dd}，{day.Summary(data!.CompactNumbers)}；主力去向 {day.Destination}" : "");
    }

    internal Rectangle CellBounds(DateOnly day)
    {
        if (data is null || data.HeatmapDays.Length == 0) return Rectangle.Empty;
        int index = day.DayNumber - data.HeatmapDays[0].Day.DayNumber;
        return index >= 0 && index < data.HeatmapDays.Length && !data.HeatmapDays[index].IsFuture ? cells[index] : Rectangle.Empty;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (metric is null || weeks is null) return;
        var size = metric.GetPreferredSize(Size.Empty);
        metric.Location = new(Width - Inset - size.Width, U(5));
        weeks.Width = weeks.FittedCaptionWidth();
        weeks.Location = new(metric.Left - U(7) - weeks.Width, Math.Max(U(3), metric.Top + (size.Height - weeks.Height) / 2));
    }

    private static (Color Low, Color High) ActivityPalette => SystemInformation.HighContrast
        ? (SystemColors.Window, SystemColors.WindowText)
        : DashboardStyle.IsDark ? (Color.FromArgb(39, 72, 59), Color.FromArgb(131, 228, 177))
        : (Color.FromArgb(217, 239, 225), Color.FromArgb(19, 105, 71));

    // A square-root scale keeps quiet days legible alongside an unusually busy day.
    private static double Intensity(decimal value, decimal peak) =>
        peak > 0 ? Math.Sqrt((double)Math.Clamp(value / peak, 0m, 1m)) : 0;

    private static Color Between(Color low, Color high, double t)
    {
        int Mix(int a, int b) => (int)Math.Round(a + (b - a) * t);
        return Color.FromArgb(Mix(low.R, high.R), Mix(low.G, high.G), Mix(low.B, high.B));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < U(160) || Height < U(100)) return;
        var g = e.Graphics;
        int left = Inset, right = Width - Inset;
        using var title = Presentation.BoldTextFont(10.5f);
        using var small = Presentation.TextFont(8f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int head = Math.Max(U(32), Math.Max(metric.Bottom, weeks.Bottom));
        const string heading = "活跃热力图";
        int headingWidth = TextRenderer.MeasureText(g, heading, title, Size.Empty, TextFormatFlags.NoPadding).Width;
        int headingEnd = left + headingWidth;
        Write(g, heading, title, DashboardStyle.Ink, new(left, U(3), weeks.Left - left - U(4), head - U(3)));
        string activity = $"活跃 {activeDays} 天";
        int activityWidth = TextRenderer.MeasureText(g, activity, small, Size.Empty, TextFormatFlags.NoPadding).Width;
        int countX = headingEnd + U(10);
        if (data is not null && weeks.Left - countX >= activityWidth + U(8))
            Write(g, activity, small, DashboardStyle.Muted, new(countX, U(3), activityWidth, head - U(3)));
        if (data is not { HeatmapDays.Length: > 0 } model) return;
        int bodyTop = head + U(3), bottom = Height - U(8);
        bool beside = Width >= U(792) && Height >= U(216) && DisplayWeeks <= 12;
        int gridRight = right;
        using var divider = new Pen(DashboardStyle.Hairline, 1);
        if (beside)
        {
            int summaryWidth = Math.Clamp(Width / 4, U(204), U(244));
            summaryBounds = Rectangle.FromLTRB(right - summaryWidth, bodyTop + U(8), right, bottom - U(8));
            gridRight = summaryBounds.Left - U(30);
            g.DrawLine(divider, gridRight + U(13), summaryBounds.Top, gridRight + U(13), summaryBounds.Bottom);
        }
        else
        {
            int lines = NeedsTwoFooterLines(g, model, small, right - left) ? 2 : 1;
            bottom -= lines * (small.Height + U(3));
            summaryBounds = Rectangle.FromLTRB(left, bottom, right, Height - U(7));
            g.DrawLine(divider, left, bottom - U(3), right, bottom - U(3));
        }
        DrawGrid(g, e.ClipRectangle, model, small, bodyTop, bottom, left, gridRight);
        if (!e.ClipRectangle.IntersectsWith(summaryBounds)) return;
        if (SelectedEntry() is not { } day)
            Write(g, selected is { } outside ? $"{outside:yyyy-MM-dd} · 超出近 {DisplayWeeks} 周" : "选择日期查看每日明细",
                small, DashboardStyle.Muted, summaryBounds);
        else if (beside) DrawSideSummary(g, day, model.CompactNumbers, small);
        else DrawFooter(g, day, model.CompactNumbers, small, left, right);
    }

    private void DrawGrid(Graphics g, Rectangle clip, HomeOverviewData model, Font small, int top, int bottom, int left, int right)
    {
        int labelH = small.Height + U(3);
        int gridTop = top + labelH;
        int gridLeft = left + U(17);
        int availableH = bottom - U(9) - gridTop, availableW = right - gridLeft;
        int columns = DisplayWeeks;
        if (availableH < 14 || availableW < columns * 2)
        {
            gridBounds = Rectangle.Empty;
            Array.Clear(cells);
            return;
        }
        int gap = Math.Clamp(Math.Min(availableW / (columns * 7), availableH / 45), 1, U(5));
        int maxW = Math.Max(1, (availableW - (columns - 1) * gap) / columns);
        int h = Math.Max(1, Math.Min((availableH - 6 * gap) / 7, maxW));
        int w = Math.Min(maxW, (int)Math.Ceiling(h * 1.65));
        // Center a regular matrix; extra width must not turn eight weeks into long stripes.
        gridLeft += (availableW - (w + gap) * columns + gap) / 2;
        gridTop += (availableH - (h + gap) * 7 + gap) / 2;
        int gridRight = gridLeft + (w + gap) * columns - gap;
        gridBounds = Rectangle.FromLTRB(gridLeft - 1, gridTop - 1, gridRight + 1, gridTop + (h + gap) * 7 - gap + 1);
        var layout = (gridLeft, gridTop, w, h, gap, columns, FirstVisible, DeviceDpi);
        if (tileLayout != layout)
        {
            ClearPaths();
            tileLayout = layout;
        }
        int endOfMonthLabels = gridRight - U(76);
        var (low, high) = ActivityPalette;
        int legendY = gridTop - labelH;
        int legendWidth = U(36);
        int legendX = gridRight - U(18) - legendWidth;
        var legend = new Rectangle(legendX, legendY + (labelH - U(6)) / 2, legendWidth, U(6));
        using (var gradient = new LinearGradientBrush(legend, low, high, LinearGradientMode.Horizontal))
        using (var path = FluentGeometry.Rounded(legend, legend.Height / 2f))
            g.FillPath(gradient, path);
        Write(g, "少", small, DashboardStyle.Muted, new(legend.Left - U(18), legendY, U(16), labelH));
        Write(g, "多", small, DashboardStyle.Muted, new(legend.Right + U(3), legendY, U(15), labelH));
        int lastMonth = -1, lastLabelEnd = gridLeft - U(4);
        double mix = Math.Clamp(costMix.Value, 0, 1);
        using var fill = new SolidBrush(DashboardStyle.PillTrack);
        using var unavailable = new Pen(Color.FromArgb((int)Math.Round(mix * 255), DashboardStyle.Muted), 1);
        using var futureEdge = new Pen(DashboardStyle.Hairline, 1);
        using var selectedEdge = new Pen(DashboardStyle.Ink, Math.Max(1, U(2)));
        for (int i = FirstVisible; i < model.HeatmapDays.Length; i++)
        {
            var day = model.HeatmapDays[i];
            int col = (i - FirstVisible) / 7, row = (i - FirstVisible) % 7;
            int x = gridLeft + (w + gap) * col, y = gridTop + (h + gap) * row;
            var cell = new Rectangle(x, y, w, h);
            cells[i] = day.IsFuture ? Rectangle.Empty : cell;
            if (row == 0 && day.Day.Month != lastMonth)
            {
                lastMonth = day.Day.Month;
                string label = $"{lastMonth}月";
                int width = TextRenderer.MeasureText(g, label, small, Size.Empty, TextFormatFlags.NoPadding).Width;
                if (x >= lastLabelEnd + U(4) && x + width <= endOfMonthLabels)
                {
                    Write(g, label, small, DashboardStyle.Muted, new(x, legendY, width, labelH));
                    lastLabelEnd = x + width;
                }
            }
            if (col == 0 && row is 0 or 2 or 4)
                Write(g, row switch { 0 => "一", 2 => "三", _ => "五" }, small, DashboardStyle.Muted,
                    new(gridLeft - U(17), y + (h - small.Height) / 2, U(16), small.Height));
            var shape = new RectangleF(x + .5f, y + .5f, Math.Max(1, w - 1f), Math.Max(1, h - 1f));
            float radius = Math.Min(U(4), Math.Min(w, h) * .18f);
            if (!clip.IntersectsWith(Rectangle.Inflate(cell, 1, 1))) continue;
            var path = tilePaths[i] ??= FluentGeometry.Rounded(shape, radius);
            if (day.IsFuture)
            {
                g.DrawPath(futureEdge, path);
                continue;
            }
            bool missingPrice = day.Requests > 0 && day.Cost.Priced == 0 && day.Cost.Unpriced > 0;
            fill.Color = day.Requests == 0 ? DashboardStyle.PillTrack :
                missingPrice ? Between(Between(low, high, tokenIntensity[i]), DashboardStyle.PillTrack, mix) :
                Between(low, high, tokenIntensity[i] + (costIntensity[i] - tokenIntensity[i]) * mix);
            g.FillPath(fill, path);
            if (missingPrice && mix > 0)
                g.DrawLine(unavailable, x + w * .38f, y + h * .5f, x + w * .62f, y + h * .5f);
            if (day.Day == selected)
                g.DrawPath(selectedEdge, path);
        }
        if (hoverAlpha > 0.01f && hoverRect.Width > 1 && hoverRect.Height > 1)
        {
            var shape = new RectangleF(hoverRect.X + .5f, hoverRect.Y + .5f, Math.Max(1, hoverRect.Width - 1f), Math.Max(1, hoverRect.Height - 1f));
            float radius = Math.Min(U(4), Math.Min(hoverRect.Width, hoverRect.Height) * .18f);
            using var hPath = FluentGeometry.Rounded(shape, radius);
            int alpha = Math.Clamp((int)Math.Round(hoverAlpha * 230), 0, 255);
            using var smoothHoverEdge = new Pen(Color.FromArgb(alpha, DashboardStyle.Ink), Math.Max(1f, U(1)));
            g.DrawPath(smoothHoverEdge, hPath);
        }
    }

    private void DrawSideSummary(Graphics g, HomeHeatmapDay day, bool compact, Font label)
    {
        using var number = Presentation.BoldNumberFont(16f);
        int line = label.Height + U(3);
        int height = 4 * line + number.Height + U(20);
        int y = summaryBounds.Top + Math.Max(0, (summaryBounds.Height - height) / 2);
        Rectangle Line(int h)
        {
            var bounds = new Rectangle(summaryBounds.X, y, summaryBounds.Width, h);
            y += h;
            return bounds;
        }
        Write(g, day.Day.ToString("yyyy-MM-dd"), label, DashboardStyle.Muted, Line(line));
        y += U(3);
        Write(g, $"{UsageDisplay.Number(day.Tokens, compact, groupUnits: true)} Token", number, DashboardStyle.Ink, Line(number.Height));
        Write(g, $"{day.CostText} · {day.Requests:N0} 次", label, DashboardStyle.Muted, Line(line));
        y += U(14);
        Write(g, $"项目　{day.TopProject ?? "—"}", label, DashboardStyle.Ink, Line(line));
        Write(g, $"模型　{day.TopModel ?? "—"}", label, DashboardStyle.Ink, Line(line));
    }

    private static string FooterSummary(HomeHeatmapDay day, bool compact) => $"{day.Day:yyyy-MM-dd} · {day.Summary(compact)}";
    private bool NeedsTwoFooterLines(Graphics g, HomeOverviewData model, Font font, int width)
    {
        if (SelectedEntry() is not { } day) return false;
        string line = FooterSummary(day, model.CompactNumbers) + "　主力去向 " + day.Destination;
        return TextRenderer.MeasureText(g,line,font,Size.Empty,TextFormatFlags.NoPadding).Width + U(8) > width;
    }

    private void DrawFooter(Graphics g, HomeHeatmapDay day, bool compact, Font font, int left, int right)
    {
        string summary = FooterSummary(day,compact), dest = "主力去向 " + day.Destination;
        int h = font.Height + U(3);
        bool two = summaryBounds.Height >= 2*h;
        int w = two ? right-left : Math.Min(right-left, TextRenderer.MeasureText(g,summary,font,Size.Empty,TextFormatFlags.NoPadding).Width+U(5));
        Write(g,summary,font,DashboardStyle.Ink,new(left,summaryBounds.Top,w,h));
        int x = two ? left : left+w+U(3);
        Write(g,dest,font,DashboardStyle.Muted,new(x,summaryBounds.Top+(two?h:0),right-x,h),two?TextFormatFlags.Left:TextFormatFlags.Right);
    }

    private int Hit(Point pt) => Array.FindIndex(cells,rect => rect.Contains(pt));
    private bool StepHover(double seconds, bool immediate)
    {
        float targetAlpha = hovered >= 0 && !cells[hovered].IsEmpty ? 1f : 0f;
        RectangleF oldRect = hoverRect;
        if (immediate)
        {
            hoverAlpha = targetAlpha;
            if (hovered >= 0 && !cells[hovered].IsEmpty)
            {
                hoverRect = cells[hovered];
                hoverRectInitialized = true;
            }
            else if (hoverAlpha <= 0.01f)
            {
                hoverRectInitialized = false;
            }
            InvalidateHoverRegion(oldRect, hoverRect);
            return false;
        }
        float alphaFactor = (float)FeelCurves.ExpLerp(seconds, targetAlpha > hoverAlpha ? 20.0 : 16.0);
        hoverAlpha += (targetAlpha - hoverAlpha) * alphaFactor;
        bool rectMoving = false;
        if (hovered >= 0 && !cells[hovered].IsEmpty)
        {
            RectangleF target = cells[hovered];
            if (!hoverRectInitialized || hoverAlpha < 0.05f)
            {
                hoverRect = target;
                hoverRectInitialized = true;
            }
            else
            {
                float posFactor = (float)FeelCurves.ExpLerp(seconds, 24.0);
                hoverRect = new RectangleF(
                    hoverRect.X + (target.X - hoverRect.X) * posFactor,
                    hoverRect.Y + (target.Y - hoverRect.Y) * posFactor,
                    hoverRect.Width + (target.Width - hoverRect.Width) * posFactor,
                    hoverRect.Height + (target.Height - hoverRect.Height) * posFactor);
                rectMoving = Math.Abs(hoverRect.X - target.X) > 0.25f || Math.Abs(hoverRect.Y - target.Y) > 0.25f
                    || Math.Abs(hoverRect.Width - target.Width) > 0.25f || Math.Abs(hoverRect.Height - target.Height) > 0.25f;
                if (!rectMoving) hoverRect = target;
            }
        }
        bool alphaMoving = Math.Abs(hoverAlpha - targetAlpha) > 0.01f;
        if (!alphaMoving)
        {
            hoverAlpha = targetAlpha;
            if (hoverAlpha <= 0.01f) hoverRectInitialized = false;
        }
        InvalidateHoverRegion(oldRect, hoverRect);
        return alphaMoving || rectMoving;
    }

    private void InvalidateHoverRegion(RectangleF a, RectangleF b)
    {
        int pad = Math.Max(3, U(3));
        if (!a.IsEmpty) Invalidate(Rectangle.Inflate(Rectangle.Ceiling(a), pad, pad));
        if (!b.IsEmpty) Invalidate(Rectangle.Inflate(Rectangle.Ceiling(b), pad, pad));
    }

    private void SetHover(int index)
    {
        if (hovered == index) return;
        int previous = hovered;
        hovered = index;
        Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
        if (index >= 0 && !cells[index].IsEmpty && (!hoverRectInitialized || hoverAlpha <= 0.01f))
        {
            hoverRect = cells[index];
            hoverRectInitialized = true;
        }
        if (hoverMotion.CanAnimate)
            hoverMotion.Start(true);
        else
        {
            hoverMotion.Finish();
            if (previous >= 0 && !cells[previous].IsEmpty) Invalidate(Rectangle.Inflate(cells[previous], 3, 3));
            if (index >= 0 && !cells[index].IsEmpty) Invalidate(Rectangle.Inflate(cells[index], 3, 3));
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hit = Hit(e.Location);
        SetHover(hit);
        HomeHeatmapDay? day = hit >= 0 ? data?.HeatmapDays[hit] : null;
        if (ReferenceEquals(day, tipDay)) return;
        tipDay = day;
        tip.SetToolTip(this, day is null ? null : $"{day.Day:yyyy-MM-dd} · {day.Summary(data!.CompactNumbers)}"
            + (day.Requests > 0 ? $"\n主力去向 {day.Destination}" : ""));
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(-1);
        tipDay = null;
        tip.SetToolTip(this, null);
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int index = Hit(e.Location);
        if (e.Button == MouseButtons.Left && index >= 0 && data is not null)
        {
            Focus();
            SelectDay(data.HeatmapDays[index].Day);
            DaySelected?.Invoke(data.HeatmapDays[index].Day);
        }
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (data is not { HeatmapDays.Length: > 0 } model) return;
        int delta = e.KeyCode switch
        {
            Keys.Left => -7, Keys.Right => 7,
            Keys.Up => -1, Keys.Down => 1,
            Keys.Enter or Keys.Space => 0, _ => int.MinValue
        };
        if (delta == int.MinValue) return;
        var end = model.HeatmapDays.Last(d => !d.IsFuture).Day;
        int index = Math.Clamp((selected ?? end).DayNumber + delta,model.HeatmapDays[FirstVisible].Day.DayNumber,end.DayNumber);
        var day = DateOnly.FromDayNumber(index);
        SelectDay(day); DaySelected?.Invoke(day);
        e.SuppressKeyPress = true;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            metricMotion.Dispose();
            hoverMotion.Dispose();
            ClearPaths();
            tip.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ClearPaths()
    {
        foreach (var path in tilePaths) path?.Dispose();
        Array.Clear(tilePaths);
    }
}

