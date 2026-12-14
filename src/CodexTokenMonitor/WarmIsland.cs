using System.Drawing.Drawing2D;

namespace CodexTokenMonitor;

// The overview draws its two surfaces directly. Layout-based pages use the same painter
// and inset their native child windows so the rounded corners and shadow stay visible.
internal sealed class WarmIsland : Panel
{
    public WarmIsland()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = DashboardStyle.Surface;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        SetInsets();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        SetInsets();
    }

    private void SetInsets()
    {
        int side = LogicalToDeviceUnits(14);
        Padding = new Padding(side, side, side, LogicalToDeviceUnits(17));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(DashboardStyle.Canvas);
        float scale = DeviceDpi / 96f;
        var bounds = new RectangleF(.5f, .5f, Width - 1f, Height - 1f - 3f * scale);
        if (bounds.Width <= 2 || bounds.Height <= 2) return;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        DrawSurface(g, bounds, 18f * scale);
        g.Restore(state);
    }

    internal static void DrawSurface(Graphics g, RectangleF bounds, float radius)
    {
        if (!SystemInformation.HighContrast)
        {
            var shadowRect = new RectangleF(bounds.X + 1, bounds.Y + 3, bounds.Width - 2, bounds.Height);
            using var shadowPath = FluentGeometry.Rounded(shadowRect, radius);
            using var shadow = new SolidBrush(DashboardStyle.IslandShadow);
            g.FillPath(shadow, shadowPath);
        }
        using var path = FluentGeometry.Rounded(bounds, radius);
        using var fill = new SolidBrush(DashboardStyle.Surface);
        using var border = new Pen(DashboardStyle.Line);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }
}
