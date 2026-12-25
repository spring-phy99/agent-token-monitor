using System.Drawing.Drawing2D;
using System.Globalization;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class HomeHeroBand : HomeOverviewCard
{
    private const TextFormatFlags TextFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    private readonly HoverTip tips = new();
    private readonly List<PaybackButton> badges = [];
    private readonly Font small = Presentation.TextFont(8.25f);
    private readonly Font label = Presentation.TextFont(9f);
    private readonly Font number = Presentation.BoldNumberFont(24f);
    private readonly Font wideNumber = Presentation.BoldNumberFont(27f);
    private Font MetricFont => Width >= U(1200) ? wideNumber : number;
    private readonly Font unit = Presentation.TextFont(11f);
    private HomeOverviewData? data;
    private string tierTip = "";
    private Rectangle tierArea, costArea;
    private readonly UiSpring dataMotion;
    private bool hasVisual;
    private double tweenT = 1.0;
    private const double TweenDuration = 0.36;
    private double startTokens, targetTokens, displayTokens;
    private double startUsd, targetUsd, displayUsd;
    private double startCache, targetCache, displayCache;
    private double startRequests, targetRequests, displayRequests;
    private double startFastRatio, targetFastRatio, displayFastRatio;

    internal event Action? SubscriptionRequested;

    public HomeHeroBand()
    {
        AccessibleName = "用量总览关键指标";
        AccessibleRole = AccessibleRole.Grouping;
        dataMotion = new(this, StepDataTween, () => tweenT < 1.0);
    }

    private bool StepDataTween(double seconds, bool immediate)
    {
        if (immediate || tweenT >= 1.0)
        {
            tweenT = 1.0;
            displayTokens = targetTokens;
            displayUsd = targetUsd;
            displayCache = targetCache;
            displayRequests = targetRequests;
            displayFastRatio = targetFastRatio;
            Invalidate();
            return false;
        }
        tweenT = Math.Min(1.0, tweenT + seconds / TweenDuration);
        double e = FeelCurves.EaseOutCubic(tweenT);
        displayTokens = startTokens + (targetTokens - startTokens) * e;
        displayUsd = startUsd + (targetUsd - startUsd) * e;
        displayCache = startCache + (targetCache - startCache) * e;
        displayRequests = startRequests + (targetRequests - startRequests) * e;
        displayFastRatio = startFastRatio + (targetFastRatio - startFastRatio) * e;
        Invalidate();
        return tweenT < 1.0;
    }

    internal void SetData(HomeOverviewData value)
    {
        bool hadData = hasVisual;
        data = value;
        tierTip = BuildCompactTierTip(value.SpeedTiers);
        AccessibleDescription = $"{value.PeriodCaption}，总 Token {value.PeriodTotals.Total:N0}，费用 {CostText(value)}，"
            + $"缓存命中率 {Percentage(value.PeriodTotals.CachePercent)}，模型请求 {value.PeriodTotals.Requests:N0} 次。\n{value.SpeedTiers.Describe()}";
        double nextTokens = (double)value.PeriodTotals.Total;
        double nextUsd = (double)value.PeriodCost.Usd;
        double nextCache = (double)(value.PeriodTotals.CachePercent ?? 0m);
        double nextRequests = value.PeriodTotals.Requests;
        double nextFastRatio = value.SpeedTiers.TotalRequests > 0
            ? (double)value.SpeedTiers.Fast.Requests / value.SpeedTiers.TotalRequests : 0d;
        bool changed = !hadData
            || Math.Abs(nextTokens - targetTokens) > 0.5
            || Math.Abs(nextUsd - targetUsd) > 0.005
            || Math.Abs(nextCache - targetCache) > 0.01
            || Math.Abs(nextRequests - targetRequests) > 0.5
            || Math.Abs(nextFastRatio - targetFastRatio) > 0.001;
        targetTokens = nextTokens;
        targetUsd = nextUsd;
        targetCache = nextCache;
        targetRequests = nextRequests;
        targetFastRatio = nextFastRatio;
        if (!hadData || !dataMotion.CanAnimate || !changed)
        {
            hasVisual = true;
            startTokens = displayTokens = targetTokens;
            startUsd = displayUsd = targetUsd;
            startCache = displayCache = targetCache;
            startRequests = displayRequests = targetRequests;
            startFastRatio = displayFastRatio = targetFastRatio;
            tweenT = 1.0;
            dataMotion.Finish();
        }
        else
        {
            startTokens = displayTokens;
            startUsd = displayUsd;
            startCache = displayCache;
            startRequests = displayRequests;
            startFastRatio = displayFastRatio;
            tweenT = 0.0;
            dataMotion.Start(true);
        }
        int count = Math.Max(1, value.Subscriptions.Length);
        while (badges.Count < count)
        {
            var button = new PaybackButton { Font = small, AccessibleName = "会员回本" };
            button.Click += (_, _) => SubscriptionRequested?.Invoke();
            badges.Add(button);
            Controls.Add(button);
        }
        for (int i = 0; i < badges.Count; i++)
        {
            var b = badges[i];
            b.Visible = i < count;
            if (i >= count) continue;
            var sub = value.Subscriptions.ElementAtOrDefault(i);
            b.Text = sub?.BadgeText() ?? "设置会员回本";
            b.AccessibleName = sub is null ? "设置会员回本" : "会员回本 · " + sub.EffectivePlanName;
            b.Positive = sub?.HasBrokenEven == true;
            b.AccessibleDescription = sub?.CompactTooltipLine() ?? "设置会员订阅周期与费用";
            tips.SetToolTip(b, b.AccessibleDescription);
        }
        LayoutBadges();
        tips.SetToolTip(this, "");
        Invalidate(true);
    }

    private static string Percentage(decimal? value) => value is decimal v ? $"{v:0.##}%" : "—";
    private static string CostText(HomeOverviewData d) => d.PeriodTotals.Requests == 0 ? "—" : d.PeriodCost.Display;

    private static string TokenText(decimal value, bool compact = true) => UsageDisplay.Number(value, compact, groupUnits: true);

    private Rectangle Column(int index)
    {
        int inset = U(Width >= U(1000) ? 16 : 10);
        int width = Math.Max(0, Width - 2 * inset);
        ReadOnlySpan<int> stops = [0, 27, 52, 71, 100];
        int left = inset + width * stops[index] / 100;
        int right = inset + width * stops[index + 1] / 100;
        int pad = U(Width >= U(1000) ? 10 : 6);
        return new Rectangle(left + pad, U(10), Math.Max(1, right - left - 2 * pad), Math.Max(1, Height - U(24)));
    }

    private static int TextWidth(string text, Font font) =>
        TextRenderer.MeasureText(text, font, Size.Empty, TextFlags).Width;

    private static void TextLine(Graphics g, string text, Font font, Color ink, Rectangle rect, TextFormatFlags align = TextFormatFlags.Left)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var flags = TextFlags | TextFormatFlags.VerticalCenter | align;
        float ratio = Math.Min(1f, (float)rect.Width / Math.Max(1, TextWidth(text, font)));
        if (ratio < .99f)
        {
            using var fit = new Font(font.FontFamily, Math.Max(7f, font.Size * ratio * .98f), font.Style);
            TextRenderer.DrawText(g, text, fit, rect, ink, flags | TextFormatFlags.EndEllipsis);
        }
        else TextRenderer.DrawText(g, text, font, rect, ink, flags);
    }

    private void LayoutBadges()
    {
        if (data is null || Width < 1) return;
        int count = Math.Max(1, data.Subscriptions.Length);
        var r = Column(1);
        int gap = U(4), h = U(19);
        int[] widths = badges.Take(count).Select(b => Math.Min(r.Width, TextWidth(b.Text, small) + U(12))).ToArray();
        bool stack = widths.Sum() + gap * (count - 1) > r.Width;
        int x = r.X, y = r.Bottom - (stack ? count * h + (count - 1) * gap : h);
        for (int i = 0; i < widths.Length; i++)
        {
            badges[i].SetBounds(x, y, widths[i], h);
            if (stack) y += h + gap;
            else x += widths[i] + gap;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutBadges();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LayoutBadges();
    }

    internal void RefreshTheme() => Invalidate(true);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width < 4 || Height < U(8)) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (data is not { } d) return;
        using var line = new Pen(DashboardStyle.Line);
        for (int i = 0; i < 3; i++)
        {
            var a = Column(i);
            int x = (a.Right + Column(i + 1).Left) / 2;
            g.DrawLine(line, x, a.Top + U(5), x, a.Bottom - U(2));
        }
        DrawTotals(g, Column(0), d);
        DrawCost(g, Column(1), d);
        DrawCache(g, Column(2), d.PeriodTotals);
        DrawRequests(g, Column(3), d);
    }

    private Rectangle Row(Rectangle column, int top, int height) =>
        new(column.X, top, column.Width, Math.Max(1, height));

    private void DrawTotals(Graphics g, Rectangle r, HomeOverviewData d)
    {
        int h = U(21);
        int padding = U(12);
        string caption = d.PeriodCaption;
        int WidthOf(string text) => TextRenderer.MeasureText(g, text, small, Size.Empty, TextFlags).Width;
        int cut = caption.IndexOf(" · ", StringComparison.Ordinal);
        if (WidthOf(caption) + padding > r.Width && cut >= 0)
        {
            string range = caption[(cut + 3)..].Replace(" — ", "–", StringComparison.Ordinal);
            int dash = range.IndexOf('–');
            // Within one calendar year the end is already MM.dd. Keep years at both ends for a cross-year range.
            if (dash == 10 && range.Length - dash - 1 == 5) range = range[5..];
            caption = caption[..cut] + " · " + range;
            if (WidthOf(caption) + padding > r.Width) caption = range;
        }
        var pill = new Rectangle(r.X, r.Y, Math.Min(r.Width, WidthOf(caption) + padding), h);
        using var pillPath = FluentGeometry.Rounded(pill, h / 2f);
        using var fill = new SolidBrush(DashboardStyle.AccentTint);
        g.FillPath(fill, pillPath);
        TextLine(g, caption, small, DashboardStyle.AccentBadgeText, Rectangle.Inflate(pill, -U(4), 0), TextFormatFlags.HorizontalCenter);
        decimal shownTokens = tweenT < 1.0 ? Math.Max(0m, (decimal)Math.Round(displayTokens)) : d.PeriodTotals.Total;
        string total = TokenText(shownTokens, d.CompactNumbers);
        int divider = total.IndexOf(' ');
        DrawNumber(g, r, divider < 0 ? total : total[..divider], divider < 0 ? "Token" : total[(divider + 1)..] + " Token");
        DrawNotes(g, r, "今日 +" + TokenText(d.TodayTotals.Total),
            $"输入 {TokenText(d.PeriodTotals.Input)} / 输出 {TokenText(d.PeriodTotals.Output)}");
    }

    private void DrawNumber(Graphics g, Rectangle r, string text, string suffix = "")
    {
        int availableHeight = Math.Max(U(21), r.Height - U(60));
        var area = Row(r, r.Top + U(21), availableHeight);
        int suffixWidth = suffix.Length == 0 ? 0 : TextWidth(suffix, unit) + U(4);
        var font = MetricFont;
        int valueWidth = Math.Max(1, Math.Min(area.Width - suffixWidth, TextWidth(text, font)));
        TextLine(g, text, font, DashboardStyle.Ink, new Rectangle(area.X, area.Y, valueWidth, area.Height));
        if (suffix.Length > 0)
        {
            var suffixArea = new Rectangle(area.X + valueWidth + U(4), area.Y + U(4), Math.Max(1, suffixWidth - U(4)), area.Height);
            TextLine(g, suffix, unit, DashboardStyle.Muted, suffixArea);
        }
    }

    private void DrawNotes(Graphics g, Rectangle r, string first, string second)
    {
        string combined = first + " · " + second;
        int h = U(17);
        if (TextWidth(combined, small) <= r.Width)
            TextLine(g, combined, small, DashboardStyle.Muted, Row(r, r.Bottom - h, h));
        else
        {
            TextLine(g, first, small, DashboardStyle.Muted, Row(r, r.Bottom - 2 * h, h));
            TextLine(g, second, small, DashboardStyle.Muted, Row(r, r.Bottom - h, h));
        }
    }

    private void DrawCost(Graphics g, Rectangle r, HomeOverviewData d)
    {
        costArea = r;
        string title = "估算费用 · USD（非账单）";
        var heading = Row(r, r.Top, U(21));
        if (d.PeriodCost.Unpriced > 0)
        {
            string flag = "* 含未计价";
            int flagWidth = TextRenderer.MeasureText(g, flag, small, Size.Empty, TextFlags).Width + U(6);
            if (TextRenderer.MeasureText(g, title, label, Size.Empty, TextFlags).Width + flagWidth > r.Width)
                title = "估算 USD · 非账单";
            if (TextRenderer.MeasureText(g, title, label, Size.Empty, TextFlags).Width + flagWidth <= r.Width)
            {
                heading.Width -= flagWidth;
                TextLine(g, flag, small, DashboardStyle.Muted, new Rectangle(r.Right - flagWidth, r.Top, flagWidth, heading.Height), TextFormatFlags.Right);
            }
            else title += " *"; // The cost tooltip identifies all unpriced requests.
        }
        TextLine(g, title, label, DashboardStyle.Muted, heading);

        string amount = tweenT < 1.0 && d.PeriodTotals.Requests > 0 && d.PeriodCost.Priced > 0
            ? (displayUsd is > 0 and < 0.01 ? "<$0.01" : "$" + Math.Max(0, displayUsd).ToString("N2", CultureInfo.InvariantCulture))
            : CostText(d).Replace(" *", "", StringComparison.Ordinal);
        var line = Row(r, heading.Bottom, Math.Min(r.Height - U(60), badges[0].Top - heading.Bottom));
        // Measure with the actual target HDC. Monetary digits always get the full column;
        // no ellipsis can hide the cents or turn a partially priced amount into a different one.
        float size = MetricFont.Size;
        while (true)
        {
            using var fit = Presentation.BoldNumberFont(size);
            var measured = TextRenderer.MeasureText(g, amount, fit, Size.Empty, TextFlags);
            if ((measured.Width + 2 <= line.Width && measured.Height <= line.Height) || size <= 7)
            {
                TextRenderer.DrawText(g, amount, fit, line, DashboardStyle.Ink, TextFlags | TextFormatFlags.VerticalCenter);
                break;
            }
            float ratio = Math.Min((line.Width - 2f) / Math.Max(1, measured.Width), (float)line.Height / Math.Max(1, measured.Height));
            size = Math.Max(7f, Math.Min(size - .5f, size * ratio * .98f));
        }
    }

    private void DrawCache(Graphics g, Rectangle r, UsageTotals total)
    {
        TextLine(g, "缓存命中率", label, DashboardStyle.Muted, Row(r, r.Top, U(21)));
        string cacheText = !total.CachePercent.HasValue ? "—"
            : (tweenT < 1.0 ? Math.Clamp(displayCache, 0, 100).ToString("0.##", CultureInfo.InvariantCulture)
               : total.CachePercent.Value.ToString("0.##", CultureInfo.InvariantCulture));
        DrawNumber(g, r, cacheText, total.CachePercent.HasValue ? "%" : "");
        string details = total.CacheRequests == 0 ? "— / —" : TokenText(total.Cached) + " / " + TokenText(total.CacheEligibleInput);
        DrawNotes(g, r, "有效缓存 / 对应输入", details);
    }

    private void DrawRequests(Graphics g, Rectangle r, HomeOverviewData d)
    {
        tierArea = r;
        var tiers = d.SpeedTiers;
        var title = Row(r, r.Top, U(21));
        var splitParts = new List<string>(3);
        if (d.IncludeCodex) splitParts.Add($"CDX {tiers.TotalRequests:N0}");
        if (d.IncludeAntigravity) splitParts.Add($"AG {(d.WorkBuddyRequests > 0 || d.IncludeWorkBuddy || !d.IncludeCodex ? d.AntigravityRequests : d.PeriodTotals.Requests - tiers.TotalRequests):N0}");
        if (d.IncludeWorkBuddy && (d.WorkBuddyRequests > 0 || !d.IncludeCodex || !d.IncludeAntigravity)) splitParts.Add($"WB {d.WorkBuddyRequests:N0}");
        string split = string.Join(" · ", splitParts);
        int titleWidth = Math.Min(r.Width / 2, TextWidth("模型请求", label) + U(4));
        TextLine(g, "模型请求", label, DashboardStyle.Muted, new Rectangle(title.X, title.Y, titleWidth, title.Height));
        TextLine(g, split, small, DashboardStyle.Muted, new Rectangle(title.X + titleWidth, title.Y, r.Width - titleWidth, title.Height), TextFormatFlags.Right);
        long shownRequests = tweenT < 1.0 ? Math.Max(0L, (long)Math.Round(displayRequests)) : d.PeriodTotals.Requests;
        DrawNumber(g, r, shownRequests.ToString("N0", CultureInfo.InvariantCulture), "次");
        if (tiers.TotalRequests == 0)
        {
            TextLine(g, "当前范围无 Codex 请求", small, DashboardStyle.Muted, Row(r, r.Bottom - U(17), U(17)));
            return;
        }
        var rail = Row(r, r.Bottom - U(27), U(5));
        using var pill = FluentGeometry.Rounded(rail, rail.Height / 2f);
        using var standardBrush = new SolidBrush(DashboardStyle.Accent);
        g.FillPath(standardBrush, pill);
        float fastWidth = (float)(rail.Width * Math.Clamp(displayFastRatio, 0, 1));
        if (fastWidth > 0.5f)
        {
            var state = g.Save();
            g.SetClip(new RectangleF(rail.X, rail.Y, fastWidth, rail.Height), CombineMode.Intersect);
            using var fastBrush = new SolidBrush(DashboardStyle.Warning);
            g.FillPath(fastBrush, pill);
            g.Restore(state);
        }
        var captions = Row(r, r.Bottom - U(17), U(17));
        TextLine(g, $"Fast {tiers.FastRequestShare}", small, DashboardStyle.Warning, captions);
        TextLine(g, $"标准 {tiers.StandardRequestShare}", small, DashboardStyle.Accent, captions, TextFormatFlags.Right);
    }

    private static string BuildCompactTierTip(SpeedTierSummary tiers)
    {
        if (tiers.Fast.Requests == 0) return "";
        string line1 = $"Fast {tiers.Fast.Requests:N0} 次（{tiers.FastRequestShare}） · 标准 {tiers.EstimatedStandard.Requests:N0} 次";
        if (tiers.PricedFast == 0) return line1;
        return $"{line1}\nFast 加价约 ${tiers.PremiumUsd:N2}（详看统计详情）";
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string tip = "";
        if (tierArea.Contains(e.Location)) tip = tierTip;
        else if (data is { PeriodTotals.Requests: > 0 } d && costArea.Contains(e.Location)
            && (d.PeriodCost.Unpriced > 0 || d.PeriodCost.ReferencePriced > 0))
        {
            tip = $"已计价 {d.PeriodCost.Priced:N0} 次 · 未计价 {d.PeriodCost.Unpriced:N0} 次";
        }
        tips.SetToolTip(this, tip);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            dataMotion.Dispose();
            tips.Dispose();
            small.Dispose();
            label.Dispose();
            number.Dispose();
            wideNumber.Dispose();
            unit.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class PaybackButton : Button
    {
        private readonly SpringValue edge = new(0, response: .16, tolerance: .005);
        private readonly UiSpring feedback;
        private bool over, pressed;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Positive { get; set; }

        public PaybackButton()
        {
            feedback = new(this, (dt, immediate) =>
            {
                bool moving = edge.Advance(dt * (edge.Target == 0 ? 1.25 : 1), immediate);
                Invalidate();
                return moving;
            });
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        private void UpdateFeedback()
        {
            double target = over && Enabled ? (pressed ? .8 : .4) : 0;
            if (edge.Target == target) return;
            edge.Retarget(target);
            feedback.Start();
        }

        protected override void OnMouseEnter(EventArgs e) { over = true; UpdateFeedback(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; UpdateFeedback(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { pressed = true; UpdateFeedback(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { pressed = false; UpdateFeedback(); }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && pressed) { pressed = false; UpdateFeedback(); }
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnVisibleChanged(EventArgs e)
        {
            if (!Visible && (over || pressed)) { over = pressed = false; UpdateFeedback(); }
            base.OnVisibleChanged(e);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) feedback.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(DashboardStyle.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = Rectangle.Inflate(ClientRectangle, -1, -1);
            if (rect.Width <= 1 || rect.Height <= 1) return;
            using var path = FluentGeometry.Rounded(rect, rect.Height / 2f);
            using var brush = new SolidBrush(Positive ? DashboardStyle.SuccessTint : DashboardStyle.AccentTint);
            g.FillPath(brush, path);
            if (Focused && ShowFocusCues)
            {
                using var pen = new Pen(DashboardStyle.Accent);
                g.DrawPath(pen, path);
            }
            else if (edge.Value > 0)
            {
                var ink = Positive ? DashboardStyle.Success : DashboardStyle.AccentBadgeText;
                using var pen = new Pen(Color.FromArgb((int)Math.Round(255 * Math.Clamp(edge.Value, 0, 1)), ink));
                g.DrawPath(pen, path);
            }
            TextLine(g, Text, Font, Positive ? DashboardStyle.Success : DashboardStyle.AccentBadgeText, Rectangle.Inflate(rect, -3, 0), TextFormatFlags.HorizontalCenter);
        }
    }
}
