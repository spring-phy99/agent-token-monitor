using System.Drawing.Drawing2D;

namespace CodexTokenMonitor;

// Overlay the dashboard without changing the sizes of its table-layout rows.
internal sealed class DashboardOptionsFlyout : FlowLayoutPanel, IMessageFilter
{
    private readonly Form owner;
    private readonly Control defaultAnchor;
    private Control anchor;
    private bool filteringMessages;
    private bool calendarOpen;

    internal DashboardOptionsFlyout(Form owner, Control anchor)
    {
        this.owner = owner;
        this.anchor = defaultAnchor = anchor;
        Name = anchor.AccessibleName + "浮层";
        AccessibleName = anchor.AccessibleName;
        AccessibleRole = AccessibleRole.Grouping;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12, 9, 12, 9);
        Margin = Padding.Empty;
        BackColor = DashboardStyle.Surface;
        Visible = false;
        owner.Controls.Add(this);
        owner.Deactivate += OwnerDeactivated;
    }

    internal void Toggle()
    {
        if (Visible) { Dismiss(restoreFocus: true); return; }
        Open();
    }

    internal void Open(Control? trigger = null)
    {
        anchor = trigger ?? defaultAnchor;
        if (Visible || !anchor.Visible) return;
        Size = GetPreferredSize(Size.Empty);
        PositionAtAnchor();
        BringToFront();
        Show();
        SelectNextControl(null, true, true, true, false);
    }

    internal void Reposition()
    {
        if (!Visible) return;
        if (!anchor.Visible) { Dismiss(); return; }
        PositionAtAnchor();
    }

    private void PositionAtAnchor()
    {
        Rectangle trigger = owner.RectangleToClient(anchor.RectangleToScreen(anchor.ClientRectangle));
        int gap = LogicalToDeviceUnits(6);
        bool below = anchor != defaultAnchor;
        int x = below ? trigger.Left : trigger.Right + gap + Width <= owner.ClientSize.Width ? trigger.Right + gap : trigger.Left - Width - gap;
        Location = new Point(Math.Clamp(x, gap, Math.Max(gap, owner.ClientSize.Width - Width - gap)),
            Math.Clamp(below ? trigger.Bottom + gap : trigger.Top, gap, Math.Max(gap, owner.ClientSize.Height - Height - gap)));
    }

    internal void Dismiss(bool restoreFocus = false)
    {
        Hide();
        if (restoreFocus && anchor.CanFocus) anchor.Focus();
    }

    internal void TrackCalendar(DateTimePicker picker)
    {
        picker.DropDown += (_, _) => calendarOpen = true;
        picker.CloseUp += (_, _) =>
        {
            calendarOpen = false;
            if (owner.Visible && Form.ActiveForm != owner && !owner.ContainsFocus) Dismiss();
        };
    }

    private void OwnerDeactivated(object? sender, EventArgs e)
    {
        if (!calendarOpen) Dismiss();
    }

    protected override void OnLeave(EventArgs e)
    {
        base.OnLeave(e);
        if (Visible && IsHandleCreated && !Disposing)
            BeginInvoke(() =>
            {
                if (Visible && !calendarOpen && !ContainsFocus && !anchor.ContainsFocus) Dismiss();
            });
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (Visible && !filteringMessages)
        {
            Application.AddMessageFilter(this);
            filteringMessages = true;
        }
        else if (!Visible && filteringMessages)
        {
            Application.RemoveMessageFilter(this);
            filteringMessages = false;
        }
        base.OnVisibleChanged(e);
    }

    public bool PreFilterMessage(ref Message message)
    {
        // Let the native month calendar own its click and Escape until it closes.
        if (calendarOpen) return false;
        if (message.Msg == 0x0100 && (Keys)message.WParam.ToInt32() == Keys.Escape)
        {
            Dismiss(restoreFocus: true);
            return true;
        }
        if (message.Msg is 0x0201 or 0x0204 or 0x0207 or 0x00A1 or 0x00A4)
        {
            var target = FromChildHandle(message.HWnd);
            if (target != this && !Contains(target) && target != anchor && !anchor.Contains(target)) Dismiss();
        }
        return false;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width <= 1 || Height <= 1) return;
        using var outline = FluentGeometry.Rounded(ClientRectangle, LogicalToDeviceUnits(12));
        var previous = Region;
        Region = new Region(outline);
        previous?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width <= 1 || Height <= 1) return;
        using var outline = FluentGeometry.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), LogicalToDeviceUnits(12));
        using var border = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : DashboardStyle.Line);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(border, outline);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            owner.Deactivate -= OwnerDeactivated;
            if (filteringMessages) Application.RemoveMessageFilter(this);
            filteringMessages = false;
        }
        base.Dispose(disposing);
    }
}
