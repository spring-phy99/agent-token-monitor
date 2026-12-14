namespace CodexTokenMonitor;

// Bound the lifetime of native tooltips even across popup menus and topmost windows.
internal sealed class HoverTip : IDisposable
{
    private readonly bool showWhenInactive;
    private readonly ToolTip tip = new() { AutoPopDelay = 3500, InitialDelay = 600, ReshowDelay = 150,
        ShowAlways = false, UseAnimation = false, UseFading = false };
    private readonly System.Windows.Forms.Timer expiry = new() { Interval = 3500 };
    private readonly HashSet<Control> controls = [];
    private readonly HashSet<Form> forms = [];
    private bool disposed;
    internal ToolTip Native => tip;
    public HoverTip(bool showWhenInactive = false)
    {
        this.showWhenInactive = showWhenInactive;
        tip.ShowAlways = showWhenInactive;
        tip.Popup += (_, e) => { tip.BackColor = DashboardStyle.Surface; tip.ForeColor = DashboardStyle.Ink; if (e.AssociatedControl is Control c) AttachForm(c); expiry.Stop(); expiry.Start(); };
        expiry.Tick += (_, _) => Dismiss();
    }
    public void SetToolTip(Control control, string? text)
    {
        if (disposed || control.IsDisposed) return;
        if (controls.Add(control))
        {
            control.MouseLeave += OnDismiss; control.MouseDown += OnMouseDown;
            control.ParentChanged += OnParentChanged; control.VisibleChanged += OnVisibilityChanged;
            if (control is ComboBox combo) combo.DropDown += OnDismiss;
        }
        AttachForm(control);
        if (tip.GetToolTip(control) != text) tip.SetToolTip(control, text);
    }
    private void AttachForm(Control control)
    {
        if (control.FindForm() is not Form form || !forms.Add(form)) return;
        form.Deactivate += OnDeactivate; form.Activated += OnActivate;
        form.ResizeBegin += OnDismiss; form.VisibleChanged += OnVisibilityChanged;
    }
    private void OnParentChanged(object? sender, EventArgs e) { if (sender is Control c) AttachForm(c); }
    private void OnVisibilityChanged(object? sender, EventArgs e) { if (sender is Control { Visible: false }) Dismiss(); }
    private void OnDismiss(object? sender, EventArgs e) => Dismiss();
    private void OnMouseDown(object? sender, MouseEventArgs e) => Dismiss();
    private void OnDeactivate(object? sender, EventArgs e) { Dismiss(); if (!showWhenInactive) tip.Active = false; }
    private void OnActivate(object? sender, EventArgs e) { if (!disposed) tip.Active = true; }
    public void Dismiss()
    {
        if (disposed) return;
        expiry.Stop();
        foreach (var c in controls) if (!c.IsDisposed && c.IsHandleCreated) tip.Hide(c);
        // Reset the native tracking window as Hide alone may leave a stale popup HWND.
        bool active = tip.Active; tip.Active = false; tip.Active = active;
    }
    public void Dispose()
    {
        if (disposed) return;
        Dismiss(); disposed = true;
        foreach (var c in controls)
        {
            c.MouseLeave -= OnDismiss; c.MouseDown -= OnMouseDown; c.ParentChanged -= OnParentChanged;
            c.VisibleChanged -= OnVisibilityChanged; if (c is ComboBox combo) combo.DropDown -= OnDismiss;
        }
        foreach (var f in forms)
        {
            f.Deactivate -= OnDeactivate; f.Activated -= OnActivate;
            f.ResizeBegin -= OnDismiss; f.VisibleChanged -= OnVisibilityChanged;
        }
        expiry.Dispose(); tip.Dispose();
    }
}
