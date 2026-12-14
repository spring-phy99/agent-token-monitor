using System.Runtime.InteropServices;

namespace CodexTokenMonitor;

internal class ThemedForm : Form
{
    public ThemedForm() => DoubleBuffered = true;
    protected override void OnLoad(EventArgs e)
    { ThemeService.Apply(this); base.OnLoad(e); }
}

internal static class ThemeService
{
    private static bool initialized;
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string appName, string? idList);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    internal static void Configure(bool dark)
    {
        if (initialized && DashboardStyle.IsDark == dark) return;
        var windows = Application.OpenForms.Cast<Form>().ToArray();
        foreach (var window in windows)
            foreach (var picker in Descendants(window).OfType<SearchableComboBox>()) picker.RefreshTheme();
        DashboardStyle.IsDark = dark;
        // The caller has initialized ApplicationConfiguration and passed the instance guard.
#pragma warning disable WFO5001
        Application.SetColorMode(dark ? SystemColorMode.Dark : SystemColorMode.Classic);
#pragma warning restore WFO5001
        initialized = true;
        ToolStripManager.Renderer = new MenuRenderer();
        foreach (var window in windows) Apply(window);
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control c in parent.Controls) { yield return c; foreach (var child in Descendants(c)) yield return child; } }
    internal static void Apply(Form window)
    {
        window.SuspendLayout();
        try
        {
            PaintControls(window, rail: false, insideIsland: false);
            if (window.IsHandleCreated) { int dark = DashboardStyle.IsDark ? 1 : 0; DwmSetWindowAttribute(window.Handle, 20, ref dark, sizeof(int)); }
            window.Invalidate(true);
        }
        finally { window.ResumeLayout(false); }
    }
    private static void PaintControls(Control c, bool rail, bool insideIsland)
    {
        rail |= c.Name == "navigationRail";
        bool surface = insideIsland || c is WarmIsland || DashboardStyle.SurfaceTone.Matches(c.BackColor)
            || c is TabPage or TextBoxBase or ComboBox or ListBox or SurfaceTextFrame or GridEmptyOverlay;
        c.BackColor = rail ? DashboardStyle.Rail : surface ? DashboardStyle.Surface : DashboardStyle.Canvas;
        c.ForeColor = RemapTextTone(c.ForeColor);
        switch (c)
        {
            case DataGridView grid:
                grid.BackgroundColor = DashboardStyle.Surface; grid.GridColor = DashboardStyle.Hairline;
                grid.DefaultCellStyle = new DataGridViewCellStyle(grid.DefaultCellStyle)
                { BackColor = DashboardStyle.Surface, ForeColor = DashboardStyle.Ink,
                    SelectionBackColor = DashboardStyle.Selection, SelectionForeColor = DashboardStyle.Ink };
                grid.RowsDefaultCellStyle = new DataGridViewCellStyle(grid.RowsDefaultCellStyle)
                { BackColor = DashboardStyle.Surface, ForeColor = DashboardStyle.Ink,
                    SelectionBackColor = DashboardStyle.Selection, SelectionForeColor = DashboardStyle.Ink };
                grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle(grid.AlternatingRowsDefaultCellStyle)
                { BackColor = DashboardStyle.Alternate, ForeColor = DashboardStyle.Ink,
                    SelectionBackColor = DashboardStyle.Selection, SelectionForeColor = DashboardStyle.Ink };
                grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle(grid.ColumnHeadersDefaultCellStyle)
                { BackColor = DashboardStyle.Header, ForeColor = DashboardStyle.Muted,
                    SelectionBackColor = DashboardStyle.Header, SelectionForeColor = DashboardStyle.Muted };
                foreach (DataGridViewRow row in grid.Rows)
                {
                    if (row.Tag is DailyRow { Gap: true }) row.DefaultCellStyle.BackColor = DashboardStyle.Ground;
                    if (row.HasDefaultCellStyle && !row.DefaultCellStyle.ForeColor.IsEmpty)
                        row.DefaultCellStyle.ForeColor = RemapTextTone(row.DefaultCellStyle.ForeColor);
                    foreach (DataGridViewCell cell in row.Cells)
                        if (cell.HasStyle && !cell.Style.ForeColor.IsEmpty)
                            cell.Style.ForeColor = RemapTextTone(cell.Style.ForeColor);
                }
                break;
            case SearchableComboBox picker: picker.RefreshTheme(); break;
            case FluentButton button:
                if (button.AccessibleName == "切换深浅主题") button.Text = DashboardStyle.IsDark ? "浅色模式" : "深色模式";
                button.RefreshTheme(); break;
            case SegmentButton segment: segment.RefreshTheme(); break;
            case ModernCheckBox check: check.RefreshTheme(); break;
            case UsageTrend chart: chart.RefreshTheme(); break;
            case MetricsStrip metrics: metrics.RefreshTheme(); break;
            case UsageInspector inspector: inspector.RefreshTheme(); break;
            case HomeOverviewSurface home: home.RefreshTheme(); break;
            case GridEmptyOverlay emptyOverlay: emptyOverlay.RefreshTheme(); break;
        }
        foreach (Control child in c.Controls) PaintControls(child, rail, insideIsland || c is WarmIsland);
        // These HWNDs can predate the color-mode change; refresh their native theme
        // without recreating the picker or the containing grid/window.
        if (c.IsHandleCreated && c is ScrollBar or TextBoxBase or ListBox or DateTimePicker)
            SetWindowTheme(c.Handle, DashboardStyle.IsDark ? "DarkMode_Explorer" : "Explorer", null);
        if (c is DataGridView themedGrid)
        {
            foreach (Control scroll in themedGrid.Controls)
                if (scroll.IsHandleCreated && scroll is ScrollBar)
                    SetWindowTheme(scroll.Handle, DashboardStyle.IsDark ? "DarkMode_Explorer" : "Explorer", null);
        }
        c.Invalidate();
    }
    private static Color RemapTextTone(Color current)
    {
        if (current == Color.FromArgb(176,46,38) || current == Color.FromArgb(239,126,120) || current == Color.FromArgb(150,57,35)) return DashboardStyle.Danger;
        if (current == Color.FromArgb(144,86,28) || current == Color.FromArgb(213,173,109)) return DashboardStyle.Warning;
        if (current == Color.FromArgb(19,109,64) || current == Color.FromArgb(92,208,152) || current == Color.FromArgb(20,128,75)) return DashboardStyle.Success;
        if (DashboardStyle.SubtleTone.Matches(current)) return DashboardStyle.Subtle;
        if (DashboardStyle.RailTextTone.Matches(current)) return DashboardStyle.RailText;
        if (DashboardStyle.MutedTone.Matches(current) || current == Color.FromArgb(158,166,181)) return DashboardStyle.Muted;
        return DashboardStyle.Ink;
    }
    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => DashboardStyle.Surface;
        public override Color ImageMarginGradientBegin => DashboardStyle.Surface;
        public override Color ImageMarginGradientMiddle => DashboardStyle.Surface;
        public override Color ImageMarginGradientEnd => DashboardStyle.Surface;
        public override Color MenuBorder => DashboardStyle.Line;
        public override Color MenuItemSelected => DashboardStyle.Selection;
        public override Color MenuItemBorder => DashboardStyle.Line;
        public override Color SeparatorDark => DashboardStyle.Line;
        public override Color SeparatorLight => DashboardStyle.Surface;
    }
    private sealed class MenuRenderer() : ToolStripProfessionalRenderer(new MenuColors())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        { e.TextColor = e.Item.Enabled ? DashboardStyle.Ink : DashboardStyle.Muted; base.OnRenderItemText(e); }
    }
}
