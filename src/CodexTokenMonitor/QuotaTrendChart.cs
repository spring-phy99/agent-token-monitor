using System.Drawing.Drawing2D;
using System.Globalization;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class QuotaTrendChart : Control
{
    private QuotaWindowTrend? window;
    private QuotaTrendPoint[] points = [];
    private DateTimeOffset start, end;
    private string title = "";
    private string? samplingStatus;
    private bool ambiguous, allHistory;
    private int selected = -1, measuredWidth = -1;

    internal QuotaTrendChart()
    {
        SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        AccessibleName = "额度趋势图";
        AccessibleRole = AccessibleRole.Chart;
    }

    internal void SetSeries(string label, QuotaWindowTrend? series, DateTimeOffset from, DateTimeOffset to,
        bool ambiguousAccount, string? status, bool fullHistory = false)
    {
        bool sameSeries = title == label && allHistory == fullHistory && (fullHistory ? start == from : end - start == to - from);
        title = label; window = series; start = from; end = to; ambiguous = ambiguousAccount; samplingStatus = status;
        allHistory = fullHistory;
        ReloadPoints(sameSeries);
    }

    private Rectangle PlotBox()
    {
        int left = LogicalToDeviceUnits(44), right = LogicalToDeviceUnits(8);
        int top = Font.Height * 2 + LogicalToDeviceUnits(22), bottom = Font.Height + LogicalToDeviceUnits(15);
        return new(left, top, Math.Max(1, Width - left - right), Math.Max(1, Height - top - bottom));
    }

    private void ReloadPoints(bool keepSelection)
    {
        var previous = keepSelection && selected >= 0 ? points[selected].At : (DateTimeOffset?)null;
        measuredWidth = PlotBox().Width;
        points = window?.GetPoints(start, end, measuredWidth) ?? [];
        selected = previous.HasValue ? Array.FindIndex(points, p => p.At == previous.Value) : -1;
        UpdateDescription();
        if (Focused && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (window is not null && PlotBox().Width != measuredWidth) ReloadPoints(keepSelection: true);
    }

    private static Color LabelInk => SystemInformation.HighContrast ? SystemColors.WindowText : DashboardStyle.Muted;
    private static Color TraceInk => SystemInformation.HighContrast ? SystemColors.Highlight : DashboardStyle.Accent;
    private string Readout()
    {
        int i = selected >= 0 ? selected : points.Length - 1;
        if (i < 0) return ambiguous ? "额度归属待确认" : samplingStatus ?? "本时段暂无观测";
        var p = points[i];
        string value = p.Percent is double percent ? "剩余 " + QuotaTrendView.FormatPercent(percent) : "记录冲突";
        string delta = p is { Delta: double change, Anonymous: false } && !p.ResetBoundary
            ? $" · 较前次 {change.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)} 个百分点" : "";
        string provenance = p.Anonymous ? " · 账户未识别" : p.ResetBoundary ? " · 新周期" : "";
        string status = selected < 0 && samplingStatus is { Length: > 0 } ? " · " + samplingStatus : "";
        return $"{QuotaTrendView.FullTime(p.At)} 观测  {value}{delta}{provenance}{status}";
    }

    private void UpdateDescription()
    {
        string period = allHistory
            ? window is null ? "全部历史" : $"全部历史 {ShanghaiDate(start)} 至 {ShanghaiDate(end)}"
            : $"近 {(end - start).TotalDays:0} 天";
        AccessibleDescription = $"{title}，{period}。{Readout()}。北京时间。左右方向键可查看相邻记录。";
    }
    private static string ShanghaiDate(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private void SelectPoint(int index)
    {
        if (selected == index) return;
        selected = index;
        UpdateDescription();
        AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
        Invalidate();
    }

    private float X(DateTimeOffset time, Rectangle plot) =>
        plot.Left + (start == end ? plot.Width / 2f : (float)((time - start).TotalSeconds / (end - start).TotalSeconds * plot.Width));
    private static float Y(double percent, Rectangle plot) => plot.Bottom - (float)(percent * .01 * plot.Height);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.Clear(SystemInformation.HighContrast ? SystemColors.Window : DashboardStyle.Surface);
        const TextFormatFlags text = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        using var titleFont = Presentation.BoldTextFont(10.5f);
        int titleHeight = Math.Max(Font.Height + LogicalToDeviceUnits(2), titleFont.Height);
        TextRenderer.DrawText(g, title, titleFont, new Rectangle(0, 0, Width, titleHeight),
            SystemInformation.HighContrast ? SystemColors.WindowText : DashboardStyle.Ink, text);
        TextRenderer.DrawText(g, Readout(), Font, new Rectangle(0, titleHeight + LogicalToDeviceUnits(2), Width, Font.Height + 2), LabelInk, text);
        var plot = PlotBox();
        if (window is null || plot.Height < LogicalToDeviceUnits(34) || plot.Width < LogicalToDeviceUnits(75)) return;
        float scale = DeviceDpi / 96f;
        using var rule = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : DashboardStyle.Hairline);
        foreach (int tick in new[] { 100, 50, 0 })
        {
            int y = (int)Math.Round(Y(tick, plot));
            g.DrawLine(rule, plot.Left, y, plot.Right, y);
            TextRenderer.DrawText(g, tick + "%", Font, new Rectangle(0, y - Font.Height / 2, plot.Left - LogicalToDeviceUnits(6), Font.Height + 2),
                LabelInk, text | TextFormatFlags.Right);
        }
        var xAxis = new Rectangle(plot.Left, plot.Bottom + LogicalToDeviceUnits(6), plot.Width, Font.Height + 2);
        var span = end - start;
        bool crossesYear = start.ToOffset(TimeSpan.FromHours(8)).Year != end.ToOffset(TimeSpan.FromHours(8)).Year;
        string format = crossesYear ? "yyyy-MM-dd" : span.TotalMinutes < 2 ? "HH:mm:ss" : span.TotalDays <= 1 ? "MM-dd HH:mm" : "MM-dd";
        int labelWidth = TextRenderer.MeasureText(g, start.ToOffset(TimeSpan.FromHours(8)).ToString(format, CultureInfo.InvariantCulture),
            Font, Size.Empty, text).Width + LogicalToDeviceUnits(8);
        for (int i = 0; i < 3; i++)
        {
            bool singleLabel = span == TimeSpan.Zero || xAxis.Width < 2 * labelWidth;
            if (singleLabel ? i != 1 : i == 1 && xAxis.Width < 3 * labelWidth) continue;
            var at = (i == 2 ? end : start.AddTicks(span.Ticks / 2 * i)).ToOffset(TimeSpan.FromHours(8));
            TextRenderer.DrawText(g, at.ToString(format, CultureInfo.InvariantCulture), Font, xAxis, LabelInk,
                text | (i == 0 ? TextFormatFlags.Left : i == 1 ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right));
        }
        if (points.Length > 0) DrawPoints(g, plot, scale);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1));
    }

    private void DrawPoints(Graphics g, Rectangle plot, float scale)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var trace = new Pen(TraceInk, 2f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var mark = new SolidBrush(TraceInk);
        using var boundary = new Pen(SystemInformation.HighContrast ? LabelInk : Color.FromArgb(100, LabelInk)) { DashStyle = DashStyle.Dot };
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            float x = X(p.At, plot);
            if (p.ResetBoundary) g.DrawLine(boundary, x, plot.Top, x, plot.Bottom);
            if (p.Percent is not double percent) continue;
            float y = Y(percent, plot);
            if (i > 0 && p.ConnectPrevious && !p.Anonymous && !p.ResetBoundary && points[i - 1].Percent is double earlier)
            {
                float previousY = Y(earlier, plot);
                g.DrawLine(trace, X(points[i - 1].At, plot), previousY, x, previousY);
                g.DrawLine(trace, x, previousY, x, y);
            }
            if (p.Anonymous || !p.ConnectPrevious || p.ResetBoundary || i == 0 || i == points.Length - 1)
                g.FillEllipse(mark, x - 2 * scale, y - 2 * scale, 4 * scale, 4 * scale);
        }
        if (selected < 0) return;
        var point = points[selected];
        float atX = X(point.At, plot);
        using var guide = new Pen(SystemInformation.HighContrast ? TraceInk : Color.FromArgb(135, TraceInk), scale)
            { DashStyle = DashStyle.Dash };
        g.DrawLine(guide, atX, plot.Top, atX, plot.Bottom);
        if (point.Percent is double atLevel)
        {
            float y = Y(atLevel, plot);
            using var ring = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Window : DashboardStyle.Surface);
            g.FillEllipse(ring, atX - 6 * scale, y - 6 * scale, 12 * scale, 12 * scale);
            g.FillEllipse(mark, atX - 4 * scale, y - 4 * scale, 8 * scale, 8 * scale);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var plot = PlotBox();
        if (points.Length == 0 || !Rectangle.Inflate(plot, LogicalToDeviceUnits(6), LogicalToDeviceUnits(6)).Contains(e.Location))
        { SelectPoint(-1); return; }
        int lo = 0, hi = points.Length - 1;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (X(points[mid].At, plot) < e.X) lo = mid + 1; else hi = mid;
        }
        if (lo > 0 && Math.Abs(e.X - X(points[lo - 1].At, plot)) < Math.Abs(e.X - X(points[lo].At, plot))) lo--;
        SelectPoint(Math.Abs(e.X - X(points[lo].At, plot)) <= LogicalToDeviceUnits(10) ? lo : -1);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (points.Length == 0) return;
        int current = selected < 0 ? points.Length - 1 : selected;
        int index = e.KeyCode switch { Keys.Left => Math.Max(0, current - 1), Keys.Right => Math.Min(points.Length - 1, current + 1),
            Keys.Home => 0, Keys.End => points.Length - 1, _ => -1 };
        if (index >= 0) { SelectPoint(index); e.Handled = true; }
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SelectPoint(-1); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); SelectPoint(-1); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
}
