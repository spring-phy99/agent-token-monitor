using System.Drawing.Drawing2D;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal static class ProfessionalSummary
{
    internal static float Paint(Graphics g, Rectangle bounds, UsageTotals totals, CostSummary cost, bool compact, bool details,
        int hoveredColumn = -1,
        string[]? previousDisplayValues = null, double odometerProgress = 1.0, int[]? directions = null,
        float? hoverSpotlightX = null, float hoverSpotlightAlpha = 0f,
        (string Text, bool Positive)[]? costBadges = null, Color? background = null)
    {
        g.Clear(background ?? DashboardStyle.Ground);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float cell = bounds.Width / 4f, primaryHeight = bounds.Height - (details ? 44 : 0);
        string[] names = ["总 Token", "费用估算 · USD", "缓存命中率", "模型请求"];
        // Fit typography strictly against target values so rolling digits never jitter font size.
        string[] Values(bool abbreviated) => [UsageDisplay.Tokens(totals.Total, abbreviated), cost.Display,
            totals.CachePercent is decimal rate ? rate.ToString("F2") + "%" : "—", UsageDisplay.Number(totals.Requests, abbreviated)];
        var shortValues = Values(true); var fullValues = Values(false);
        string[] targetValues = compact ? shortValues : fullValues;

        using var label = Presentation.TextFont(8.5f);
        using var ink = new SolidBrush(DashboardStyle.Ink); using var muted = new SolidBrush(DashboardStyle.Muted);
        using var edge = new Pen(DashboardStyle.Hairline);
        float size = 11;
        foreach (float candidate in new[] { 21f, 20, 18, 16, 14, 12, 11 })
        {
            using var measure = Presentation.NumberFont(candidate);
            if (Enumerable.Range(0, 4).All(i => new[] { shortValues[i], fullValues[i] }.All(value =>
                g.MeasureString(value, measure).Width <= cell - 26))) { size = candidate; break; }
        }
        using var number = Presentation.NumberFont(size); using var unit = Presentation.TextFont(Math.Max(9, size * .64f));
        using var digits = StringFormat.GenericTypographic;
        float Ascent(Font f) => f.SizeInPoints * g.DpiY / 72 * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);

        // UI Moments gliding column hover spotlight cue (smoothly tracks pointer across KPI cells).
        float spotAlpha = hoverSpotlightX.HasValue ? Math.Clamp(hoverSpotlightAlpha, 0f, 1f) : hoveredColumn is >= 0 and < 4 ? 1f : 0f;
        if (spotAlpha > 0.02f && !SystemInformation.HighContrast)
        {
            float spotX = hoverSpotlightX ?? (hoveredColumn * cell + 3);
            var prevSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var hoverBox = new RectangleF(spotX, 3, Math.Max(1, cell - 6), Math.Max(1, primaryHeight - 8));
            using var hoverPath = FluentGeometry.Rounded(hoverBox, 8);
            Color baseTone = DashboardStyle.Header;
            using var hoverBrush = new SolidBrush(Color.FromArgb((int)Math.Round(spotAlpha * 255), baseTone));
            g.FillPath(hoverBrush, hoverPath);
            g.SmoothingMode = prevSmooth;
        }

        bool useOdometer = previousDisplayValues is { Length: 4 } && odometerProgress < 1;
        float lineHeight = number.GetHeight(g);
        for (int i = 0; i < 4; i++)
        {
            float x = i * cell + (i == 0 ? 8 : 16);
            if (i > 0) g.DrawLine(edge, i * cell, 12, i * cell, primaryHeight - 12);
            g.DrawString(names[i], label, i == hoveredColumn ? ink : muted, x, 7);
            if (i == 1 && costBadges is { Length: > 0 })
            {
                float labelRight = x + g.MeasureString(names[i], label).Width + 4;
                float maxRight = (i + 1) * cell - 10;
                using var badgeFont = Presentation.TextFont(8);
                float gap = 5f * g.DpiX / 96;
                float fullWidth = costBadges.Sum(b => g.MeasureString(b.Text, badgeFont).Width + gap * 2)
                    + (costBadges.Length - 1) * gap;
                float badgeHeight = badgeFont.GetHeight(g) + 3;
                float footY = 28 + lineHeight;
                if (fullWidth > maxRight - labelRight && primaryHeight - footY >= badgeHeight)
                    DrawSubscriptionBadges(g, new RectangleF(x, footY, maxRight - x, badgeHeight), costBadges);
                else
                    DrawSubscriptionBadges(g, new RectangleF(labelRight, 4, maxRight - labelRight, badgeHeight), costBadges);
            }
            const float valueY = 28;
            if (useOdometer && CanRoll(previousDisplayValues![i], targetValues[i]))
            {
                int dir = directions is { Length: 4 } && directions[i] != 0 ? directions[i] : 1;
                DrawOdometerValue(g, previousDisplayValues[i], targetValues[i], odometerProgress, dir, x, valueY, Math.Max(1, cell - 20), lineHeight, number, unit, Ascent(number) - Ascent(unit));
            }
            else
            {
                string value = targetValues[i], suffix = "";
                if (value.EndsWith(" 万") || value.EndsWith(" 亿")) { suffix = value[^1..]; value = value[..^2]; }
                g.DrawString(value, number, ink, x, valueY, digits);
                if (suffix.Length > 0)
                {
                    float width = g.MeasureString(value, number, PointF.Empty, digits).Width;
                    g.DrawString(suffix, unit, muted, x + width + 4, valueY + Ascent(number) - Ascent(unit), digits);
                }
            }
        }
        if (details)
        {
            string[] labels = ["输入 · 含缓存", "缓存 · 输入子集", "输出 · 含推理", "推理 · 输出子集"];
            decimal[] extra = [totals.Input, totals.Cached, totals.Output, totals.Reasoning];
            using var detailNumber = Presentation.TextFont(10.5f);
            using var note = Presentation.TextFont(8);
            using var trim = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            for (int i = 0; i < 4; i++)
            {
                float x = i * cell + (i == 0 ? 8 : 16);
                g.DrawString(labels[i], note, muted, x, primaryHeight + 2);
                g.DrawString(UsageDisplay.Tokens(extra[i], compact), detailNumber, ink,
                    new RectangleF(x, primaryHeight + 17, Math.Max(1, cell - 24), 24), trim);
            }
        }
        g.DrawLine(edge, 8, bounds.Height - 1, bounds.Width - 8, bounds.Height - 1);
        return size;
    }

    // In the wide summary only the inset hairlines separate the four metrics. Short/narrow
    // spaces use a ledger instead, keeping the fee and its subscriptions in one hit target.
    private static bool FitsMetricGrid(Rectangle bounds, float dpiScale) =>
        bounds.Width >= 248 * dpiScale && bounds.Height >= 148 * dpiScale;

    internal static RectangleF SidebarCell(Rectangle bounds, int index, bool subscriptions, float dpiScale)
    {
        if (FitsMetricGrid(bounds, dpiScale))
        {
            float width = bounds.Width / 2f;
            float split = bounds.Height * (subscriptions ? .58f : .5f);
            return new(bounds.X + index % 2 * width, bounds.Y + (index < 2 ? 0 : split),
                width, index < 2 ? split : bounds.Height - split);
        }
        int badgeUnits = subscriptions ? 2 : 0;
        float unit = bounds.Height / (10f + badgeUnits);
        int start = index switch { 0 => 0, 1 => 3, 2 => 6 + badgeUnits, _ => 8 + badgeUnits };
        int height = index switch { 0 => 3, 1 => 3 + badgeUnits, _ => 2 };
        return new(bounds.X, bounds.Y + start * unit, bounds.Width, height * unit);
    }

    internal static float PaintSidebar(Graphics g, Rectangle bounds, UsageTotals totals, CostSummary cost, bool compact,
        int hoveredColumn, string[]? previousDisplayValues, double odometerProgress, int[] directions,
        (string Text, bool Positive)[] costBadges, Color background, float feeHover = 0)
    {
        g.Clear(background);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        string[] names = ["总 Token", "费用估算 · USD", "缓存命中率", "模型请求"];
        string[] Values(bool abbreviated) => [UsageDisplay.Tokens(totals.Total, abbreviated), cost.Display,
            totals.CachePercent is decimal rate ? rate.ToString("F2") + "%" : "—", UsageDisplay.Number(totals.Requests, abbreviated)];
        var fullValues = Values(false);
        var shortValues = Values(true);
        var values = compact ? shortValues : fullValues;

        float dpiScale = g.DpiX / 96f;
        float pad = 8f * dpiScale;
        bool grid = FitsMetricGrid(bounds, dpiScale);
        bool subscriptions = costBadges.Length > 0;
        using var label = Presentation.TextFont(9);
        using var ink = new SolidBrush(DashboardStyle.Ink);
        using var muted = new SolidBrush(DashboardStyle.Muted);
        using var accent = new SolidBrush(DashboardStyle.AccentBadgeText);
        using var digits = StringFormat.GenericTypographic;
        float maxLabel = names.Max(name => g.MeasureString(name, label).Width);
        var first = SidebarCell(bounds, 0, subscriptions, dpiScale);
        float valueWidth = Math.Max(1f, grid ? first.Width - 2 * pad : bounds.Width - maxLabel - pad * 3);
        float badgeHeight = subscriptions ? label.GetHeight(g) + 3 * dpiScale : 0;
        float primaryHeight = grid ? first.Height - label.GetHeight(g) - badgeHeight - 1.5f * pad : first.Height;
        using var measure = Presentation.NumberFont(18);
        float maxNumber = Math.Max(1, fullValues.Concat(shortValues).Max(value => g.MeasureString(value, measure).Width));
        float scale = Math.Min(valueWidth / maxNumber, primaryHeight / measure.GetHeight(g));
        float pointSize = Math.Clamp(18 * scale, 6, 18);
        using var primary = Presentation.NumberFont(pointSize);
        using var secondary = Presentation.NumberFont(Math.Min(grid ? 15 : 12, pointSize));
        using var unit = Presentation.TextFont(Math.Min(10, pointSize));
        using var hairline = new Pen(DashboardStyle.Hairline);
        if (feeHover > .01f && !SystemInformation.HighContrast)
        {
            var fee = SidebarCell(bounds, 1, subscriptions, dpiScale);
            fee.Inflate(-2 * dpiScale, -2 * dpiScale);
            if (fee.Width > 0 && fee.Height > 0)
            {
                using var surface = new SolidBrush(Color.FromArgb((int)(150 * Math.Clamp(feeHover, 0f, 1f)), DashboardStyle.Header));
                using var path = FluentGeometry.Rounded(fee, 6f * dpiScale);
                g.FillPath(surface, path);
            }
        }
        if (grid)
        {
            g.DrawLine(hairline, first.Right, pad, first.Right, bounds.Bottom - pad);
            g.DrawLine(hairline, pad, first.Bottom, bounds.Right - pad, first.Bottom);
        }

        for (int i = 0; i < values.Length; i++)
        {
            var row = SidebarCell(bounds, i, subscriptions, dpiScale);
            float rowHeight = i < 2 ? primaryHeight : row.Height;
            float centerY = row.Top + rowHeight / 2;
            var font = i < 2 ? primary : secondary;
            var labelBrush = i == 1 && hoveredColumn == i ? accent : muted;
            float labelY = grid ? row.Top + pad / 2 : centerY - label.GetHeight(g) / 2;
            g.DrawString(names[i], label, labelBrush, row.Left + pad, labelY, digits);
            string value = values[i];
            bool hasUnit = value.EndsWith(" 万") || value.EndsWith(" 亿");
            string numeric = hasUnit ? value[..^2] : value;
            float numberWidth = g.MeasureString(numeric, font, PointF.Empty, digits).Width;
            float width = numberWidth + (hasUnit ? 4 + g.MeasureString(value[^1..], unit, PointF.Empty, digits).Width : 0);
            float x = grid ? row.Left + pad : row.Right - pad - width;
            float lineHeight = font.GetHeight(g);
            float y = grid ? labelY + label.GetHeight(g) + 2 * dpiScale : centerY - lineHeight / 2;
            float Ascent(Font f) => f.SizeInPoints * g.DpiY / 72 * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
            float offset = Ascent(font) - Ascent(unit);
            if (odometerProgress < 1 && previousDisplayValues is { Length: 4 } && CanRoll(previousDisplayValues[i], value))
            {
                DrawOdometerValue(g, previousDisplayValues[i], value, odometerProgress, directions[i],
                    x, y, width + 1, lineHeight, font, unit, offset);
            }
            else
            {
                g.DrawString(numeric, font, ink, x, y, digits);
                if (hasUnit) g.DrawString(value[^1..], unit, muted, x + numberWidth + 4, y + offset, digits);
            }
            if (i == 1 && costBadges.Length > 0)
            {
                float badgeTop = grid ? y + lineHeight : row.Top + rowHeight;
                DrawSubscriptionBadges(g, new RectangleF(row.Left + pad, badgeTop, row.Width - 2 * pad, row.Bottom - badgeTop), costBadges, alignLeft: grid);
            }
        }
        return pointSize;
    }

    private static void DrawSubscriptionBadges(Graphics g, RectangleF bounds, (string Text, bool Positive)[] badges, bool alignLeft = false)
    {
        using var font = Presentation.TextFont(8);
        float gap = 5f * g.DpiX / 96f;
        float BadgeWidth(string text) => g.MeasureString(text, font).Width + 2 * gap;
        float width = badges.Sum(b => BadgeWidth(b.Text)) + (badges.Length - 1) * gap;
        float naturalHeight = font.GetHeight(g) + 3f * g.DpiY / 96f;
        float lineGap = 2f * g.DpiY / 96f;
        bool stack = width > bounds.Width && badges.Length > 1
            && naturalHeight * badges.Length + lineGap * (badges.Length - 1) <= bounds.Height
            && badges.All(b => BadgeWidth(b.Text) <= bounds.Width);
        if (width > bounds.Width && !stack)
        {
            // Keep unusually long plan names and multipliers readable in the fee tooltip.
            int count = badges.Length;
            badges = [($"会员回本 · {count} 项", false)];
            width = BadgeWidth(badges[0].Text);
            if (width > bounds.Width)
            {
                badges = [($"+{count}", false)];
                width = BadgeWidth(badges[0].Text);
                if (width > bounds.Width) return;
            }
        }
        float x = alignLeft ? bounds.Left : bounds.Right - width;
        float height = Math.Min(bounds.Height, naturalHeight);
        float blockHeight = stack ? badges.Length * height + (badges.Length - 1) * lineGap : height;
        float y = bounds.Top + (bounds.Height - blockHeight) / 2;
        if (height <= 0) return;
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var (text, positive) in badges)
        {
            float badgeWidth = BadgeWidth(text);
            var rect = new RectangleF(stack ? (alignLeft ? bounds.Left : bounds.Right - badgeWidth) : x, y, badgeWidth, height);
            bool highContrast = SystemInformation.HighContrast;
            using var fill = new SolidBrush(highContrast ? SystemColors.Window : positive ? DashboardStyle.SuccessTint : DashboardStyle.AccentTint);
            using var foreground = new SolidBrush(highContrast ? SystemColors.WindowText : positive ? DashboardStyle.Success : DashboardStyle.AccentBadgeText);
            using var path = FluentGeometry.Rounded(rect, height / 2);
            g.FillPath(fill, path);
            if (highContrast) g.DrawPath(SystemPens.WindowText, path);
            g.DrawString(text, font, foreground, rect, center);
            if (stack) y += height + lineGap;
            else x += badgeWidth + gap;
        }
        g.SmoothingMode = previous;
    }

    internal static bool CanRoll(string from, string to)
    {
        if (from == to || from.Length != to.Length) return false;
        for (int i = 0; i < from.Length; i++)
            if (from[i] != to[i] && !(char.IsAsciiDigit(from[i]) && char.IsAsciiDigit(to[i]))) return false;
        return true;
    }

    // UI Moments Odometer Stepper inspired directional vertical reel transition.
    internal static void DrawOdometerValue(Graphics g, string fromRaw, string toRaw, double rawProgress, int direction,
        float x, float y, float maxWidth, float lineHeight, Font numberFont, Font unitFont, float unitOffsetY)
    {
        static (string Core, string Suffix) Split(string s) => s.EndsWith(" 万") || s.EndsWith(" 亿") ? (s[..^2], s[^1..]) : (s, "");
        var (fromVal, _) = Split(fromRaw);
        var (toVal, toSuffix) = Split(toRaw);

        double eased = Math.Min(1, FeelCurves.OdometerRoll(Math.Clamp(rawProgress, 0, 1)));
        float travel = lineHeight * 0.88f;
        float outAlpha = (float)Math.Clamp(1.0 - rawProgress * 1.45, 0, 1);
        float inAlpha = (float)Math.Clamp(rawProgress * 1.45, 0, 1);
        float inDy = (float)((1.0 - eased) * travel * direction);
        float outDy = (float)(-Math.Min(1.0, rawProgress * 1.25) * travel * direction);

        var savedClip = g.Save();
        g.SetClip(new RectangleF(x - 1, y, maxWidth + 1, lineHeight), CombineMode.Intersect);
        using var digits = StringFormat.GenericTypographic;
        using var steadyBrush = new SolidBrush(DashboardStyle.Ink);
        using var outBrush = new SolidBrush(Color.FromArgb((int)Math.Round(outAlpha * 255), DashboardStyle.Ink));
        using var inBrush = new SolidBrush(Color.FromArgb((int)Math.Round(inAlpha * 255), DashboardStyle.Ink));

        // Keep identical leading prefix rock-steady so currency signs and unchanged digits never jitter.
        int commonPrefix = 0;
        int minLen = Math.Min(fromVal.Length, toVal.Length);
        while (commonPrefix < minLen && fromVal[commonPrefix] == toVal[commonPrefix]) commonPrefix++;

        float cursorX = x;
        if (commonPrefix > 0)
        {
            string prefix = toVal[..commonPrefix];
            g.DrawString(prefix, numberFont, steadyBrush, cursorX, y, digits);
            cursorX += g.MeasureString(prefix, numberFont, PointF.Empty, digits).Width;
        }
        string oldTail = fromVal[commonPrefix..];
        string newTail = toVal[commonPrefix..];
        float targetWidth = g.MeasureString(toVal, numberFont, PointF.Empty, digits).Width;
        var reelClip = g.Save();
        g.SetClip(new RectangleF(cursorX, y, Math.Max(1, x + targetWidth + 2 - cursorX), lineHeight), CombineMode.Intersect);
        if (oldTail.Length > 0 && outAlpha > 0.02f)
            g.DrawString(oldTail, numberFont, outBrush, cursorX, y + outDy, digits);
        if (newTail.Length > 0 && inAlpha > 0.02f)
            g.DrawString(newTail, numberFont, inBrush, cursorX, y + inDy, digits);
        g.Restore(reelClip);

        if (toSuffix.Length > 0)
        {
            using var suffixBrush = new SolidBrush(DashboardStyle.Muted);
            g.DrawString(toSuffix, unitFont, suffixBrush, x + targetWidth + 4, y + unitOffsetY, digits);
        }
        g.Restore(savedClip);
    }
}

internal sealed class UsageInspector : Control
{
    private (string Name, decimal Tokens, Color Color)[] models = [];
    private UsageTotals totals = UsageTotals.Empty;
    private bool compact = true;
    private readonly HoverTip tooltip = new();
    private readonly List<(RectangleF Bounds, string Tip)> hitAreas = [];
    private int hoveredArea = -1;

    private SpringValue[] shares = [];
    private readonly SpringBounds hoverPill = new(RectangleF.Empty, .16);
    private readonly SpringValue hoverPillAlpha = new(0, response: .15, tolerance: .01);
    private readonly SpringValue[] trackHeights = [new(4, .16, .04), new(4, .16, .04), new(4, .16, .04), new(4, .16, .04)];
    private bool hoverInitialized;
    private readonly UiSpring barMotion;
    private readonly UiSpring hoverMotion;

    internal decimal DisplayedTotal => totals.Total;
    internal int ModelCount => models.Length;
    internal bool BarsAnimating => barMotion.Running;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool EmbeddedInCard { get; set; }
    internal void RefreshTheme()
    { barMotion.Finish(); hoverMotion.Finish(); models = models.Select(m => (m.Name, m.Tokens, ModelPalette.For(m.Name))).ToArray(); Invalidate(); }

    public UsageInspector()
    {
        DoubleBuffered = true; Dock = DockStyle.Fill; Margin = Padding.Empty;
        AccessibleName = "筛选范围的模型构成与用量细分";
        barMotion = new(this, StepBars);
        hoverMotion = new(this, StepHover);
        MouseMove += (_, e) =>
        {
            int hit = -1;
            for (int i = 0; i < hitAreas.Count; i++)
                if (hitAreas[i].Bounds.Contains(e.Location)) { hit = i; break; }
            if (hit == hoveredArea) return;
            hoveredArea = hit;
            tooltip.SetToolTip(this, hit >= 0 ? hitAreas[hit].Tip : "");
            RetargetHover();
        };
        MouseLeave += (_, _) =>
        {
            if (hoveredArea != -1) { hoveredArea = -1; RetargetHover(); }
            tooltip.Dismiss(); tooltip.SetToolTip(this, "");
        };
        Resize += (_, _) => { ResetHover(); Invalidate(); };
    }

    private void RetargetHover()
    {
        for (int i = 0; i < trackHeights.Length; i++) trackHeights[i].Retarget(i == hoveredArea ? 6.0 : 4.0);
        if (hoveredArea >= 0 && hoveredArea < hitAreas.Count)
        {
            var rect = hitAreas[hoveredArea].Bounds;
            if (!hoverInitialized || !UiMotion.Allowed)
            {
                hoverPill.Snap(rect); hoverInitialized = true;
            }
            else hoverPill.Retarget(rect);
            hoverPillAlpha.Retarget(1.0);
        }
        else
        {
            hoverPillAlpha.Retarget(0.0);
        }
        hoverMotion.Start();
    }

    private bool StepHover(double seconds, bool immediate)
    {
        bool moving = hoverPill.Advance(seconds, immediate) | hoverPillAlpha.Advance(seconds, immediate);
        if (hoverPillAlpha.Value == 0 && hoverPillAlpha.Target == 0) hoverInitialized = false;
        for (int i = 0; i < trackHeights.Length; i++) moving |= trackHeights[i].Advance(seconds, immediate);
        Invalidate();
        return moving;
    }

    private bool StepBars(double seconds, bool immediate)
    {
        bool moving = false;
        foreach (var share in shares) moving |= share.Advance(seconds, immediate);
        Invalidate();
        return moving;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { barMotion.Dispose(); hoverMotion.Dispose(); tooltip.Dispose(); }
        base.Dispose(disposing);
    }

    private void ResetHover()
    {
        hoveredArea = -1; hoverInitialized = false;
        hoverPillAlpha.Snap(0); hoverMotion.Finish();
        foreach (var height in trackHeights) height.Snap(4);
        tooltip.SetToolTip(this, "");
    }

    internal void SetFormat(bool abbreviated) { compact = abbreviated; ResetHover(); barMotion.Finish(); Invalidate(); }
    internal void SetData(UsageEntry[] entries, bool abbreviated, string caption)
    {
        SetPreparedData(UsageTotals.Of(entries), entries.GroupBy(e => e.Model).Select(g => (g.Key, g.Sum(e => e.Total))).ToArray(), abbreviated, caption);
    }
    internal void SetPreparedData(UsageTotals value, (string Name, decimal Tokens)[] modelTotals, bool abbreviated, string caption)
    {
        bool formatChanged = compact != abbreviated;
        compact = abbreviated; totals = value; ResetHover();
        var previous = models;
        var groups = modelTotals.Select(g => (g.Name, g.Tokens, Color: ModelPalette.For(g.Name)))
            .OrderByDescending(g => g.Tokens).ThenBy(g => g.Name, StringComparer.Ordinal).ToArray();
        models = groups.Length <= 4 ? groups : groups.Take(3).Append((Name: "其他模型", Tokens: groups.Skip(3).Sum(g => g.Tokens), Color: Color.FromArgb(151, 162, 178))).ToArray();
        AccessibleDescription = caption + "；总量 " + totals.Total.ToString("N0") + " Token。" + string.Join("；", groups.Select(g => g.Name + " " + g.Tokens.ToString("N0")))
            + $"。输入 {totals.Input:N0}；缓存 {totals.Cached:N0}；输出 {totals.Output:N0}；推理 {totals.Reasoning:N0}。缓存与推理分别为输入和输出的子集。";

        var nextShares = new SpringValue[models.Length];
        for (int i = 0; i < models.Length; i++)
        {
            var model = models[i];
            double percent = totals.Total > 0 ? (double)(100m * model.Tokens / totals.Total) : 0;
            int prior = Array.FindIndex(previous, item => item.Name == model.Name);
            nextShares[i] = prior >= 0 ? shares[prior] : new SpringValue(percent, .18, .04);
            nextShares[i].Retarget(percent);
        }
        shares = nextShares;
        barMotion.Start(!formatChanged);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(EmbeddedInCard ? DashboardStyle.Surface : Parent?.BackColor ?? DashboardStyle.Ground);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        hitAreas.Clear();
        using var label = Presentation.TextFont(9f);
        using var number = Presentation.NumberFont(9.5f);
        using var ink = new SolidBrush(DashboardStyle.Ink);
        using var muted = new SolidBrush(DashboardStyle.Muted);
        using var track = new SolidBrush(DashboardStyle.PillTrack);
        using var divider = new Pen(DashboardStyle.Hairline);
        using var left = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var right = new StringFormat(left) { Alignment = StringAlignment.Far };
        float s = g.DpiY / 96f;
        float pad = 14 * s, width = Width - 2 * pad, gutter = 16 * s;
        float line = (float)Math.Ceiling(Math.Max(label.GetHeight(g), number.GetHeight(g)));
        if (width <= 0 || Height < line) return;

        float headingY = 8 * s, y = headingY + line + 6 * s;
        float sectionGap = 12 * s, available = Height - y - sectionGap - 6 * s;
        int modelRows = Math.Max(1, models.Length);
        bool canSplit = width >= 212 * s;
        int modelColumns = canSplit && available < (modelRows + 4) * (line + 7 * s) ? 2 : 1;
        modelRows = (modelRows + modelColumns - 1) / modelColumns;
        int metricColumns = canSplit && available < (modelRows + 4) * (line + 3 * s) ? 2 : 1;
        float rowHeight = Math.Clamp(available / (modelRows + 4 / metricColumns), line, Math.Max(line, 38 * s));

        if (!EmbeddedInCard) g.DrawLine(divider, 0, headingY, 0, Math.Max(headingY, Height - headingY));
        g.DrawString("模型占比", label, muted, new RectangleF(pad, headingY, width, line), left);

        float alpha = (float)Math.Clamp(hoverPillAlpha.Value, 0, 1);
        if (alpha > .02f && hoverPill.Value.Width > 0 && !SystemInformation.HighContrast)
        {
            var rect = hoverPill.Value;
            Color tone = DashboardStyle.Header;
            using var hover = new SolidBrush(Color.FromArgb((int)Math.Round(alpha * 255), tone));
            using var path = FluentGeometry.Rounded(rect, 5 * s);
            g.FillPath(hover, path);
        }

        RectangleF Cell(int i, int columns)
        {
            float w = (width - (columns - 1) * gutter) / columns;
            return new RectangleF(pad + (i % columns) * (w + gutter), y + (i / columns) * rowHeight, w, rowHeight);
        }

        if (models.Length == 0) g.DrawString("暂无用量记录", label, muted, Cell(0, 1), left);
        float shareWidth = (float)Math.Ceiling(g.MeasureString("100.0%", label).Width);
        for (int i = 0; i < models.Length; i++)
        {
            var model = models[i];
            var row = Cell(i, modelColumns);
            decimal percent = totals.Total > 0 ? 100m * model.Tokens / totals.Total : 0;
            string share = percent is > 0 and < .1m ? "<0.1%" : percent.ToString("0.#") + "%";
            float gap = 6 * s;
            float barWidth = Math.Max(0, Math.Min(row.Width * .30f, row.Width - shareWidth - 2 * gap - 82 * s));
            float dotInset = barWidth > 0 ? 0 : 8 * s;
            float nameWidth = Math.Max(1, row.Width - shareWidth - barWidth - dotInset - (barWidth > 0 ? 2 : 1) * gap);
            g.DrawString(ModelChartSeries.Label(model.Name), label, ink, new RectangleF(row.X + dotInset, row.Y, nameWidth, row.Height), left);
            g.DrawString(share, label, i == hoveredArea ? ink : muted, new RectangleF(row.Right - shareWidth, row.Y, shareWidth, row.Height), right);
            if (barWidth > 0)
            {
                float h = Math.Min(barWidth, (float)trackHeights[i].Value * s);
                var bar = new RectangleF(row.X + nameWidth + gap, row.Y + (row.Height - h) / 2, barWidth, h);
                g.FillRectangle(track, bar);
                using var fill = new SolidBrush(model.Color);
                FluentGeometry.FillShare(g, fill, bar, (float)shares[i].Value);
            }
            else
            {
                using var dot = new SolidBrush(model.Color);
                g.FillEllipse(dot, row.X, row.Y + (row.Height - 4 * s) / 2, 4 * s, 4 * s);
            }
            hitAreas.Add((row, Presentation.ShortTip($"{model.Name}\n{UsageDisplay.Tokens(model.Tokens, compact)} Token（{share}）\n精确：{UsageDisplay.Number(model.Tokens, false)}")));
        }

        y += modelRows * rowHeight;
        g.DrawLine(divider, pad, y + sectionGap / 2, pad + width, y + sectionGap / 2);
        y += sectionGap;
        string[] names = ["输入", "其中缓存", "输出", "其中推理"];
        decimal[] values = [totals.Input, totals.Cached, totals.Output, totals.Reasoning];
        for (int i = 0; i < values.Length; i++)
        {
            // In a two-column layout each subset belongs directly below its parent.
            int cellIndex = metricColumns == 2 ? i / 2 + (i % 2) * 2 : i;
            var row = Cell(cellIndex, metricColumns);
            bool shortLabel = row.Width < 138 * s;
            float indent = i % 2 == 0 || shortLabel ? 0 : 10 * s;
            string text = UsageDisplay.Tokens(values[i], compact);
            float valueWidth = Math.Min(g.MeasureString(text, number).Width + 2 * s, row.Width * .7f);
            float labelWidth = Math.Max(1, row.Width - indent - valueWidth - 4 * s);
            string caption = shortLabel && i % 2 == 1 ? names[i][2..] : names[i];
            g.DrawString(caption, label, i % 2 == 0 ? ink : muted,
                new RectangleF(row.X + indent, row.Y, labelWidth, row.Height), left);
            g.DrawString(text, number, ink, new RectangleF(row.Right - valueWidth, row.Y, valueWidth, row.Height), right);
            hitAreas.Add((row, Presentation.ShortTip($"{names[i]}\n{UsageDisplay.TokenTooltip(values[i], compact)}")));
        }
    }
}
