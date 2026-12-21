using System.Drawing.Drawing2D;
using System.ComponentModel;

namespace CodexTokenMonitor;

internal static class FluentGeometry
{
    // Coordinates here are device pixels. Keep a positive subpixel share visible without
    // making the bar height a minimum value on the percentage axis.
    internal static void FillShare(Graphics graphics, Brush brush, RectangleF track, float percent)
    {
        if (percent <= 0 || track.Width <= 0 || track.Height <= 0) return;
        float width = Math.Min(track.Width, Math.Max(1f, MathF.Round(track.Width * Math.Min(percent, 100f) / 100f)));
        graphics.FillRectangle(brush, track.X, track.Y, width, track.Height);
    }

    public static GraphicsPath Rounded(RectangleF rectangle, float radius = 10)
    {
        var path = new GraphicsPath(); float d = Math.Min(radius * 2, Math.Min(rectangle.Width, rectangle.Height));
        if (d <= 0) { path.AddRectangle(rectangle); return path; }
        path.AddArc(rectangle.Left, rectangle.Top, d, d, 180, 90);
        path.AddArc(rectangle.Right - d, rectangle.Top, d, d, 270, 90);
        path.AddArc(rectangle.Right - d, rectangle.Bottom - d, d, d, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - d, d, d, 90, 90); path.CloseFigure(); return path;
    }
    public static void Surface(Graphics g, Rectangle bounds)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Rounded(new RectangleF(.5f, .5f, bounds.Width - 1, bounds.Height - 1));
        using var fill = new SolidBrush(DashboardStyle.Surface); using var border = new Pen(DashboardStyle.Line);
        g.FillPath(fill, shape); g.DrawPath(border, shape);
    }
}

internal enum ButtonActionState { Idle, Busy, Done }

// UI Moments tactile navigation indicator host for the left vertical navigation rail.
internal sealed class RailNavigationPanel : FlowLayoutPanel
{
    private readonly SpringValue indicatorY = new(0, response: .24, tolerance: .12, damping: .90);
    private readonly UiSpring indicatorMotion;
    private bool initialized;
    private Control? activeButton;

    internal bool HasIndicator => initialized && activeButton is not null;
    internal float IndicatorCenterY => (float)indicatorY.Value;

    public RailNavigationPanel()
    {
        indicatorMotion = new(this, (seconds, immediate) =>
        {
            bool moving = indicatorY.Advance(seconds, immediate);
            InvalidateButtons();
            return moving;
        });
        DoubleBuffered = true;
        AutoSize = true;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        Margin = Padding.Empty;
    }

    private void InvalidateButtons()
    {
        foreach (Control c in Controls) if (c is FluentButton) c.Invalidate();
    }

    internal void SetActive(Control button, bool animate = true)
    {
        activeButton = button;
        float targetY = button.Top + button.Height / 2f;
        if (button.Height <= 0) return;
        if (initialized && indicatorY.Target == targetY && (!indicatorMotion.Running || animate && indicatorMotion.CanAnimate)) return;
        if (!animate || !initialized || !IsHandleCreated || !Visible)
        {
            indicatorY.Snap(targetY);
            initialized = true;
            indicatorMotion.Finish();
            InvalidateButtons();
            return;
        }
        indicatorY.Retarget(targetY);
        indicatorMotion.Start(true);
    }

    internal void ClearActive()
    {
        if (activeButton is null) return;
        activeButton = null;
        initialized = false;
        indicatorMotion.Finish();
        InvalidateButtons();
    }

    internal void PaintIndicatorSlice(Control child, Graphics g)
    {
        if (!HasIndicator) return;
        float stretch = indicatorMotion.Running ? Math.Min(Math.Abs((float)indicatorY.Velocity) / 65f, LogicalToDeviceUnits(6)) : 0f;
        float height = LogicalToDeviceUnits(18) + stretch;
        float topInChild = IndicatorCenterY - height / 2f - child.Top;
        if (topInChild + height <= 0 || topInChild >= child.Height) return;
        float width = LogicalToDeviceUnits(3);
        using var pill = FluentGeometry.Rounded(new RectangleF(LogicalToDeviceUnits(2), topInChild, width, height), width / 2);
        using var accentBrush = new SolidBrush(DashboardStyle.Accent);
        g.FillPath(accentBrush, pill);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (indicatorMotion is not null && activeButton is not null) SetActive(activeButton, animate: indicatorMotion.Running);
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        if (indicatorMotion is not null && activeButton is not null) SetActive(activeButton, animate: false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) indicatorMotion.Dispose();
        base.Dispose(disposing);
    }
}

internal class FluentButton : Button
{
    private bool hovered, down;
    private bool selected;
    private readonly SpringColor fill = new(DashboardStyle.Surface, response: .20);
    private readonly SpringValue pressDepth = new(0, response: .16, tolerance: .015);
    private bool painted;
    private readonly UiSpring motion;
    private readonly UiSpring morphMotion;
    private ButtonActionState actionState;
    private double morphElapsed;
    private readonly SpringValue labelVisibility = new(1, response: .10, tolerance: .025);
    private ButtonActionState displayedLabel;
    private float spinAngle;
    private System.Windows.Forms.Timer? doneExpiry;
    private const double CheckDuration = .18;

    internal Color DisplayedFill => fill.Value;
    internal bool AnimationRunning => motion.Running || morphMotion.Running;
    internal string DisplayedLabel => LabelForState(displayedLabel);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Primary { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Ghost { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Danger { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Navigation { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected { get => selected; set { if (selected == value) return; selected = value; UpdateState(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Rail { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public AppSymbol Symbol { get; set; }
    // Reserve one stable width for labels with a changing suffix (e.g. an hourly countdown).
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string? WidthReferenceText { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool UseForeColor { get; set; }

    public FluentButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand;
        motion = new(this, (seconds, immediate) =>
        {
            bool moving = fill.Advance(seconds, immediate) | pressDepth.Advance(seconds, immediate);
            Invalidate();
            return moving;
        });
        morphMotion = new(this, (seconds, immediate) =>
        {
            if (immediate)
            {
                displayedLabel = actionState;
                labelVisibility.Snap(1);
                morphElapsed = CheckDuration;
                Invalidate();
                return false;
            }
            bool moving = labelVisibility.Advance(seconds);
            if (!moving && displayedLabel != actionState)
            {
                // Replace the caption only after it fades out. A second change while
                // fading simply updates the pending caption; nothing jumps to full opacity.
                displayedLabel = actionState;
                labelVisibility.Retarget(1);
                moving = true;
            }
            if (actionState == ButtonActionState.Busy)
            {
                spinAngle = (spinAngle + (float)(seconds * 340.0)) % 360f;
                moving = true;
            }
            if (actionState == ButtonActionState.Done)
            {
                morphElapsed = Math.Min(CheckDuration, morphElapsed + seconds);
                moving |= morphElapsed < CheckDuration;
            }
            Invalidate();
            return moving;
        });
    }

    private string? idleSuffix;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string? IdleSuffix
    {
        get => idleSuffix;
        set
        {
            if (idleSuffix == value) return;
            idleSuffix = value;
            if (actionState == ButtonActionState.Idle) Invalidate();
        }
    }

    private string LabelForState(ButtonActionState state) => state == ButtonActionState.Busy ? "更新中…" : state == ButtonActionState.Done ? "已更新" : string.IsNullOrEmpty(idleSuffix) ? Text : $"{Text} {idleSuffix}";

    private bool LeadingLabel => Navigation || Rail;
    private int IconSize => Math.Clamp(LogicalToDeviceUnits(16), 14, 28);
    private int IconLead => LeadingLabel ? Math.Max(8, LogicalToDeviceUnits(8)) : Math.Max(12, LogicalToDeviceUnits(14));
    private int LabelInset => Symbol == AppSymbol.None ? 8 : IconLead + IconSize + (LeadingLabel ? 6 : 10);

    public override Size GetPreferredSize(Size proposedSize)
    {
        var size = base.GetPreferredSize(proposedSize);
        if (Symbol == AppSymbol.None || !AutoSize) return size;
        var flags = TextFormatFlags.SingleLine | (LeadingLabel ? TextFormatFlags.NoPadding : TextFormatFlags.Default);
        var label = TextRenderer.MeasureText(WidthReferenceText ?? Text, Font, Size.Empty, flags);
        return new Size(Math.Max(size.Width, LabelInset + label.Width + (LeadingLabel ? 4 : 8)), size.Height);
    }

    // UI Moments Copy/Download 3-stage feedback (Idle -> Download Ring Busy -> spring-pop Done -> Idle) with vertical label swap.
    // Preserves Button.Text so automation/tests continue to match the canonical button label.
    internal void SetActionState(ButtonActionState state, double doneHold = 1.35)
    {
        if (actionState == state && state != ButtonActionState.Done) return;
        doneExpiry?.Stop();
        if (state == ButtonActionState.Done && (!IsHandleCreated || !Visible || FindForm()?.WindowState == FormWindowState.Minimized))
            state = ButtonActionState.Idle;
        actionState = state;
        morphElapsed = 0;
        labelVisibility.Retarget(displayedLabel == state ? 1 : 0);
        if (state == ButtonActionState.Busy) spinAngle = 0;
        if (state == ButtonActionState.Done)
        {
            if (doneExpiry is null)
            {
                doneExpiry = new System.Windows.Forms.Timer();
                doneExpiry.Tick += (_, _) => SetActionState(ButtonActionState.Idle);
            }
            doneExpiry.Interval = Math.Max(1, (int)Math.Round(doneHold * 1000));
            doneExpiry.Start();
        }
        UpdateState();
        morphMotion.Start();
    }

    private Color StateFill() => actionState == ButtonActionState.Done
        ? DashboardStyle.Tone(Color.FromArgb(26, 103, 69), Color.FromArgb(48, 115, 82))
        : !Enabled && actionState != ButtonActionState.Busy ? (Ghost ? Parent?.BackColor ?? DashboardStyle.Ground : DashboardStyle.Ground)
        : Rail ? down ? BlendColor(DashboardStyle.Rail, DashboardStyle.Ink, .10) : Selected ? DashboardStyle.Selection : hovered ? BlendColor(DashboardStyle.Rail, DashboardStyle.Ink, .05) : DashboardStyle.Rail
        : Danger ? down ? DashboardStyle.DangerPressed : hovered ? DashboardStyle.DangerHover : DashboardStyle.DangerFill
        : Primary ? down ? BlendColor(DashboardStyle.PrimaryFill, Color.Black, .22) : hovered ? BlendColor(DashboardStyle.PrimaryFill, Color.Black, .1) : DashboardStyle.PrimaryFill
        : Ghost ? down ? DashboardStyle.Pressed : hovered ? DashboardStyle.PillTrack : Selected ? DashboardStyle.AccentTint : Parent?.BackColor ?? DashboardStyle.Ground
        : down ? DashboardStyle.Pressed : Selected ? DashboardStyle.AccentTint : hovered ? DashboardStyle.PillTrack : Navigation ? BackColor : DashboardStyle.PillTrack;

    private void UpdateState(bool immediate = false)
    {
        Color next = StateFill();
        double targetPress = down ? 1.0 : 0.0;
        if (fill.Target == next && pressDepth.Target == targetPress && !immediate) return;
        fill.Retarget(next);
        pressDepth.Retarget(targetPress);
        if (painted && motion is not null)
        {
            if (immediate) { fill.Snap(next); pressDepth.Snap(targetPress); motion.Finish(); }
            else motion.Start(true);
        }
        else { fill.Snap(next); pressDepth.Snap(targetPress); }
        Invalidate();
    }
    internal void RefreshTheme() => UpdateState(true);
    protected override void OnMouseEnter(EventArgs e) { hovered = true; UpdateState(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = down = false; UpdateState(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; UpdateState(true); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; UpdateState(); base.OnMouseUp(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Capture && e.Button == MouseButtons.Left)
        { bool inside = ClientRectangle.Contains(e.Location); if (down != inside) { down = hovered = inside; UpdateState(inside); } }
        base.OnMouseMove(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    { if (!Capture && down) { down = false; UpdateState(); } base.OnMouseCaptureChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); UpdateState(); }
    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible && actionState == ButtonActionState.Done) SetActionState(ButtonActionState.Idle);
        base.OnVisibleChanged(e);
    }
    protected override void Dispose(bool disposing) { if (disposing) { doneExpiry?.Dispose(); morphMotion?.Dispose(); motion?.Dispose(); } base.Dispose(disposing); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(Parent?.BackColor ?? DashboardStyle.Ground); g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!painted) { fill.Snap(StateFill()); pressDepth.Snap(down ? 1 : 0); painted = true; }
        else UpdateState();
        Color background = fill.Value;
        // FeelCurve tactile press micro-inset (~1px) without causing any layout shift.
        float insetPress = !Rail ? (float)(pressDepth.Value * 0.9) : 0f;
        var shapeRect = new RectangleF(.5f + insetPress, .5f + insetPress, Math.Max(1, Width - 1 - insetPress * 2), Math.Max(1, Height - 1 - insetPress * 2));
        using var path = FluentGeometry.Rounded(shapeRect, LogicalToDeviceUnits(8));
        using var brush = new SolidBrush(background); g.FillPath(brush, path);

        if (Parent is RailNavigationPanel navHost) navHost.PaintIndicatorSlice(this, g);
        else if (Rail && Selected)
        {
            using var pill = FluentGeometry.Rounded(new RectangleF(2, (Height - 18) / 2f, 3, 18), 1.5f);
            using var accentBrush = new SolidBrush(DashboardStyle.Accent);
            g.FillPath(accentBrush, pill);
        }
        if (!Rail && !Navigation && !Primary && !Danger && !Ghost && actionState != ButtonActionState.Done)
        {
            using var border = new Pen(hovered && Enabled ? DashboardStyle.Subtle : DashboardStyle.Line);
            g.DrawPath(border, path);
        }
        Color text = actionState == ButtonActionState.Done ? Color.White
            : !Enabled && actionState != ButtonActionState.Busy ? DashboardStyle.Subtle
            : UseForeColor ? ForeColor
            : Danger || Primary ? Color.White
            : Rail ? Selected ? DashboardStyle.Ink : hovered ? DashboardStyle.Ink : DashboardStyle.RailText
            : Ghost ? Selected ? DashboardStyle.AccentBadgeText : hovered ? DashboardStyle.Ink : DashboardStyle.Muted
            : Selected ? DashboardStyle.Accent : DashboardStyle.Ink;
        bool leading = LeadingLabel;
        int iconSize = IconSize;
        int iconLead = IconLead;
        int inset = LabelInset;
        int pressOffsetY = down && !Rail ? 1 : 0;
        var rect = new Rectangle(inset, pressOffsetY, Width - inset - (leading ? 4 : 8), Height);
        var iconBox = new Rectangle(iconLead, (Height - iconSize) / 2 + pressOffsetY, iconSize, iconSize);
        bool boldLabel = Rail && Selected && Font.Style == FontStyle.Regular;
        using Font? ownedBold = boldLabel ? new Font(Font, FontStyle.Bold) : null;
        Font renderFont = ownedBold ?? Font;

        string displayLabel = DisplayedLabel;
        if (actionState == ButtonActionState.Busy && Symbol == AppSymbol.Refresh)
        {
            // UI Moments Download Ring inspired orbiting progress arc around refresh icon.
            using var trackPen = new Pen(Color.FromArgb(65, text), 1.6f);
            using var arcPen = new Pen(text, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            var ringRect = new RectangleF(iconBox.Left + 0.5f, iconBox.Top + 0.5f, iconBox.Width - 1f, iconBox.Height - 1f);
            g.DrawEllipse(trackPen, ringRect);
            float sweep = 110f + 55f * (float)Math.Sin(spinAngle * Math.PI / 180.0);
            g.DrawArc(arcPen, ringRect, spinAngle - 90f, sweep);
        }
        else if (actionState == ButtonActionState.Done)
        {
            float progress = (float)FeelCurves.ToastEnter(Math.Clamp(morphElapsed / CheckDuration, 0, 1));
            float pop = .92f + .08f * progress;
            var saved = g.Save();
            float cx = iconBox.Left + iconBox.Width / 2f, cy = iconBox.Top + iconBox.Height / 2f;
            g.TranslateTransform(cx, cy); g.ScaleTransform(pop, pop); g.TranslateTransform(-cx, -cy);
            DrawAnimatedCheck(g, iconBox, text, progress);
            g.Restore(saved);
        }
        else if (Symbol != AppSymbol.None)
        {
            AppSymbols.Draw(g, Symbol, iconBox, text);
        }
        var labelFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
            | TextFormatFlags.PreserveGraphicsClipping
            | (leading ? TextFormatFlags.Left | TextFormatFlags.NoPadding : TextFormatFlags.HorizontalCenter);
        if (labelVisibility.Value < 1)
        {
            rect.Offset(0, (int)Math.Round((1 - labelVisibility.Value) * LogicalToDeviceUnits(3)));
        }
        TextRenderer.DrawText(g, displayLabel, renderFont, rect, BlendColor(background, text, labelVisibility.Value), labelFlags);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), text, background);
    }

    internal static Color BlendColor(Color from, Color to, double factor)
    {
        double f = Math.Clamp(factor, 0, 1);
        return Color.FromArgb(
            (int)Math.Round(from.R + (to.R - from.R) * f),
            (int)Math.Round(from.G + (to.G - from.G) * f),
            (int)Math.Round(from.B + (to.B - from.B) * f));
    }

    internal static void DrawAnimatedCheck(Graphics g, RectangleF box, Color color, float progress)
    {
        if (progress <= 0.01f) return;
        float x0 = box.Left + box.Width * 0.18f, y0 = box.Top + box.Height * 0.52f;
        float x1 = box.Left + box.Width * 0.42f, y1 = box.Top + box.Height * 0.76f;
        float x2 = box.Left + box.Width * 0.84f, y2 = box.Top + box.Height * 0.26f;
        using var pen = new Pen(color, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (progress <= 0.42f)
        {
            float t = progress / 0.42f;
            g.DrawLine(pen, x0, y0, x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
        }
        else
        {
            float t = (progress - 0.42f) / 0.58f;
            g.DrawLines(pen, [new PointF(x0, y0), new PointF(x1, y1), new PointF(x1 + (x2 - x1) * t, y1 + (y2 - y1) * t)]);
        }
    }
}

internal enum AppSymbol { None, Overview, Project, Models, Sessions, Clock, Settings, Export, Refresh, Live, Details, Subscription, Warning }

internal static class AppSymbols
{
    public static void Draw(Graphics g, AppSymbol kind, Rectangle box, Color color)
    {
        var saved = g.Save(); g.TranslateTransform(box.X, box.Y); g.ScaleTransform(box.Width / 20f, box.Height / 20f);
        using var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (kind)
        {
            case AppSymbol.Overview: g.DrawRectangle(pen, 2, 11, 3, 6); g.DrawRectangle(pen, 8, 7, 3, 10); g.DrawRectangle(pen, 14, 2, 3, 15); break;
            case AppSymbol.Project: g.DrawLines(pen, [new(2, 5), new(2, 16), new(18, 16), new(18, 6), new(9, 6), new(7, 3), new(2, 3), new(2, 5)]); break;
            case AppSymbol.Models: g.DrawPolygon(pen, [new(10, 2), new(18, 6), new(10, 10), new(2, 6)]); g.DrawLines(pen, [new(2, 10), new(10, 14), new(18, 10)]); g.DrawLines(pen, [new(2, 14), new(10, 18), new(18, 14)]); break;
            case AppSymbol.Sessions: g.DrawRectangle(pen, 2, 2, 7, 6); g.DrawRectangle(pen, 11, 12, 7, 6); g.DrawLines(pen, [new(5, 9), new(5, 15), new(10, 15)]); break;
            case AppSymbol.Clock: g.DrawEllipse(pen, 2, 2, 16, 16); g.DrawLines(pen, [new(10, 5), new(10, 10), new(14, 12)]); break;
            case AppSymbol.Refresh: g.DrawArc(pen, 3, 3, 14, 14, 40, 285); g.DrawLines(pen, [new(17, 2), new(17, 7), new(12, 7)]); break;
            case AppSymbol.Export: g.DrawLines(pen, [new(3, 11), new(3, 17), new(17, 17), new(17, 11)]); g.DrawLine(pen, 10, 2, 10, 12); g.DrawLines(pen, [new(6, 8), new(10, 12), new(14, 8)]); break;
            case AppSymbol.Live: g.DrawLines(pen, [new(1, 11), new(5, 11), new(8, 4), new(12, 17), new(15, 9), new(19, 9)]); break;
            case AppSymbol.Details: g.DrawEllipse(pen, 2, 2, 16, 16); g.DrawLine(pen, 10, 9, 10, 14); g.DrawEllipse(pen, 9.5f, 5, 1, 1); break;
            case AppSymbol.Warning: g.DrawPolygon(pen, [new PointF(10, 2.5f), new PointF(18, 17), new PointF(2, 17)]); g.DrawLine(pen, 10, 7.5f, 10, 12); g.DrawEllipse(pen, 9.5f, 14.2f, 1, 1); break;
            case AppSymbol.Subscription: g.DrawRectangle(pen, 2, 4, 16, 12); g.DrawLine(pen, 2, 8, 18, 8); g.DrawLine(pen, 5, 13, 9, 13); break;
            default: g.DrawEllipse(pen, 4, 4, 12, 12); g.DrawEllipse(pen, 8, 8, 4, 4); break;
        }
        g.Restore(saved);
    }
}

internal sealed class RailBrand : Control
{
    public RailBrand() { DoubleBuffered = true; Height = 54; Dock = DockStyle.Fill; BackColor = DashboardStyle.Rail; Margin = Padding.Empty; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor); e.Graphics.DrawIcon(AppBranding.WindowIcon, new Rectangle(5, 5, 25, 25));
        using var title = new Font("Segoe UI", 12, FontStyle.Bold); using var caption = new Font("Segoe UI", 7.5f);
        TextRenderer.DrawText(e.Graphics, "Agent", title, new Point(37, 0), DashboardStyle.Ink);
        TextRenderer.DrawText(e.Graphics, "Token Monitor", caption, new Point(38, 23), DashboardStyle.Muted);
    }
}

internal sealed class RailDivider : Control
{
    public RailDivider() { DoubleBuffered = true; Height = 1; Width = 128; Margin = new Padding(1, 6, 1, 6); TabStop = false; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? DashboardStyle.Rail);
        using var pen = new Pen(DashboardStyle.Line);
        e.Graphics.DrawLine(pen, 4, 0, Width - 4, 0);
    }
}

// .NET WinForms TextBox already renders PlaceholderText natively; do not also send
// Win32 EM_SETCUEBANNER (0x1501), which paints a second offset copy and causes text ghosting.
internal sealed class CueTextBox : TextBox { }

internal sealed class SurfaceTextFrame : Panel
{
    private readonly TextBox input;
    private readonly bool showSearchIcon;
    private bool clearHovered;
    private Rectangle ClearRect => new(Width - 24, (Height - 18) / 2, 18, 18);
    private bool ShowClear => showSearchIcon && input.TextLength > 0;

    public SurfaceTextFrame(TextBox input, bool showSearchIcon = false)
    {
        this.input = input;
        this.showSearchIcon = showSearchIcon;
        DoubleBuffered = true; Size = new Size(input.Width, 34); BackColor = DashboardStyle.Surface; Margin = Padding.Empty;
        input.BorderStyle = BorderStyle.None; input.BackColor = DashboardStyle.Surface;
        input.Location = new Point(showSearchIcon ? 28 : 11, 8);
        input.Width = Width - (showSearchIcon ? 38 : 22);
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        Controls.Add(input);
        input.GotFocus += (_, _) => Invalidate();
        input.LostFocus += (_, _) => Invalidate();
        input.TextChanged += (_, _) => { UpdateInputBounds(); Invalidate(); };
    }
    private void UpdateInputBounds()
    {
        int left = showSearchIcon ? 28 : 11;
        int rightPad = ShowClear ? 28 : 11;
        input.SetBounds(left, Math.Max(0, (Height - input.PreferredHeight) / 2), Math.Max(1, Width - left - rightPad), input.PreferredHeight);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        UpdateInputBounds();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool over = ShowClear && ClearRect.Contains(e.Location);
        if (over != clearHovered) { clearHovered = over; Cursor = over ? Cursors.Hand : Cursors.IBeam; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        if (clearHovered) { clearHovered = false; Cursor = Cursors.Default; Invalidate(); }
        base.OnMouseLeave(e);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && ShowClear && ClearRect.Contains(e.Location))
        {
            input.Clear();
            input.Focus();
            return;
        }
        input.Focus();
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent?.BackColor ?? DashboardStyle.Ground);
        using var path = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 7);
        using var fill = new SolidBrush(DashboardStyle.Surface); using var edge = new Pen(ContainsFocus ? DashboardStyle.Accent : DashboardStyle.Line);
        g.FillPath(fill, path); g.DrawPath(edge, path);
        if (showSearchIcon)
        {
            using var iconPen = new Pen(ContainsFocus ? DashboardStyle.Accent : DashboardStyle.Muted, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            float cy = Height / 2f;
            g.DrawEllipse(iconPen, 10f, cy - 5.5f, 9f, 9f);
            g.DrawLine(iconPen, 17.5f, cy + 2f, 21f, cy + 5.5f);
        }
        if (ShowClear)
        {
            var r = ClearRect;
            if (clearHovered)
            {
                using var hoverBg = new SolidBrush(DashboardStyle.PillTrack);
                g.FillEllipse(hoverBg, r);
            }
            using var xPen = new Pen(clearHovered ? DashboardStyle.Ink : DashboardStyle.Muted, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(xPen, r.Left + 5.5f, r.Top + 5.5f, r.Right - 5.5f, r.Bottom - 5.5f);
            g.DrawLine(xPen, r.Right - 5.5f, r.Top + 5.5f, r.Left + 5.5f, r.Bottom - 5.5f);
        }
    }
}

internal sealed class FilterSurface : FlowLayoutPanel
{
    public FilterSurface() { DoubleBuffered = true; BackColor = DashboardStyle.Surface; }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? DashboardStyle.Ground);
    }
}

// UI Moments Stroke Checklist inspired checkbox: todo-pop micro-scale spring + progressive stroke checkmark + hover ring.
internal sealed class ModernCheckBox : CheckBox
{
    private bool hovered, down, painted;
    private readonly SpringValue checkProgress = new(0, response: .17, tolerance: .008);
    private readonly SpringValue popScale = new(1, response: .18, tolerance: .004);
    private readonly SpringColor boxFill = new(DashboardStyle.Surface, response: .18);
    private readonly UiSpring motion;

    public ModernCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        Cursor = Cursors.Hand;
        motion = new(this, (seconds, immediate) =>
        {
            bool moving = checkProgress.Advance(seconds, immediate)
                | popScale.Advance(seconds, immediate)
                | boxFill.Advance(seconds, immediate);
            Invalidate();
            return moving;
        });
    }

    private Color TargetFill => SystemInformation.HighContrast ? Checked ? SystemColors.Highlight : SystemColors.Window
        : Checked ? DashboardStyle.PrimaryFill : DashboardStyle.Surface;

    internal void RefreshTheme() => UpdateVisual(animate: false);

    private void UpdateVisual(bool animate)
    {
        boxFill.Retarget(TargetFill);
        checkProgress.Retarget(Checked ? 1 : 0);
        if (animate && painted && UiMotion.Allowed)
        {
            // Start from the shape on screen, including when the user reverses the toggle mid-flight.
            if (!motion.Running) popScale.Impulse(Checked ? -3.0 : -1.5);
            motion.Start(true);
        }
        else { boxFill.Snap(TargetFill); checkProgress.Snap(Checked ? 1 : 0); popScale.Snap(1.0); motion.Finish(); }
        Invalidate();
    }

    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); UpdateVisual(animate: painted && IsHandleCreated && Visible); }
    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void Dispose(bool disposing) { if (disposing) motion.Dispose(); base.Dispose(disposing); }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        return new(text.Width + LogicalToDeviceUnits(28), Math.Max(LogicalToDeviceUnits(26), text.Height + LogicalToDeviceUnits(6)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(Parent?.BackColor ?? DashboardStyle.Ground); g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!painted) { boxFill.Snap(TargetFill); checkProgress.Snap(Checked ? 1 : 0); popScale.Snap(1); painted = true; }
        float scale = (float)Math.Clamp(popScale.Value * (down ? 0.90 : 1.0), 0.78, 1.14);
        float size = LogicalToDeviceUnits(16) * scale;
        float cx = LogicalToDeviceUnits(11), cy = Height / 2f;
        var box = new RectangleF(cx - size / 2f, cy - size / 2f, size, size);
        if (hovered && Enabled && !SystemInformation.HighContrast)
        {
            var halo = RectangleF.Inflate(box, LogicalToDeviceUnits(2), LogicalToDeviceUnits(2));
            using var haloPath = FluentGeometry.Rounded(halo, LogicalToDeviceUnits(6));
            using var haloBrush = new SolidBrush(Color.FromArgb(DashboardStyle.IsDark ? 32 : 20, DashboardStyle.Accent));
            g.FillPath(haloBrush, haloPath);
        }
        using var path = FluentGeometry.Rounded(box, LogicalToDeviceUnits(4));
        Color edgeColor = SystemInformation.HighContrast ? SystemColors.WindowText
            : Checked ? TargetFill : hovered ? DashboardStyle.Accent : DashboardStyle.Subtle;
        using var fill = new SolidBrush(boxFill.Value); using var edge = new Pen(edgeColor);
        g.FillPath(fill, path); g.DrawPath(edge, path);
        float progress = (float)Math.Clamp(checkProgress.Value, 0, 1);
        if (progress > 0.02f) FluentButton.DrawAnimatedCheck(g, box, SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White, progress);
        int labelLeft = LogicalToDeviceUnits(25);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(labelLeft, 0, Math.Max(0, Width - labelLeft), Height), Enabled ? ForeColor : DashboardStyle.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
    }
}

internal sealed class FeelToast : Control
{
    private enum Phase { Hidden, Entering, Holding, Exiting }
    private Phase phase;
    private double phaseTime, startOpacity, opacity;
    private string messageText = "";
    private bool success;
    private readonly UiSpring motion;
    private readonly System.Windows.Forms.Timer expiry = new() { Interval = 2200 };
    private readonly Font messageFont = Presentation.TextFont(9f);
    private const double EnterSeconds = .18, ExitSeconds = .14;

    public FeelToast()
    {
        motion = new(this, Step);
        expiry.Tick += (_, _) => BeginExit();
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Visible = false;
        TabStop = false;
        Height = 36;
        Font = messageFont;
    }

    internal void ShowMessage(string message, bool isSuccess = true)
    {
        if (string.IsNullOrWhiteSpace(message) || IsDisposed || Parent is not { Visible: true } ||
            FindForm()?.WindowState == FormWindowState.Minimized) return;
        messageText = message;
        success = isSuccess;
        AccessibleDescription = message;
        int measured = TextRenderer.MeasureText(message, Font).Width + (isSuccess ? 46 : 30);
        Width = Math.Clamp(measured, 120, Math.Max(160, Parent.ClientSize.Width - 60));
        PositionToast();
        Visible = true;
        BringToFront();
        if (phase == Phase.Holding) { Hold(); return; }
        if (phase != Phase.Entering)
        {
            startOpacity = opacity;
            phaseTime = 0;
            phase = Phase.Entering;
        }
        motion.Start();
        Invalidate();
    }

    private void Hold()
    {
        opacity = 1;
        phase = Phase.Holding;
        PositionToast();
        expiry.Stop();
        expiry.Start();
        Invalidate();
    }

    private void BeginExit()
    {
        expiry.Stop();
        if (phase is Phase.Hidden or Phase.Exiting) return;
        startOpacity = opacity;
        phaseTime = 0;
        phase = Phase.Exiting;
        motion.Start();
    }

    private void Dismiss()
    {
        expiry.Stop();
        phase = Phase.Hidden;
        opacity = 0;
        Visible = false;
    }

    private void PositionToast()
    {
        if (Parent is null) return;
        Location = new(Math.Max(12, (Parent.ClientSize.Width - Width) / 2),
            Math.Max(12, Parent.ClientSize.Height - Height - 22 + (int)Math.Round((1 - opacity) * LogicalToDeviceUnits(7))));
    }

    private bool Step(double seconds, bool immediate)
    {
        if (phase is Phase.Hidden or Phase.Holding) return false;
        if (immediate)
        {
            if (phase == Phase.Exiting || !Visible || !IsHandleCreated || FindForm()?.WindowState == FormWindowState.Minimized)
                Dismiss();
            else Hold();
            return false;
        }
        bool entering = phase == Phase.Entering;
        phaseTime += seconds;
        double duration = entering ? EnterSeconds * (1 - startOpacity) : ExitSeconds * startOpacity;
        double t = duration > 0 ? Math.Clamp(phaseTime / duration, 0, 1) : 1;
        if (t >= 1)
        {
            if (entering) Hold(); else Dismiss();
            return false;
        }
        opacity = entering ? startOpacity + (1 - startOpacity) * FeelCurves.ToastEnter(t)
            : startOpacity * (1 - FeelCurves.ToastExit(t));
        PositionToast();
        Invalidate();
        return true;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible && phase != Phase.Hidden) Dismiss();
        base.OnVisibleChanged(e);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (phase != Phase.Hidden) Dismiss();
        base.OnHandleDestroyed(e);
    }

    internal void PerformClickForTest() => OnClick(EventArgs.Empty);

    protected override void OnClick(EventArgs e)
    {
        BeginExit();
        base.OnClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color canvas = Parent?.BackColor ?? DashboardStyle.Ground;
        g.Clear(canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float inset = (float)((1 - opacity) * 2);
        Color fill = SystemInformation.HighContrast ? SystemColors.Highlight :
            DashboardStyle.Tone(Color.FromArgb(46, 47, 43), Color.FromArgb(54, 56, 62));
        Color ink = SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White;
        using var path = FluentGeometry.Rounded(new RectangleF(.5f + inset, .5f + inset * .6f, Math.Max(1, Width - 1 - inset * 2), Math.Max(1, Height - 1 - inset * 1.2f)), 8);
        using var brush = new SolidBrush(FluentButton.BlendColor(canvas, fill, opacity));
        g.FillPath(brush, path);
        int textLeft = 14;
        if (success)
        {
            Color tick = SystemInformation.HighContrast ? ink : Color.FromArgb(102, 214, 178);
            FluentButton.DrawAnimatedCheck(g, new RectangleF(12, (Height - 14) / 2f, 14, 14),
                FluentButton.BlendColor(canvas, tick, opacity), (float)opacity);
            textLeft = 32;
        }
        TextRenderer.DrawText(g, messageText, Font, new Rectangle(textLeft, 0, Width - textLeft - 12, Height),
            FluentButton.BlendColor(canvas, ink, opacity), TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { motion.Dispose(); expiry.Dispose(); messageFont.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class ContentTabs : TabControl
{
    public ContentTabs() { Appearance = TabAppearance.FlatButtons; SizeMode = TabSizeMode.Fixed; ItemSize = new Size(1, 1); Padding = Point.Empty; }
    protected override void WndProc(ref Message m)
    {
        // Pages are selected by the accessible navigation buttons, rather than a second tab strip.
        if (m.Msg == 0x1328 && !DesignMode) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }
}

// Empty-state overlay hosted beside a DataGridView (UserControl, not Panel/DataGridView)
// so tables never present a dead blank rectangle when a filter or date range has zero rows.
internal sealed class GridEmptyOverlay : UserControl
{
    private readonly FluentButton cta;
    private string headline = "";
    private string description = "";
    private AppSymbol symbol = AppSymbol.Overview;
    private Action? ctaAction;

    internal bool HasAction => cta.Visible;

    public GridEmptyOverlay()
    {
        DoubleBuffered = true;
        Visible = false;
        TabStop = false;
        BackColor = DashboardStyle.Surface;
        cta = DashboardStyle.GhostButton("清除筛选");
        cta.Selected = true;
        cta.AutoSize = false;
        cta.Size = new Size(116, 32);
        cta.Visible = false;
        cta.Click += (_, _) => ctaAction?.Invoke();
        Controls.Add(cta);
        Resize += (_, _) => PositionCta();
    }

    internal void Configure(string title, string hint, AppSymbol icon = AppSymbol.Overview, string? actionText = null, Action? onAction = null)
    {
        headline = title;
        description = hint;
        symbol = icon;
        ctaAction = onAction;
        if (!string.IsNullOrEmpty(actionText) && onAction is not null)
        {
            cta.Text = actionText;
            var measured = TextRenderer.MeasureText(actionText, cta.Font);
            cta.Width = Math.Max(96, measured.Width + 28);
            cta.Visible = true;
        }
        else
        {
            cta.Visible = false;
        }
        PositionCta();
        Invalidate();
    }

    internal void SyncTo(DataGridView grid, bool show)
    {
        if (!show)
        {
            if (Visible) Visible = false;
            return;
        }
        int topOffset = Math.Min(grid.ColumnHeadersHeight + 1, Math.Max(0, grid.Height));
        var target = new Rectangle(grid.Left, grid.Top + topOffset, grid.Width, Math.Max(0, grid.Height - topOffset));
        if (target.Height < 72 || target.Width < 160)
        {
            if (Visible) Visible = false;
            return;
        }
        BackColor = DashboardStyle.Surface;
        if (Bounds != target) Bounds = target;
        if (!Visible) Visible = true;
        BringToFront();
        PositionCta();
        Invalidate();
    }

    internal void RefreshTheme()
    {
        BackColor = DashboardStyle.Surface;
        cta.RefreshTheme();
        Invalidate();
    }

    private void PositionCta()
    {
        if (!cta.Visible) return;
        bool compact = Height < 140;
        int centerY = Height / 2;
        int y = compact ? centerY + 18 : centerY + 26;
        cta.Location = new Point(Math.Max(8, (Width - cta.Width) / 2), Math.Min(Math.Max(4, Height - cta.Height - 6), y));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(DashboardStyle.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        bool compact = Height < 140;
        int centerY = Height / 2 - (cta.Visible ? (compact ? 14 : 18) : 0);
        int textTop = centerY - 22;
        if (!compact)
        {
            int badgeSize = (int)Math.Round(38f * DeviceDpi / 96f);
            int iconSize = (int)Math.Round(18f * DeviceDpi / 96f);
            int badgeY = centerY - 48;
            var badgeRect = new RectangleF((Width - badgeSize) / 2f, badgeY, badgeSize, badgeSize);
            using var badgeFill = new SolidBrush(DashboardStyle.Ground);
            using var badgeEdge = new Pen(DashboardStyle.Line);
            g.FillEllipse(badgeFill, badgeRect);
            g.DrawEllipse(badgeEdge, badgeRect);
            var iconRect = new Rectangle((Width - iconSize) / 2, badgeY + (badgeSize - iconSize) / 2, iconSize, iconSize);
            AppSymbols.Draw(g, symbol, iconRect, DashboardStyle.Muted);
            textTop = badgeY + badgeSize + 10;
        }
        using var titleFont = Presentation.BoldTextFont(9.5f);
        using var hintFont = Presentation.TextFont(8.5f);
        using var ink = new SolidBrush(DashboardStyle.Ink);
        using var muted = new SolidBrush(DashboardStyle.Muted);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
        int textWidth = Math.Min(Math.Max(160, Width - 48), 520);
        int textLeft = (Width - textWidth) / 2;
        g.DrawString(headline, titleFont, ink, new RectangleF(textLeft, textTop, textWidth, 24), center);
        g.DrawString(description, hintFont, muted, new RectangleF(textLeft, textTop + 22, textWidth, 34), center);
    }
}
