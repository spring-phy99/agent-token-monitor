using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class HomeQuotaCard : HomeOverviewCard
{
    private readonly FluentButton open = DashboardStyle.GhostButton("额度记录 →");
    private readonly HoverTip tip = new();
    private readonly UiSpring barMotion;
    private double barT = 1.0;
    private const double BarDuration = 0.42;
    private double startFive, targetFive, displayFive;
    private double startWeek, targetWeek, displayWeek;
    private QuotaPageSnapshot? snapshot;
    private string? tool;
    private QuotaPoolTrend? codexPool;
    private string footer = "正在读取额度…";
    internal readonly record struct PaintedRow(Rectangle Bounds, Rectangle Title, Rectangle Reset,
        Rectangle MeterLabels, Rectangle Tracks, string Tip);
    private readonly List<PaintedRow> rowTips = [];
    internal IReadOnlyList<PaintedRow> PaintedRows => rowTips;
    internal event Action? OpenRequested;

    internal HomeQuotaCard()
    {
        AccessibleName = "当前剩余额度";
        open.AccessibleName = "额度记录 →";
        open.AutoSize = false;
        open.Click += (_, _) => OpenRequested?.Invoke();
        Controls.Add(open);
        barMotion = new(this, StepBars, () => barT < 1.0);
    }

    private bool StepBars(double seconds, bool immediate)
    {
        if (immediate || barT >= 1.0)
        {
            barT = 1.0;
            displayFive = targetFive;
            displayWeek = targetWeek;
            Invalidate();
            return false;
        }
        barT = Math.Min(1.0, barT + seconds / BarDuration);
        double e = FeelCurves.EaseOutCubic(barT);
        displayFive = startFive + (targetFive - startFive) * e;
        displayWeek = startWeek + (targetWeek - startWeek) * e;
        Invalidate();
        return barT < 1.0;
    }

    private static double ActiveRatio(QuotaTrendPoint? point, bool ambiguous, DateTimeOffset now, int minutes) =>
        !ambiguous && point is { Percent: double remaining } current && !current.IsExpired(now, minutes)
            ? Math.Clamp(remaining / 100d, 0, 1) : 0d;

    internal void SetSnapshot(QuotaPageSnapshot value, string? toolFilter)
    {
        snapshot = value;
        tool = toolFilter;
        UpdateRows();
    }

    internal void SetToolFilter(string? value)
    {
        if (tool == value) return;
        tool = value;
        UpdateRows();
    }

    private bool ToolExcludesCodex => tool is not null && !tool.Equals("Codex", StringComparison.OrdinalIgnoreCase);

    private void UpdateRows()
    {
        var data = snapshot?.Data;
        var primary = data?.Pools ?? QuotaTrendData.Empty(DateTimeOffset.UnixEpoch).Pools;
        codexPool = ToolExcludesCodex ? null : primary.FirstOrDefault(p => p.Tool == "Codex" && p.Pool == "codex");
        var now = data?.AsOf ?? DateTimeOffset.UnixEpoch;
        if (ToolExcludesCodex)
        {
            footer = "仅追踪 Codex 本地额度";
            AccessibleDescription = tool == "CodexDisabled"
                ? "当前已关闭 Codex 统计；可在左侧统计来源中重新开启"
                : $"仅追踪 Codex 本地额度；{tool} 不采集额度";
            Invalidate();
            return;
        }
        var latest = new[] { codexPool?.FiveHour.Latest?.At, codexPool?.Weekly.Latest?.At }.Max();
        footer = snapshot is null ? "正在读取额度…" : snapshot.Error is not null ? "额度读取失败" :
            latest.HasValue ? $"最近观测 {QuotaTrendView.ShortTime(latest.Value)}" :
            codexPool?.AmbiguousAccount == true ? "额度账户待确认" : "暂无本地观测";
        AccessibleDescription = codexPool is { } pool
            ? $"{pool.Label}：5 小时 {QuotaTrendView.SummaryPercent(pool.FiveHour.Latest, pool.AmbiguousAccount, now, 300)}，" +
              $"本周 {QuotaTrendView.SummaryPercent(pool.Weekly.Latest, pool.AmbiguousAccount, now, 10080)}；{footer}"
            : footer;
        double nextFive = codexPool is { } p5 ? ActiveRatio(p5.FiveHour.Latest, p5.AmbiguousAccount, now, 300) : 0d;
        double nextWeek = codexPool is { } pw ? ActiveRatio(pw.Weekly.Latest, pw.AmbiguousAccount, now, 10080) : 0d;
        bool barsChanged = Math.Abs(nextFive - targetFive) > 0.001 || Math.Abs(nextWeek - targetWeek) > 0.001;
        targetFive = nextFive;
        targetWeek = nextWeek;
        if (!barsChanged || !barMotion.CanAnimate)
        {
            startFive = displayFive = targetFive;
            startWeek = displayWeek = targetWeek;
            barT = 1.0;
            barMotion.Finish();
        }
        else
        {
            startFive = displayFive;
            startWeek = displayWeek;
            barT = 0.0;
            barMotion.Start(true);
        }
        Invalidate();
    }

    private static string Reset(QuotaTrendPoint? point, bool ambiguous, DateTimeOffset now, bool weekly) => (ambiguous, point) switch
    {
        (true, _) => "账户待确认",
        (_, { ResetsAt: { } at }) when at <= now => weekly ? "周额度待刷新" : "5 小时待刷新",
        (_, { ResetsAt: { } at }) => (weekly ? "周重置 " : "重置 ") + QuotaTrendView.ShortTime(at),
        (_, { ResetHint: { Length: > 0 } hint }) => "观测时约 " + hint,
        _ => weekly ? "周重置 —" : "重置 —"
    };

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (open is null) return;
        int linkWidth = TextRenderer.MeasureText(open.Text, open.Font, Size.Empty, TextFormatFlags.SingleLine).Width + 18;
        open.Bounds = new(Width - Inset - linkWidth, U(5), linkWidth, U(27));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < U(120) || Height < U(110)) return;
        var g = e.Graphics;
        bool compact = Height <= U(232);
        var inner = Rectangle.FromLTRB(Inset, U(compact ? 34 : 38), Width - Inset, Height - U(compact ? 23 : 27));
        using var title = Presentation.BoldTextFont(10.5f);
        using var name = Presentation.BoldTextFont(9f);
        using var valueFont = Presentation.BoldTextFont(compact ? 9.5f : 11f);
        using var small = Presentation.TextFont(8f);
        Write(g, "Codex 剩余额度", title, DashboardStyle.Ink, new(Inset, U(4), Math.Max(1, open.Left - Inset), U(29)));
        rowTips.Clear();
        var rowColor = SystemInformation.HighContrast ? SystemColors.Window :
            DashboardStyle.Tone(Color.FromArgb(247, 246, 242), Color.FromArgb(40, 42, 45));
        if (ToolExcludesCodex || codexPool is not { } pool)
        {
            RoundFill(g, inner, U(10), rowColor);
            int pad = U(12);
            int midY = inner.Top + (inner.Height - name.Height - small.Height - U(4)) / 2;
            bool codexDisabled = tool == "CodexDisabled";
            Write(g, codexDisabled ? "当前已关闭 Codex 统计" : "仅记录 Codex 本地额度", name, DashboardStyle.Muted,
                new(inner.X + pad, midY, Math.Max(1, inner.Width - pad * 2), name.Height), TextFormatFlags.HorizontalCenter);
            Write(g, codexDisabled ? "在左侧「统计来源」中重新开启" : "切回「全部工具」或「Codex」查看", small, DashboardStyle.Muted,
                new(inner.X + pad, midY + name.Height + U(4), Math.Max(1, inner.Width - pad * 2), small.Height), TextFormatFlags.HorizontalCenter);
            Write(g, footer, small, DashboardStyle.Muted, new(Inset, inner.Bottom + U(1), inner.Width, U(21)));
            return;
        }
        var now = snapshot?.Data?.AsOf ?? DateTimeOffset.UnixEpoch;
        int gap = U(compact ? 6 : 8);
        int h = Math.Max(1, (inner.Height - gap) / 2);
        var windows = new (string Label, QuotaTrendPoint? Point, int Minutes, bool Weekly, Color Color)[]
        {
            ("5 小时额度", pool.FiveHour.Latest, 300, false, DashboardStyle.Accent),
            ("本周额度", pool.Weekly.Latest, 10080, true, DashboardStyle.Warning)
        };
        for (int i = 0; i < windows.Length; i++)
        {
            var win = windows[i];
            int top = inner.Top + i * (h + gap);
            int boxH = i == 0 ? h : Math.Max(1, inner.Bottom - top);
            var box = new Rectangle(inner.X, top, inner.Width, boxH);
            RoundFill(g, box, U(10), rowColor);
            int x = box.X + U(11), right = box.Right - U(11), w = Math.Max(1, right - x);
            int titleH = name.Height;
            int lineH = small.Height;
            int valueH = Math.Max(lineH, valueFont.Height);
            int trackH = U(compact ? 4 : 5);
            string reset = Reset(win.Point, pool.AmbiguousAccount, now, win.Weekly);
            int labelW = TextRenderer.MeasureText(g, win.Label, name, Size.Empty, TextFormatFlags.NoPadding).Width;
            int resetW = TextRenderer.MeasureText(g, reset, small, Size.Empty, TextFormatFlags.NoPadding).Width;
            bool separate = labelW + U(6) + resetW > w;
            int headerH = titleH + (separate ? lineH : 0);
            int contentH = headerH + valueH + trackH + U(compact ? 5 : 9);
            int space = Math.Max(0, boxH - contentH);
            int padY = Math.Max(U(compact ? 5 : 8), space / 2);
            int y = box.Top + Math.Min(padY, Math.Max(0, boxH - contentH));
            var headingBounds = new Rectangle(x, y, separate ? w : Math.Max(1, w - resetW - U(4)), titleH);
            Write(g, win.Label, name, DashboardStyle.Ink, headingBounds);
            int resetY = separate ? y + titleH : y + Math.Max(0, (titleH - lineH) / 2);
            int resetX = separate ? x : Math.Max(x, right - resetW);
            var resetBounds = new Rectangle(resetX, resetY, Math.Max(1, right - resetX), lineH);
            Write(g, reset, small, DashboardStyle.Muted, resetBounds,
                separate ? TextFormatFlags.Left : TextFormatFlags.Right);
            int trackY = Math.Min(box.Bottom - U(compact ? 6 : 9) - trackH, box.Bottom - trackH);
            int valueY = Math.Max(resetBounds.Bottom + U(2), trackY - valueH - U(compact ? 3 : 5));
            string value = QuotaTrendView.SummaryPercent(win.Point, pool.AmbiguousAccount, now, win.Minutes);
            string sub = win.Point is { } sample ? QuotaTrendView.ShortTime(sample.At) + " 观测"
                : pool.AmbiguousAccount ? "同一时刻多账户" : "暂无记录";
            int valueW = TextRenderer.MeasureText(g, value, valueFont, Size.Empty, TextFormatFlags.NoPadding).Width;
            int subW = Math.Max(0, w - valueW - U(6));
            if (subW > U(24))
                Write(g, sub, small, DashboardStyle.Muted, new(x, valueY + Math.Max(0, valueH - lineH), subW, lineH));
            Write(g, value, valueFont, DashboardStyle.Ink, new(x + subW, valueY, Math.Max(1, w - subW), valueH), TextFormatFlags.Right);
            var meterLabels = new Rectangle(x, valueY, w, valueH);
            var tracks = new Rectangle(x, trackY, w, trackH);
            RoundFill(g, tracks, Math.Max(2, trackH / 2f), DashboardStyle.PillTrack);
            double shownRatio = i == 0 ? displayFive : displayWeek;
            if (shownRatio > 0.001)
                RoundFill(g, new(x, trackY, (float)(w * Math.Clamp(shownRatio, 0, 1)), trackH), Math.Max(2, trackH / 2f), win.Color);
            string tipText = win.Point is { } observed
                ? $"{QuotaTrendView.FullTime(observed.At)} 观测 · {(observed.Percent is double pct ? $"剩余 {QuotaTrendView.FormatPercent(pct)}" : "读数冲突")}"
                : "";
            rowTips.Add(new(box, headingBounds, resetBounds, meterLabels, tracks, tipText));
        }
        Write(g, footer, small, DashboardStyle.Muted, new(Inset, inner.Bottom + U(1), inner.Width, U(21)));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        tip.SetToolTip(this, rowTips.FirstOrDefault(row => row.Bounds.Contains(e.Location)).Tip ?? snapshot?.Error);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            barMotion.Dispose();
            tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
