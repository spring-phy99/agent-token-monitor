using System.Drawing.Drawing2D;
using CodexTokenMonitor.Core;

namespace CodexTokenMonitor;

// UI Moments Odometer + Breath Orb owner-drawn Label: retains native Label identity, Text and footprint.
internal sealed class OdometerRateLabel : Label
{
    private const double RollDurationSeconds = 0.20;
    private const string UnitSuffix = " tok/s";
    private const TextFormatFlags RateFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
    private string previousText = "— tok/s";
    private double? previousValue;
    private int rollDirection = 1;
    private double rollElapsed = RollDurationSeconds;
    private bool activeStreaming;
    private string? toolBadge;
    private bool toolIsAntigravity;
    private bool stageIsTools;
    private double breathPhase;
    private readonly UiSpring motion;
    private Font? badgeFont;
    private int badgeFontDpi;

    internal bool Rolling => rollElapsed < RollDurationSeconds;
    internal bool Streaming => activeStreaming;
    internal string? ToolBadge => toolBadge;
    internal int StatusWidth => (int)Math.Ceiling(14 * DeviceDpi / 96d);

    public OdometerRateLabel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        motion = new(this, Step);
    }

    private Font GetBadgeFont()
    {
        if (badgeFont is null || badgeFontDpi != DeviceDpi)
        {
            badgeFont?.Dispose();
            badgeFont = Presentation.BoldTextFont(7.2f);
            badgeFontDpi = DeviceDpi;
        }
        return badgeFont;
    }

    internal int BadgeAreaWidth()
    {
        if (string.IsNullOrEmpty(toolBadge)) return 0;
        float scale = DeviceDpi / 96f;
        int textW = TextRenderer.MeasureText(toolBadge, GetBadgeFont(), Size.Empty, RateFlags).Width;
        return textW + (int)Math.Ceiling(11 * scale);
    }

    internal int MeasurePreferredWidth()
    {
        float scale = DeviceDpi / 96f;
        int textW = TextRenderer.MeasureText(Text, Font, Size.Empty, RateFlags).Width;
        return Padding.Horizontal + (activeStreaming ? StatusWidth : 0) + BadgeAreaWidth() + textW + (int)Math.Ceiling(4 * scale);
    }

    internal void UpdateRate(double? value, string text, bool streaming) => UpdateDisplay(value, text, streaming);

    internal void UpdateDisplay(double? value, string text, bool streaming, string? badge = null, bool isAntigravity = false, bool isTools = false)
    {
        bool textChanged = Text != text;
        bool stateChanged = activeStreaming != streaming || toolBadge != badge
            || toolIsAntigravity != isAntigravity || stageIsTools != isTools;
        activeStreaming = streaming;
        toolBadge = badge;
        toolIsAntigravity = isAntigravity;
        stageIsTools = isTools;
        if (textChanged)
        {
            string old = Rolling && rollElapsed < RollDurationSeconds / 2 ? previousText : Text;
            double? oldVal = previousValue;
            Text = text;
            if (!stateChanged && !streaming && motion.CanAnimate && value.HasValue && old != text &&
                text.EndsWith(UnitSuffix, StringComparison.Ordinal) && old.EndsWith(UnitSuffix, StringComparison.Ordinal) &&
                (old == "— tok/s" || ProfessionalSummary.CanRoll(old, text)))
            {
                previousText = old;
                rollDirection = (value ?? 0) >= (oldVal ?? 0) ? 1 : -1;
                rollElapsed = 0;
            }
            else
            {
                previousText = text;
                rollElapsed = RollDurationSeconds;
            }
        }
        else if (stateChanged && Rolling)
        {
            previousText = text;
            rollElapsed = RollDurationSeconds;
        }
        previousValue = value;
        if (!motion.CanAnimate || !Rolling && !activeStreaming)
        { if (motion.Running) motion.Finish(); }
        else if (!motion.Running) motion.Start();
        if (textChanged || stateChanged) Invalidate();
    }

    private bool Step(double seconds, bool immediate)
    {
        if (immediate)
        {
            rollElapsed = RollDurationSeconds;
            previousText = Text;
            Invalidate();
            return false;
        }
        bool keepRunning = false;
        bool rollingFrame = Rolling;
        if (rollingFrame)
        {
            rollElapsed += seconds;
            if (rollElapsed >= RollDurationSeconds) { rollElapsed = RollDurationSeconds; previousText = Text; }
            else keepRunning = true;
        }
        if (activeStreaming && UiMotion.Allowed)
        {
            breathPhase = (breathPhase + seconds * 2.2) % (Math.PI * 2.0);
            keepRunning = true;
        }
        if (rollingFrame) Invalidate();
        else if (activeStreaming) Invalidate(new Rectangle(Padding.Left, 0, StatusWidth, Height));
        return keepRunning;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        bool highContrast = SystemInformation.HighContrast;
        Color bg = highContrast ? SystemColors.Window : Parent?.BackColor ?? DashboardStyle.Surface;
        Color fg = highContrast ? SystemColors.WindowText : DashboardStyle.Ink;
        g.Clear(bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        float scale = DeviceDpi / 96f;
        float cursorX = Padding.Left;
        Color sourceColor = toolIsAntigravity ? DashboardStyle.Success : DashboardStyle.Accent;
        Color liveColor = stageIsTools ? DashboardStyle.Warning : sourceColor;

        // Breath Orb micro-status dot on the left when actively generating or executing tools.
        if (activeStreaming)
        {
            float pulse = UiMotion.Allowed ? (float)(0.5 + 0.5 * Math.Sin(breathPhase)) : 0.75f;
            float cx = cursorX + StatusWidth / 2f, cy = Height / 2f;
            float ringR = (2.4f + pulse * 2.1f) * scale;
            int ringA = Math.Clamp((int)Math.Round((1f - pulse) * 115f), 0, 120);
            if (ringA > 4 && !SystemInformation.HighContrast)
            {
                using var ringPen = new Pen(Color.FromArgb(ringA, liveColor), 1.1f * scale);
                g.DrawEllipse(ringPen, cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
            }
            using var coreBrush = new SolidBrush(SystemInformation.HighContrast ? fg : liveColor);
            g.FillEllipse(coreBrush, cx - 2.1f * scale, cy - 2.1f * scale, 4.2f * scale, 4.2f * scale);
            cursorX += StatusWidth;
            if (e.ClipRectangle.Right <= cursorX) return;
        }

        // Compact source pill badge (AG / CDX) directly on the floating widget.
        if (!string.IsNullOrEmpty(toolBadge))
        {
            var bFont = GetBadgeFont();
            var bSize = TextRenderer.MeasureText(toolBadge, bFont, Size.Empty, RateFlags);
            float padX = 3.5f * scale;
            float pillW = bSize.Width + padX * 2f;
            float pillH = Math.Min(Height - 6f * scale, Math.Max(bSize.Height + 3f * scale, 16f * scale));
            var pillRect = new RectangleF(cursorX, (Height - pillH) / 2f, pillW, pillH);
            Color badgeColor = highContrast ? fg : DashboardStyle.Muted;
            if (!highContrast)
            {
                using var path = FluentGeometry.Rounded(pillRect, pillH / 2f);
                using var fill = new SolidBrush(DashboardStyle.Header);
                g.FillPath(fill, path);
            }
            TextRenderer.DrawText(g, toolBadge, bFont, Rectangle.Round(pillRect), badgeColor,
                RateFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            cursorX += pillW + 4f * scale;
        }

        string target = Text;
        Color textColor = fg;
        int leftInset = (int)Math.Ceiling(cursorX);
        var textArea = new Rectangle(leftInset, 0, Math.Max(0, Width - leftInset - Padding.Right), Height);
        if (!Rolling || !target.EndsWith(UnitSuffix, StringComparison.Ordinal) || !previousText.EndsWith(UnitSuffix, StringComparison.Ordinal))
        {
            TextRenderer.DrawText(g, target, Font, textArea, textColor,
                RateFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        string oldNum = previousText[..^UnitSuffix.Length];
        string newNum = target[..^UnitSuffix.Length];
        var numSize = TextRenderer.MeasureText(g, newNum, Font, Size.Empty, RateFlags);
        int totalW = TextRenderer.MeasureText(g, target, Font, Size.Empty, RateFlags).Width;
        int startX = textArea.Left + Math.Max(0, (textArea.Width - totalW) / 2);
        int baseY = (Height - numSize.Height) / 2;

        double raw = Math.Clamp(rollElapsed / RollDurationSeconds, 0, 1);
        double eased = Math.Min(1, FeelCurves.OdometerRoll(raw));
        float travel = Math.Max(10f, numSize.Height * 0.92f);
        int inDy = (int)Math.Round((1.0 - eased) * travel * rollDirection);
        int outDy = (int)Math.Round(-Math.Min(1.0, raw * 1.25) * travel * rollDirection);

        var savedClip = g.Save();
        g.SetClip(Rectangle.Intersect(textArea, new Rectangle(startX, baseY, numSize.Width, numSize.Height)), CombineMode.Intersect);
        Color Blend(double factor)
        {
            double f = Math.Clamp(factor, 0, 1);
            return Color.FromArgb(
                (int)Math.Round(bg.R + (textColor.R - bg.R) * f),
                (int)Math.Round(bg.G + (textColor.G - bg.G) * f),
                (int)Math.Round(bg.B + (textColor.B - bg.B) * f));
        }
        double outAlpha = Math.Clamp(1.0 - raw * 1.45, 0, 1);
        double inAlpha = Math.Clamp(raw * 1.45, 0, 1);
        if (outAlpha > 0.04)
            TextRenderer.DrawText(g, oldNum, Font, new Point(startX, baseY + outDy), Blend(outAlpha), RateFlags);
        if (inAlpha > 0.04)
            TextRenderer.DrawText(g, newNum, Font, new Point(startX, baseY + inDy), Blend(inAlpha), RateFlags);
        g.Restore(savedClip);
        TextRenderer.DrawText(g, UnitSuffix, Font, new Point(startX + numSize.Width, baseY), textColor, RateFlags);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            motion.Dispose();
            badgeFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class SpeedWindow : ThemedForm
{
    private readonly CancellationTokenSource stop = new();
    private readonly OdometerRateLabel rate = new() { Text = "— tok/s", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Font = Presentation.NumberFont(11), ForeColor = DashboardStyle.Ink, BackColor = DashboardStyle.Surface, Padding = new Padding(6, 0, 6, 0),
        Margin = Padding.Empty, AccessibleName = "最近完成响应平均速度" };
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem sessionMenu = new("选择会话");
    private readonly HoverTip tooltip = new(showWhenInactive: true);
    private readonly System.Windows.Forms.Timer? liveTick;
    private volatile string? selected;
    private Point? dragOffset;
    private Task? worker;
    private int pending;
    private SessionInfo[] shown = [];
    private double? liveAnchorMs;
    private string? liveStage;
    private string? liveBadge;
    private bool liveIsAntigravity;
    internal HoverTip Tooltip => tooltip;
    public SpeedWindow(string home, string? sessionId = null, bool collect = true, string[]? logs = null, string? antigravityHome = null, string? workbuddyHome = null)
    {
        selected = sessionId;
        Text = "Codex / AG 速度"; AccessibleName = "Codex 与 Antigravity 速度";
        Font = Presentation.TextFont(); BackColor = DashboardStyle.Surface; ForeColor = DashboardStyle.Ink;
        AutoScaleMode = AutoScaleMode.Dpi; FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(146, 30); MinimumSize = ClientSize; Padding = new Padding(1);
        ShowInTaskbar = false; ShowIcon = false; ControlBox = false; MinimizeBox = false; MaximizeBox = false;
        StartPosition = FormStartPosition.Manual; TopMost = true;
        Controls.Add(rate);
        menu.Items.Add(sessionMenu); menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("关闭小窗", null, (_, _) => Close());
        sessionMenu.DropDown.MaximumSize = new Size(430, 240);
        ContextMenuStrip = rate.ContextMenuStrip = menu;
        sessionMenu.DropDownOpening += (_, _) => RebuildSessions();
        RebuildSessions();
        rate.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) { dragOffset = PointToClient(rate.PointToScreen(e.Location)); rate.Capture = true; } };
        rate.MouseMove += (_, e) =>
        {
            if (dragOffset is not Point offset || !rate.Capture) return;
            Point pointer = rate.PointToScreen(e.Location); Location = new(pointer.X - offset.X, pointer.Y - offset.Y);
        };
        rate.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) { dragOffset = null; rate.Capture = false; KeepOnScreen(); } };
        rate.MouseCaptureChanged += (_, _) => { if (!rate.Capture) dragOffset = null; };
        tooltip.SetToolTip(rate, "读取中 · 最近完成响应平均速度\n拖动移动；右键选择会话或关闭");
        if (collect)
        {
            liveTick = new System.Windows.Forms.Timer { Interval = 200 };
            liveTick.Tick += (_, _) =>
            {
                if (IsDisposed || liveAnchorMs is not double startMs) return;
                double elapsedMs = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - startMs);
                if (elapsedMs > 120_000) { liveTick.Stop(); return; }
                string verb = liveStage == "tools" ? "工具中" : "生成中";
                SetDisplay(null, $"{verb} {elapsedMs / 1000d:F1}s", streaming: true, badge: liveBadge,
                    isAntigravity: liveIsAntigravity, isTools: liveStage == "tools");
            };
        }
        Shown += (_, _) =>
        {
            // Use the scaled size and native z-order of the shown HWND.
            TopMost = false; TopMost = true;
            Rectangle area = Screen.FromControl(this).WorkingArea;
            Location = new(area.Right - Width - 16, area.Bottom - Height - 16);
        };
        Shown += (_, _) => { if (collect) worker = Task.Run(async () =>
        {
            using var source = new LiveSpeedSource(home, logs, antigravityHome, workbuddyHome);
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
                do
                {
                    try
                    {
                        var now = DateTimeOffset.UtcNow; var reading = source.Poll(selected, now, stop.Token); var found = source.Sessions;
                        Post(() => Present(reading, now, found));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    { Post(() => { ClearLiveTick(); SetRate(null); tooltip.SetToolTip(rate, "读取中断 · 重试中\n拖动移动；右键选择会话或关闭"); AccessibleDescription = "读取中断，等待重试；速度未知。"; }); }
                } while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) { }
        }); };
        FormClosed += (_, _) => { stop.Cancel(); liveTick?.Stop(); liveTick?.Dispose(); tooltip.Dispose(); menu.Dispose(); if (worker is null) stop.Dispose(); else _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default); };
    }
    protected override bool ShowWithoutActivation => true;
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(DashboardStyle.Line);
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }
    private void KeepOnScreen()
    {
        Rectangle area = Screen.FromRectangle(Bounds).WorkingArea;
        Location = new(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }
    private void ClearLiveTick()
    {
        liveAnchorMs = null;
        liveTick?.Stop();
    }
    private void RebuildSessions()
    {
        foreach (ToolStripItem item in sessionMenu.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
        sessionMenu.DropDownItems.Clear();
        Add("自动跟随", null);
        var labels = SessionLabels.Create(shown);
        if (shown.Length > 10)
        {
            sessionMenu.DropDownItems.Add("搜索全部会话…", null, (_, _) => SearchChoicePopup.Open(rate, shown.Cast<object>().ToArray(),
                shown.FirstOrDefault(s => s.Id == selected), item => labels[((SessionInfo)item).Id], item => item.ToString(),
                item => { selected = ((SessionInfo)item).Id; ClearLiveTick(); SetRate(null); }));
            sessionMenu.DropDownItems.Add(new ToolStripSeparator());
        }
        foreach (var session in shown.Take(shown.Length > 10 ? 8 : shown.Length)) Add(labels[session.Id], session.Id);
        void Add(string text, string? id)
        {
            var item = new ToolStripMenuItem(text) { Checked = selected == id, Tag = id };
            item.Click += (_, _) =>
            {
                if (selected == id) return;
                selected = id; ClearLiveTick(); SetRate(null);
                tooltip.SetToolTip(rate, "等待所选会话响应\n拖动移动；右键选择会话或关闭");
            };
            sessionMenu.DropDownItems.Add(item);
        }
    }
    private void SetRate(double? value, bool streaming = false, string? badge = null, bool isAntigravity = false)
        => SetDisplay(value, (value?.ToString("F2") ?? "—") + " tok/s", streaming, badge, isAntigravity, isTools: false);

    private void SetDisplay(double? value, string text, bool streaming, string? badge, bool isAntigravity, bool isTools)
    {
        bool layoutChanged = rate.Text != text || rate.Streaming != streaming || rate.ToolBadge != badge;
        rate.UpdateDisplay(value, text, streaming, badge, isAntigravity, isTools);
        if (!layoutChanged) return;
        // Keep ordinary readings stable; grow only if an active timer or exceptional rate needs more room.
        int width = rate.MeasurePreferredWidth() + Padding.Horizontal;
        if (width > ClientSize.Width) { ClientSize = new(width, ClientSize.Height); KeepOnScreen(); }
    }
    private void Post(Action action)
    {
        if (stop.IsCancellationRequested || !IsHandleCreated || IsDisposed || Interlocked.Exchange(ref pending, 1) != 0) return;
        try { BeginInvoke((Action)(() => { try { if (!IsDisposed && !stop.IsCancellationRequested) action(); } finally { Interlocked.Exchange(ref pending, 0); } })); }
        catch (InvalidOperationException) { Interlocked.Exchange(ref pending, 0); }
    }
    internal void Present(SpeedReading reading, DateTimeOffset now, SessionInfo[] found)
    {
        shown = found;
        if (selected is not null && !found.Any(s => s.Id == selected)) selected = null;
        bool isActive = reading.Active(now);
        bool isAg = reading.Session?.Tool == "Antigravity";
        bool isWb = reading.Session?.Tool == "WorkBuddy";
        double? recentRate = reading.RecentRate(now);
        bool showBadge = reading.Session is not null && (isActive || recentRate.HasValue || selected is not null);
        string? badge = showBadge ? (isAg ? "AG" : isWb ? "WB" : "CDX") : null;
        if (isActive)
        {
            string verb = reading.Stage == "tools" ? "工具中" : "生成中";
            double? elapsed = reading.ActiveElapsedSeconds(now);
            string liveText = elapsed is double sec ? $"{verb} {sec:F1}s" : verb;
            SetDisplay(null, liveText, streaming: true, badge: badge, isAntigravity: isAg, isTools: reading.Stage == "tools");
            liveAnchorMs = reading.StageSince ?? reading.LastEvent;
            liveStage = reading.Stage;
            liveBadge = badge;
            liveIsAntigravity = isAg;
            if (liveTick is not null && liveAnchorMs.HasValue && !liveTick.Enabled) liveTick.Start();
        }
        else
        {
            ClearLiveTick();
            SetRate(recentRate, streaming: false, badge: badge, isAntigravity: isAg);
        }

        string stage = reading.Session is null ? "等待会话" : isActive ? reading.Stage == "tools" ? "工具执行中" : "生成中" : reading.Stage is "generating" or "tools" ? "等待更新" : "空闲";
        double? age = reading.AgeSeconds(now);
        string ageText = age is null ? "等待响应" : age < 1 ? "刚刚更新" : age < 60 ? $"{age:0} 秒前" : age < 3600 ? $"{Math.Floor(age.Value / 60):0} 分钟前" : $"{Math.Floor(age.Value / 3600):0} 小时前";
        string state = stage + " · " + ageText;
        string tool = isAg ? "Antigravity" : isWb ? "WorkBuddy" : "Codex";
        string model = reading.Latest is { Model: { Length: > 0 } m }
            ? (reading.Latest.Effort is { Length: > 0 } eff ? $"{m} ({eff})" : m)
            : "模型未知";
        string ttftPart = reading.Latest?.TtftMs is double ttft ? $" · TTFT {ttft / 1000:F2}s" : "";
        string detail = reading.Latest is { } s ? $"输出 {UsageDisplay.Tokens(s.Usage.Output ?? 0)} Token · 耗时 {(s.DurationMs is double ms ? (ms / 1000).ToString("F2") + " 秒" : "未知")}{ttftPart}\n" + (s.Basis == "stream"
            ? "生成起点计时：从日志提供的生成起点开始，尽量排除前面的等待；不保证等于首个输出 Token 的时间。"
            : "请求起点计时：包含首 Token 等待。") : "尚无已完成的 Token 记录";
        // Keep hover tooltip text free of per-second age churn so Windows native hover popups never flicker or reset.
        string secondLine = reading.Latest is { } last
            ? $"{(isActive ? "上次完成" : "最近响应")}：{(last.Rate is double r ? $"{r:F2} tok/s" : "速度未知")} · {UsageDisplay.Tokens(last.Usage.Output ?? 0)} tok · {(last.DurationMs is double lms ? $"{lms / 1000:F2}s" : "耗时未知")}{ttftPart}"
            : "尚无已完成的 Token 记录";
        tooltip.SetToolTip(rate, Presentation.ShortTip($"{tool} · {model} · {stage}\n{secondLine}\n拖动移动；右键选择会话或关闭", lines: 3, width: 64));
        AccessibleDescription = $"{tool}；{model}；{rate.Text}；{state}；{detail}；每0.5秒读取，速度为最近完成响应平均值；始终置顶；拖动移动，右键选择会话或关闭。"
            + (reading.Unreadable > 0 ? $"不可读文件：{reading.Unreadable}。" : "");
    }
}
