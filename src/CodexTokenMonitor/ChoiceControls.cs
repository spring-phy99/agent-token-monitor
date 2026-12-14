using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Drawing.Drawing2D;

namespace CodexTokenMonitor;

// Few, mutually exclusive choices stay visible and retain native radio-button semantics.
internal sealed class ChoiceSegments : FlowLayoutPanel
{
    private int selectedIndex = -1;
    private bool updating;
    private bool pillInitialized;
    // UI Moments Plan Picker / Ink Switch inspired lightly-underdamped spring with velocity stretch.
    private readonly SpringValue pillLeft = new(0, response: .22, tolerance: .15, damping: .90);
    private readonly SpringValue pillWidth = new(0, response: .22, tolerance: .15, damping: .90);
    private readonly UiSpring pillMotion;

    internal bool HasSlidingPill => pillInitialized && selectedIndex >= 0 && selectedIndex < Controls.Count;
    internal RectangleF PillBounds => selectedIndex >= 0 && selectedIndex < Controls.Count
        ? new((float)pillLeft.Value, Controls[selectedIndex].Top, Math.Max(0, (float)pillWidth.Value), Controls[selectedIndex].Height)
        : RectangleF.Empty;
    internal bool PillMoving => pillMotion.Running;
    internal static Color TrackFill => SystemInformation.HighContrast ? SystemColors.Window : DashboardStyle.PillTrack;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public List<object> Items { get; } = [];
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (value < -1 || value >= Items.Count) throw new ArgumentOutOfRangeException(nameof(value));
            bool changed = selectedIndex != value; selectedIndex = value;
            bool rebuilt = false;
            updating = true;
            try
            {
                if (Controls.Count != Items.Count)
                {
                    rebuilt = true;
                    foreach (Control child in Controls.Cast<Control>().ToArray()) child.Dispose();
                    Controls.Clear();
                    for (int i = 0; i < Items.Count; i++)
                    {
                        int index = i;
                        var button = new SegmentButton { Appearance = Appearance.Button, AutoSize = true,
                            MinimumSize = new Size(0, 30), Padding = new Padding(8, 4, 8, 4), Margin = new Padding(0, 0, 2, 0),
                            TextAlign = ContentAlignment.MiddleCenter, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
                        button.FlatAppearance.BorderColor = DashboardStyle.Line;
                        button.CheckedChanged += (_, _) => { if (!updating && button.Checked) SelectedIndex = index; };
                        Controls.Add(button);
                    }
                }
                for (int i = 0; i < Controls.Count; i++)
                {
                    var button = (RadioButton)Controls[i]; button.Text = Items[i].ToString(); button.Checked = i == value;
                    button.BackColor = button.Checked ? DashboardStyle.PillActive : TrackFill;
                    button.ForeColor = button.Checked ? DashboardStyle.Ink : DashboardStyle.Muted;
                    button.TabStop = button.Checked || value < 0 && i == 0;
                }
            }
            finally { updating = false; }
            UpdatePill(animate: !rebuilt && (changed || pillMotion.Running) && pillInitialized && IsHandleCreated && Visible);
            if (changed) SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public object? SelectedItem { get => selectedIndex >= 0 ? Items[selectedIndex] : null; set => SelectedIndex = value is null ? -1 : Items.IndexOf(value); }
    public event EventHandler? SelectedIndexChanged;

    public ChoiceSegments()
    {
        pillMotion = new(this, (seconds, immediate) =>
        {
            bool moving = pillLeft.Advance(seconds, immediate) | pillWidth.Advance(seconds, immediate);
            InvalidateChildren();
            return moving;
        });
        DoubleBuffered = true; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; WrapContents = false; Margin = new Padding(0, 0, 8, 0); Padding = new Padding(3);
    }

    private void InvalidateChildren()
    {
        Invalidate();
        foreach (Control c in Controls) c.Invalidate();
    }

    private void UpdatePill(bool animate)
    {
        if (pillMotion is null || updating) return;
        if (selectedIndex < 0 || selectedIndex >= Controls.Count) { pillInitialized = false; pillMotion.Finish(); InvalidateChildren(); return; }
        var target = Controls[selectedIndex];
        if (target.Width <= 0) return;
        if (pillInitialized && pillLeft.Target == target.Left && pillWidth.Target == target.Width
            && (!pillMotion.Running || animate && pillMotion.CanAnimate)) return;
        if (!animate || !pillInitialized)
        {
            pillLeft.Snap(target.Left);
            pillWidth.Snap(target.Width);
            pillInitialized = true;
            pillMotion.Finish();
            InvalidateChildren();
            return;
        }
        pillLeft.Retarget(target.Left);
        pillWidth.Retarget(target.Width);
        pillMotion.Start(true);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        // Snap indicator synchronously on initial mount or container resize (FeelCurve Nav Indicator contract).
        if (pillMotion is not null) UpdatePill(animate: pillMotion.Running);
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        UpdatePill(animate: false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) pillMotion.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? DashboardStyle.Ground); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = FluentGeometry.Rounded(new RectangleF(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1)), LogicalToDeviceUnits(8));
        using var fill = new SolidBrush(TrackFill); e.Graphics.FillPath(fill, path);
        // WinForms paints child windows separately. Paint the same selection across their margins.
        PaintSlidingPillSlice(e.Graphics, Point.Empty, Width);
    }

    internal void PaintSlidingPillSlice(Graphics g, Point origin, int viewportWidth)
    {
        if (!HasSlidingPill) return;
        var pill = PillBounds;
        if (pill.Width <= 1 || pill.Height <= 1) return;
        // UI Moments velocity-coupled stretch & subtle vertical squash during travel; zero deformation at rest.
        float speed = Math.Abs((float)pillLeft.Velocity);
        float stretch = pillMotion.Running ? Math.Clamp(speed / LogicalToDeviceUnits(2800), 0f, 0.05f) : 0f;
        float dx = pill.Width * stretch * 0.5f;
        float dy = pill.Height * stretch * 0.42f;
        float left = Math.Max(1f, pill.Left + .5f - dx);
        float right = Math.Min(Width - 1f, pill.Right - .5f + dx);
        var local = new RectangleF(left - origin.X, pill.Y - origin.Y + .5f + dy,
            right - left, Math.Max(4f, pill.Height - 1 - dy * 2f));
        if (local.Width <= 0 || local.Right <= -2 || local.Left >= viewportWidth + 2) return;
        bool highContrast = SystemInformation.HighContrast;
        int radius = LogicalToDeviceUnits(6);
        if (!highContrast)
        {
            var shadowRect = new RectangleF(local.X, local.Y + LogicalToDeviceUnits(1), local.Width, local.Height);
            using var shadowPath = FluentGeometry.Rounded(shadowRect, radius);
            using var shadowBrush = new SolidBrush(Color.FromArgb(DashboardStyle.IsDark ? 42 : 16, 0, 0, 0));
            g.FillPath(shadowBrush, shadowPath);
        }
        using var path = FluentGeometry.Rounded(local, radius);
        using var fill = new SolidBrush(highContrast ? SystemColors.Highlight : DashboardStyle.PillActive);
        using var edge = new Pen(highContrast ? SystemColors.Highlight : DashboardStyle.Line);
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
    }

    public void ReplaceItems(IEnumerable<object> values, Func<object, bool> selected)
    {
        pillInitialized = false;
        Items.Clear(); Items.AddRange(values); int index = Items.FindIndex(item => selected(item));
        SelectedIndex = index >= 0 ? index : Items.Count > 0 ? 0 : -1;
    }
}

internal sealed class SegmentButton : RadioButton
{
    private bool hovered, down;
    private Font? selectedFont;
    private readonly SpringColor fill = new(DashboardStyle.Surface);
    private bool painted;
    private readonly UiSpring motion;
    public SegmentButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Cursor = Cursors.Hand;
        motion = new(this, (seconds, immediate) => { bool moving = fill.Advance(seconds, immediate); Invalidate(); return moving; });
    }
    private Font SelectedFont => Font.Bold ? Font : selectedFont ??= new Font(Font, Font.Style | FontStyle.Bold);
    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, SelectedFont);
        return new(text.Width + Padding.Horizontal + LogicalToDeviceUnits(4), Math.Max(MinimumSize.Height, text.Height + Padding.Vertical));
    }
    protected override void OnFontChanged(EventArgs e)
    {
        selectedFont?.Dispose(); selectedFont = null;
        base.OnFontChanged(e);
    }
    private static Color ShellFill => ChoiceSegments.TrackFill;
    private Color Fill => SystemInformation.HighContrast ? Checked && Parent is not ChoiceSegments { HasSlidingPill: true } ? SystemColors.Highlight : ShellFill
        : down ? DashboardStyle.Pressed
        : Checked && Parent is not ChoiceSegments { HasSlidingPill: true } ? DashboardStyle.PillActive
        : hovered && !Checked ? DashboardStyle.Header
        : ShellFill;
    internal void RefreshTheme() => UpdateState(immediate: true);
    private void UpdateState(bool immediate = false)
    {
        if (fill.Target == Fill && !immediate) return; fill.Retarget(Fill);
        if (painted && motion is not null) motion.Start(!immediate); else fill.Snap(Fill);
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { hovered = true; UpdateState(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = down = false; UpdateState(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; UpdateState(true); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; UpdateState(); base.OnMouseUp(e); }
    protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture && down) { down = false; UpdateState(); } base.OnMouseCaptureChanged(e); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); UpdateState(); }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { motion?.Dispose(); selectedFont?.Dispose(); selectedFont = null; }
        base.Dispose(disposing);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(ShellFill); g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!painted) { fill.Snap(Fill); painted = true; } else UpdateState();
        var host = Parent as ChoiceSegments;
        if (host is { HasSlidingPill: true })
        {
            if (!Checked && (hovered || down || motion.Running))
            {
                using var hoverPath = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 6);
                using var hoverBrush = new SolidBrush(fill.Value);
                g.FillPath(hoverBrush, hoverPath);
            }
            host.PaintSlidingPillSlice(g, Location, Width);
        }
        else if (Checked || hovered || down || motion.Running)
        {
            using var path = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 6);
            using var brush = new SolidBrush(fill.Value); g.FillPath(brush, path);
            if (Checked) { using var edge = new Pen(DashboardStyle.Line); g.DrawPath(edge, path); }
        }
        var textBounds = down ? new Rectangle(0, 1, Width, Height) : ClientRectangle;
        Color ink = SystemInformation.HighContrast ? Checked ? SystemColors.HighlightText : SystemColors.WindowText
            : Checked || hovered ? DashboardStyle.Ink : DashboardStyle.Muted;
        TextRenderer.DrawText(g, Text, Checked ? SelectedFont : Font, textBounds, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
}

// Retain ComboBox selection identity and accessibility, with one popup style for every list size.
internal sealed class SearchableComboBox : WheelSafeComboBox
{
    private const int CaptionInsets = 39;
    private const TextFormatFlags CaptionFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    private ToolStripDropDown? picker;
    internal void RefreshTheme() { picker?.Close(); BackColor = DashboardStyle.Surface; ForeColor = DashboardStyle.Ink; Invalidate(); }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<object, string>? SearchText { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<object, string>? SelectionKey { get; set; }
    internal ToolStripDropDown? ActivePicker => picker;
    public SearchableComboBox()
    {
        UiMotion.TrackInput();
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        DrawMode = DrawMode.OwnerDrawFixed; ItemHeight = 28; FlatStyle = FlatStyle.Flat;
        BackColor = DashboardStyle.Surface; MaxDropDownItems = 8; IntegralHeight = false;
    }
    protected override void OnPaint(PaintEventArgs e)
        => PaintCaption(e.Graphics);
    internal int FittedCaptionWidth()
    {
        int widest = 0;
        foreach (object item in Items)
            widest = Math.Max(widest, TextRenderer.MeasureText(GetItemText(item), Font, Size.Empty, CaptionFlags).Width);
        return CaptionInsets + widest + 2;
    }
    private void PaintCaption(Graphics g)
    {
        g.Clear(Parent?.BackColor ?? DashboardStyle.Ground); g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 7);
        using var fill = new SolidBrush(Enabled ? DashboardStyle.Surface : DashboardStyle.Ground); using var edge = new Pen(Focused ? DashboardStyle.Accent : DashboardStyle.Line);
        g.FillPath(fill, path); g.DrawPath(edge, path);
        TextRenderer.DrawText(g, SelectedItem is null ? Text : GetItemText(SelectedItem), Font, new Rectangle(11, 0, Width - CaptionInsets, Height),
            Enabled ? DashboardStyle.Ink : DashboardStyle.Muted, CaptionFlags | TextFormatFlags.EndEllipsis);
        using var arrow = new Pen(DashboardStyle.Muted, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLines(arrow, new PointF[] { new(Width - 23, Height / 2f - 2), new(Width - 19, Height / 2f + 2), new(Width - 15, Height / 2f - 2) });
    }
    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if ((e.State & DrawItemState.ComboBoxEdit) == 0) return;
        // Keep native ComboBox sizing/selection semantics, but use exactly the same
        // buffered caption as WM_PAINT instead of a second selected-text renderer.
        using var buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, ClientRectangle);
        PaintCaption(buffer.Graphics); buffer.Render(e.Graphics);
    }
    internal void OpenPicker(bool animate = true)
    {
        if (!Enabled || Items.Count == 0 || picker is { IsDisposed: false, Visible: true }) return;
        Focus();
        OnDropDown(EventArgs.Empty);
        var opened = SearchChoicePopup.Open(this, Items.Cast<object>().ToArray(), SelectedItem, item => GetItemText(item) ?? "",
            item => GetItemText(item) + " " + (SearchText?.Invoke(item) ?? item.ToString()), item =>
            {
                int index = Items.IndexOf(item);
                if (index < 0 && SelectionKey is not null)
                {
                    string key = SelectionKey(item);
                    index = Items.Cast<object>().ToList().FindIndex(candidate => SelectionKey(candidate) == key);
                }
                if (index >= 0) SelectedIndex = index;
            }, Width, animate);
        if (!ReferenceEquals(picker, opened)) opened.Closed += (_, _) => OnDropDownClosed(EventArgs.Empty);
        picker = opened;
    }
    protected override void WndProc(ref Message m)
    {
        // We own the complete pointer gesture. Letting COMBOBOX process its release after
        // our mouse-down toggled the custom menu can re-enter the native dropdown path.
        if (m.Msg == 0x0202) { m.Result = IntPtr.Zero; return; }
        // Windows sends WM_LBUTTONDBLCLK instead of a second WM_LBUTTONDOWN.
        // Both gestures must use our picker; passing a double click to COMBOBOX opens its native list.
        if (m.Msg is 0x0201 or 0x0203 || m.Msg == 0x014F && m.WParam != IntPtr.Zero)
        {
            if (m.Msg is 0x0201 or 0x0203 && SearchChoicePopup.ConsumeAnchorDismissal(this)) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == 0x0201 && picker is { Visible: true }) picker.Close(); else OpenPicker();
            m.Result = IntPtr.Zero; return;
        }
        base.WndProc(ref m);
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.F4 or Keys.Space || keyData == (Keys.Alt | Keys.Down))
        { OpenPicker(false); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void Dispose(bool disposing)
    { if (disposing) picker?.Dispose(); base.Dispose(disposing); }
}

internal static class SearchChoicePopup
{
    private static readonly ConditionalWeakTable<Control, PickerDropDown> Pickers = new();
    internal static bool ConsumeAnchorDismissal(Control anchor)
    {
        if (!Pickers.TryGetValue(anchor, out var popup) || !popup.AnchorDismissed) return false;
        return popup.ConsumeAnchorDismissal();
    }
    private sealed class PickerDropDown : ToolStripDropDown
    {
        public Action<Keys>? Navigate;
        public Action? FocusSearch;
        private readonly Control anchor;
        private readonly Form? ownerForm;
        private int dismissalGeneration;
        internal bool AnchorDismissed;
        internal bool ConsumeAnchorDismissal()
        {
            bool dismissed = AnchorDismissed; AnchorDismissed = false; return dismissed;
        }
        internal Point Prepare(Rectangle bounds)
        {
            AnchorDismissed = false;
            // Native menus are shown once at their final, opaque bounds. Changing HWND size,
            // region and layered opacity during native hide/Closed processing left a shadow
            // window visible after its hosted controls were gone. Row hover remains immediate.
            Bounds = bounds;
            using var outline = FluentGeometry.Rounded(new RectangleF(0, 0, Width, Height), 10 * anchor.DeviceDpi / 96f);
            var old = Region; Region = new Region(outline); old?.Dispose();
            return Location;
        }
        public PickerDropDown(Control anchor)
        {
            this.anchor = anchor;
            ownerForm = anchor.FindForm();
            AutoSize = false; Padding = new Padding(4); BackColor = DashboardStyle.Surface; AutoClose = true;
            AllowTransparency = false; DropShadowEnabled = false; ShowItemToolTips = false;
            DoubleBuffered = true;
            anchor.VisibleChanged += HideWithOwner;
            anchor.Disposed += DisposeWithOwner;
            if (ownerForm is not null) { ownerForm.VisibleChanged += HideWithOwner; ownerForm.Resize += OwnerMoved; ownerForm.LocationChanged += OwnerMoved; }
            Opened += (_, _) => FocusSearch?.Invoke();
            Closed += (_, _) => Navigate = null;
        }
        protected override void OnClosing(ToolStripDropDownClosingEventArgs e)
        {
            base.OnClosing(e);
            // The ToolStrip menu filter closes on mouse-down before the anchor receives that
            // same message. Consume that anchor gesture once instead of immediately reopening.
            if (!e.Cancel)
            {
                AnchorDismissed = e.CloseReason == ToolStripDropDownCloseReason.AppClicked;
                int generation = ++dismissalGeneration;
                // Clear only this dispatch-cycle marker once the native menu filter has
                // returned. This schedules no delay, painting, geometry or animation work.
                if (AnchorDismissed && anchor.IsHandleCreated && !anchor.IsDisposed)
                    anchor.BeginInvoke((Action)(() => { if (generation == dismissalGeneration) AnchorDismissed = false; }));
            }
        }
        protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(DashboardStyle.Surface);
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var border = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 10 * anchor.DeviceDpi / 96f);
            using var edge = new Pen(DashboardStyle.Line); e.Graphics.DrawPath(edge, border);
        }
        private void OwnerMoved(object? sender, EventArgs e) { if (Visible) Close(); }
        private void HideWithOwner(object? sender, EventArgs e)
        { if ((!anchor.Visible || ownerForm is { Visible: false } or { WindowState: FormWindowState.Minimized }) && Visible) Close(); }
        private void DisposeWithOwner(object? sender, EventArgs e) => Dispose();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anchor.VisibleChanged -= HideWithOwner; anchor.Disposed -= DisposeWithOwner;
                if (ownerForm is not null) { ownerForm.VisibleChanged -= HideWithOwner; ownerForm.Resize -= OwnerMoved; ownerForm.LocationChanged -= OwnerMoved; }
                Navigate = null; FocusSearch = null;
            }
            base.Dispose(disposing);
        }
        private bool Route(Keys keys)
        {
            Keys code = keys & Keys.KeyCode;
            if (code == Keys.F4 || keys == (Keys.Alt | Keys.Up)) { Close(); return true; }
            if (code is not (Keys.Enter or Keys.Escape or Keys.Up or Keys.Down)) return false;
            Navigate?.Invoke(code); return true;
        }
        protected override bool ProcessDialogKey(Keys keyData) => Route(keyData) || base.ProcessDialogKey(keyData);
        protected override bool ProcessCmdKey(ref Message m, Keys keyData) => Route(keyData) || base.ProcessCmdKey(ref m, keyData);
    }
    private sealed class OptionList : ListBox
    {
        private int hovered = -1, keyboardRow = -1;
        public OptionList()
        { DrawMode = DrawMode.OwnerDrawFixed; BorderStyle = BorderStyle.None; BackColor = DashboardStyle.Surface; ForeColor = DashboardStyle.Ink; }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0014 && m.WParam != IntPtr.Zero)
            {
                // Rows paint their complete surface in one buffer. Native erase must not
                // clear the selected row between hover updates; only blank tail space is ours.
                int bottom = Items.Count == 0 ? 0 : Math.Clamp(GetItemRectangle(Items.Count - 1).Bottom, 0, ClientSize.Height);
                using var graphics = Graphics.FromHdc(m.WParam); using var fill = new SolidBrush(BackColor);
                graphics.FillRectangle(fill, 0, bottom, ClientSize.Width, ClientSize.Height - bottom);
                m.Result = (IntPtr)1; return;
            }
            base.WndProc(ref m);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            ClearKeyboardRow();
            int index = IndexFromPoint(e.Location);
            if (index != hovered) { int previous = hovered; hovered = index; if (previous >= 0 && previous < Items.Count) Invalidate(GetItemRectangle(previous)); if (hovered >= 0) Invalidate(GetItemRectangle(hovered)); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e)
        { ClearKeyboardRow(); int previous = hovered; hovered = -1; if (previous >= 0 && previous < Items.Count) Invalidate(GetItemRectangle(previous)); base.OnMouseLeave(e); }
        private void ClearKeyboardRow()
        { int previous = keyboardRow; keyboardRow = -1; if (previous >= 0 && previous < Items.Count) Invalidate(GetItemRectangle(previous)); }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            bool active = (e.State & DrawItemState.Selected) != 0, current = ((Option)Items[e.Index]).Current;
            if (active && UiMotion.InputIsKeyboard) keyboardRow = e.Index;
            using var buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, e.Bounds);
            var graphics = buffer.Graphics;
            using var background = new SolidBrush(DashboardStyle.Surface); graphics.FillRectangle(background, e.Bounds);
            var row = Rectangle.Inflate(e.Bounds, -2, -2);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = FluentGeometry.Rounded(row, 5);
            using var fill = new SolidBrush(SystemInformation.HighContrast ? active ? SystemColors.Highlight : SystemColors.Window
                : current ? DashboardStyle.AccentTint : e.Index == hovered || active && UiMotion.InputIsKeyboard ? DashboardStyle.Rail : DashboardStyle.Surface);
            graphics.FillPath(fill, path);
            var textBounds = new Rectangle(row.Left + 10, row.Top, Math.Max(1, row.Width - 32), row.Height);
            TextRenderer.DrawText(graphics, GetItemText(Items[e.Index]), Font, textBounds,
                SystemInformation.HighContrast ? active ? SystemColors.HighlightText : SystemColors.WindowText : DashboardStyle.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
            if (current) TextRenderer.DrawText(graphics, "✓", Font, new Rectangle(row.Right - 24, row.Top, 20, row.Height),
                SystemInformation.HighContrast ? active ? SystemColors.HighlightText : SystemColors.WindowText : DashboardStyle.Accent,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
            if (Focused && (e.State & DrawItemState.Focus) != 0 && UiMotion.InputIsKeyboard) ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(row, -2, -2));
            buffer.Render(e.Graphics);
        }
    }
    private sealed class SearchField : Panel
    {
        public SearchField() { DoubleBuffered = true; BackColor = DashboardStyle.Surface; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(DashboardStyle.Surface); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 5);
            using var fill = new SolidBrush(DashboardStyle.Canvas); using var edge = new Pen(DashboardStyle.Line);
            e.Graphics.FillPath(fill, path); e.Graphics.DrawPath(edge, path);
        }
    }
    private sealed class SearchInput : TextBox { }
    private sealed record Option(object Value, string Label, bool Current) { public override string ToString() => Label; }
    public static ToolStripDropDown Open(Control anchor, object[] items, object? selected, Func<object, string> label,
        Func<object, string?> searchText, Action<object> choose, int preferredWidth = 420, bool animate = true)
    {
        var popup = Pickers.GetValue(anchor, owner => new PickerDropDown(owner));
        if (popup.Visible) return popup;
        // ToolStrip still processes menu messages after Closed. Keep one popup per anchor alive
        // until the anchor is disposed; rebuilding its hidden contents does not destroy its HWND.
        foreach (ToolStripItem item in popup.Items.Cast<ToolStripItem>().ToArray()) item.Dispose();
        popup.Items.Clear();
        float dpi = anchor.DeviceDpi / 96f;
        Rectangle work = Screen.FromControl(anchor).WorkingArea;
        Point below = anchor.PointToScreen(new Point(0, anchor.Height)), above = anchor.PointToScreen(Point.Empty);
        int width = Math.Min(work.Width - 16, anchor is ComboBox ? anchor.Width : Math.Max(anchor.Width, (int)(Math.Clamp(preferredWidth, 160, 360) * dpi)));
        bool searchable = items.Length > 10;
        int inset = Math.Max(3, (int)(4 * dpi)), gap = searchable ? Math.Max(2, (int)(3 * dpi)) : 0;
        int rowHeight = Math.Max(anchor.Font.Height + (int)(6 * dpi), (int)(26 * dpi));
        int searchHeight = searchable ? Math.Max(anchor.Font.Height + (int)(8 * dpi), (int)(26 * dpi)) : 0;
        int wanted = Math.Min((int)(264 * dpi), Math.Min(items.Length, 7) * rowHeight + searchHeight + gap + inset * 2);
        int downSpace = work.Bottom - below.Y - 4, upSpace = above.Y - work.Top - 4;
        bool upward = downSpace < wanted && upSpace > downSpace;
        int height = Math.Min(wanted, Math.Max(rowHeight + searchHeight + inset * 2, upward ? upSpace : downSpace));
        popup.Padding = new Padding(inset); popup.BackColor = DashboardStyle.Surface;
        var input = new SearchInput { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = DashboardStyle.Canvas, ForeColor = DashboardStyle.Ink, PlaceholderText = "搜索", AccessibleName = "筛选候选项", Margin = Padding.Empty };
        var list = new OptionList { Dock = DockStyle.Fill, IntegralHeight = false, ItemHeight = rowHeight,
            HorizontalScrollbar = false, AccessibleName = "候选项", Margin = new Padding(0, gap, 0, 0) };
        var hint = new Label { Dock = DockStyle.Fill, ForeColor = DashboardStyle.Muted, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft };
        var panel = new TableLayoutPanel { Size = new Size(width - inset * 2, height - inset * 2), ColumnCount = 1, RowCount = searchable ? 3 : 1,
            BackColor = DashboardStyle.Surface, Font = anchor.Font, Padding = Padding.Empty, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        if (searchable)
        {
            panel.RowStyles.Add(new(SizeType.Absolute, searchHeight)); panel.RowStyles.Add(new(SizeType.Percent, 100)); panel.RowStyles.Add(new(SizeType.Absolute, 0));
            var searchField = new SearchField { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding((int)(6 * dpi), (int)(4 * dpi), (int)(6 * dpi), (int)(2 * dpi)) };
            searchField.Controls.Add(input); panel.Controls.Add(searchField, 0, 0); panel.Controls.Add(list, 0, 1); panel.Controls.Add(hint, 0, 2);
        }
        else { panel.RowStyles.Add(new(SizeType.Percent, 100)); list.Margin = Padding.Empty; panel.Controls.Add(list, 0, 0); input.Dispose(); hint.Dispose(); }
        var host = new ToolStripControlHost(panel) { AutoSize = false, Size = panel.Size, Margin = Padding.Empty, Padding = Padding.Empty };
        popup.Items.Add(host);
        // Search only metadata already in memory. Typing neither changes the selection nor rereads logs.
        var options = items.Select(item => (Option: new Option(item, label(item), Equals(item, selected)), Search: searchText(item) ?? "")).ToArray();
        void Filter()
        {
            string query = searchable ? input.Text.Trim() : ""; list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var option in options) if (query.Length == 0 || option.Search.Contains(query, StringComparison.OrdinalIgnoreCase)) list.Items.Add(option.Option);
                int index = list.Items.Cast<Option>().ToList().FindIndex(item => Equals(item.Value, selected));
                list.SelectedIndex = index >= 0 ? index : list.Items.Count > 0 ? 0 : -1;
                if (searchable)
                {
                    bool empty = list.Items.Count == 0;
                    hint.Text = empty ? "没有匹配项" : ""; hint.Visible = empty;
                    panel.RowStyles[2].Height = empty ? Math.Max(anchor.Font.Height + 2, (int)(18 * dpi)) : 0;
                }
            }
            finally { list.EndUpdate(); }
        }
        void Commit() { if (list.SelectedItem is not Option option) return; popup.Close(); choose(option.Value); }
        void KeysDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { popup.Close(); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Enter) { Commit(); e.Handled = e.SuppressKeyPress = true; }
            else if (sender == input && e.KeyCode is Keys.Up or Keys.Down)
            {
                if (list.Items.Count > 0) list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1), 0, list.Items.Count - 1);
                e.Handled = e.SuppressKeyPress = true;
            }
        }
        if (searchable) { input.TextChanged += (_, _) => Filter(); input.KeyDown += KeysDown; }
        list.KeyDown += KeysDown;
        popup.Navigate = key => KeysDown(input, new KeyEventArgs(key));
        list.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) Commit(); };
        popup.FocusSearch = () => { if (searchable) input.Focus(); else list.Focus(); };
        Filter();
        var position = new Point(Math.Clamp(below.X, work.Left + 4, Math.Max(work.Left + 4, work.Right - width - 4)), upward ? above.Y - height : below.Y);
        Point start = popup.Prepare(new Rectangle(position, new Size(width, height)));
        popup.Show(anchor, anchor.PointToClient(start)); return popup;
    }
}
