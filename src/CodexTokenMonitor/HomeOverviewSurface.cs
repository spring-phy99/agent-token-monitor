using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed record HomeHeatmapDay(DateOnly Day, decimal Tokens, CostSummary Cost, int Requests,
    bool IsFuture, string? TopProject, string? TopModel)
{
    internal string CostText => Requests == 0 ? "—" : Cost.Display;
    internal string Summary(bool compact) => $"{UsageDisplay.Number(Tokens, compact, groupUnits: true)} Token · {CostText} · {Requests:N0} 次";
    internal string Destination => TopProject is null && TopModel is null ? "—" : $"{TopProject ?? "—"} · {TopModel ?? "—"}";
}

internal sealed class HomeActivityAccumulator
{
    internal TotalsAccumulator Totals;
    internal ApiPricing.CostAccumulator Cost;
    private readonly Dictionary<string, (string Name, decimal Tokens)> projectTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, decimal> modelTokens = new(StringComparer.OrdinalIgnoreCase);

    internal void Add(UsageEntry row, ApiPricing.PriceLookup prices, HistorySettings.ProjectLookup projects)
    {
        Totals.Add(row);
        Cost.Add(row, prices);
        var project = projects.Resolve(row.Project);
        projectTokens[project.Key] = (project.Name, projectTokens.GetValueOrDefault(project.Key).Tokens + row.Total);
        var model = string.IsNullOrWhiteSpace(row.Model) ? "未知模型" : row.Model;
        modelTokens[model] = modelTokens.GetValueOrDefault(model) + row.Total;
    }

    internal HomeHeatmapDay Build(DateOnly day)
    {
        var totals = Totals.Build();
        var project = projectTokens.Values.MaxBy(p => p.Tokens);
        var model = modelTokens.MaxBy(p => p.Value);
        string? Label(string name, decimal tokens) => totals.Total <= 0 ? null : $"{name} {100m * tokens / totals.Total:0.#}%";
        return new(day, totals.Total, Cost.Build(), totals.Requests, false,
            Label(project.Name, project.Tokens), Label(model.Key, model.Value));
    }
}

internal sealed record HomeOverviewData(string PeriodCaption, UsageTotals PeriodTotals, CostSummary PeriodCost,
    UsageTotals TodayTotals, CostSummary TodayCost, SubscriptionCycleEvaluation[] Subscriptions,
    HomeHeatmapDay[] HeatmapDays, SpeedTierSummary SpeedTiers, bool CompactNumbers,
    int AntigravityRequests = 0, int WorkBuddyRequests = 0,
    bool IncludeCodex = true, bool IncludeAntigravity = true, bool IncludeWorkBuddy = false);

internal sealed class HomeOverviewSurface : Panel
{
    private const int HeroHeight = 132, CardGap = 9;
    // The three quota rows and seven calendar rows have a fixed amount of content.
    internal int MaximumContentHeight => LogicalToDeviceUnits(HeroHeight + CardGap + 284);
    private readonly HomeHeroBand hero = new();
    private readonly HomeQuotaCard quota = new();
    private readonly HomeHeatmap heatmap = new();
    internal static Color WarmGround => DashboardStyle.Canvas;
    internal HomeOverviewData? CurrentData { get; private set; }
    internal bool HeatmapByCost => heatmap.ByCost;
    internal event Action? SubscriptionRequested;
    internal event Action? QuotaRequested;
    internal event Action<string>? DaySelected;

    public HomeOverviewSurface()
    {
        DoubleBuffered = true;
        AccessibleName = "用量总览主页";
        Dock = DockStyle.Fill;
        BackColor = WarmGround;
        Controls.AddRange([hero, quota, heatmap]);
        hero.SubscriptionRequested += () => SubscriptionRequested?.Invoke();
        quota.OpenRequested += () => QuotaRequested?.Invoke();
        heatmap.DaySelected += day => DaySelected?.Invoke(UsageCalendar.DayString(day.DayNumber));
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (heatmap is null || Width < 2 || Height < 2) return;
        int gap = LogicalToDeviceUnits(CardGap);
        // In a short window preserve space for quota names, reset times and both meters.
        int heroHeight = Math.Min(Height, Math.Clamp(Height - LogicalToDeviceUnits(226),
            LogicalToDeviceUnits(110), LogicalToDeviceUnits(HeroHeight)));
        int y = heroHeight + gap, h = Math.Max(0, Height - y);
        int w = Math.Min(LogicalToDeviceUnits(420), (int)Math.Round((Width - gap) * .34));
        hero.Bounds = new(0, 0, Width, heroHeight);
        quota.Bounds = new(0, y, w, h);
        heatmap.Bounds = new(w + gap, y, Math.Max(0, Width - w - gap), h);
    }

    internal void SetData(HomeOverviewData value)
    {
        CurrentData = value;
        hero.SetData(value);
        heatmap.SetData(value);
        AccessibleDescription = $"{value.PeriodCaption}；总计 {UsageDisplay.Tokens(value.PeriodTotals.Total, value.CompactNumbers)} Token。";
    }

    internal void SelectDay(DateOnly? day) => heatmap.SelectDay(day);
    internal void SetQuota(QuotaPageSnapshot snapshot, string? toolFilter) => quota.SetSnapshot(snapshot, toolFilter);
    internal void SetQuotaFilter(string? toolFilter) => quota.SetToolFilter(toolFilter);

    internal void SetCompactNumbers(bool compact)
    {
        if (CurrentData is { } data && data.CompactNumbers != compact)
            SetData(data with { CompactNumbers = compact });
    }

    internal void RefreshTheme()
    {
        BackColor = WarmGround;
        hero.RefreshTheme();
        Invalidate(true);
    }
}

internal abstract class HomeOverviewCard : Control
{
    protected HomeOverviewCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        Margin = Padding.Empty;
        BackColor = DashboardStyle.Surface;
    }
    protected int U(int logical) => LogicalToDeviceUnits(logical);
    protected int Inset => U(Width < U(280) ? 8 : 14);
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(DashboardStyle.Canvas);
        if (Width < 8 || Height < 8) return;
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        WarmIsland.DrawSurface(e.Graphics, new RectangleF(.5f, .5f, Width - 2f, Height - U(3) - 1f), U(18));
    }

    protected static void Write(Graphics g, string text, Font font, Color color, Rectangle area,
        TextFormatFlags alignment = TextFormatFlags.Left)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        TextRenderer.DrawText(g, text, font, area, color, alignment | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    protected static void RoundFill(Graphics g, RectangleF bounds, float radius, Color color)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var path = FluentGeometry.Rounded(bounds, Math.Min(radius, Math.Min(bounds.Height, bounds.Width) / 2));
        using var fill = new SolidBrush(color);
        g.FillPath(fill, path);
    }
}

