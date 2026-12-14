using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed record DashboardGroup(string Key, string Name, string[] Paths, UsageTotals Totals, CostSummary Cost, string Examples = "");
internal sealed record DashboardProjection(UsageEntry[] Selected, UsageTotals Totals, CostSummary Cost,
    DailyUsage[] Days, DashboardGroup[] Projects, DashboardGroup[] Models, SessionUsage[] Sessions)
{
    internal bool SessionsLoaded { get; init; } = true;
}

// No controls or mutable application settings enter this worker-side projection.
internal static class DashboardQuery
{
    private sealed class ProjectAccumulator(string key, string firstPath)
    {
        public readonly string Key = key;
        public readonly string FirstPath = firstPath;
        public readonly HashSet<string> Paths = new(StringComparer.Ordinal) { firstPath };
        public readonly List<string> ExampleThreads = new(3);
        public readonly HashSet<string> SeenThreads = new(StringComparer.Ordinal);
        public TotalsAccumulator Totals;
        public ApiPricing.CostAccumulator Cost;
    }

    private sealed class ModelAccumulator(string name)
    {
        public readonly string Name = name;
        public TotalsAccumulator Totals;
        public ApiPricing.CostAccumulator Cost;
        public long MaxAt = long.MinValue;
    }

    internal static DashboardProjection Build(UsageEntry[] all, HistoryFilter filter, HistorySettings settings,
        IReadOnlyDictionary<string, string> titles, CancellationToken token, bool includeSessions = true,
        SessionSortOrder sessionSort = SessionSortOrder.SubtreeTokens)
    {
        token.ThrowIfCancellationRequested();
        var selected = HistoryQuery.Apply(all, filter, settings, titles);
        token.ThrowIfCancellationRequested();

        var prices = new ApiPricing.PriceLookup(settings);
        var projectLookup = settings.CreateProjectLookup();
        var totalAcc = new TotalsAccumulator();
        var costAcc = new ApiPricing.CostAccumulator();
        var projectMap = new Dictionary<string, ProjectAccumulator>(StringComparer.Ordinal);
        var modelMap = new Dictionary<string, ModelAccumulator>(StringComparer.Ordinal);

        for (int i = 0; i < selected.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var e = selected[i];
            totalAcc.Add(e);
            costAcc.Add(e, prices);

            string pKey = projectLookup.Key(e.Project);
            if (!projectMap.TryGetValue(pKey, out var pAcc))
                projectMap[pKey] = pAcc = new ProjectAccumulator(pKey, e.Project);
            else pAcc.Paths.Add(e.Project);
            pAcc.Totals.Add(e);
            pAcc.Cost.Add(e, prices);
            if (pAcc.ExampleThreads.Count < 3 && pAcc.SeenThreads.Add(e.ThreadId))
                pAcc.ExampleThreads.Add(e.ThreadId);

            string modelKey = settings.SplitModelByEffort ? e.ModelWithEffort : e.Model;
            if (!modelMap.TryGetValue(modelKey, out var mAcc))
                modelMap[modelKey] = mAcc = new ModelAccumulator(modelKey);
            mAcc.Totals.Add(e);
            mAcc.Cost.Add(e, prices);
            if (e.At is long at && at > mAcc.MaxAt) mAcc.MaxAt = at;
        }

        var totals = totalAcc.Build();
        var cost = costAcc.Build();
        token.ThrowIfCancellationRequested();

        var days = HistoryQuery.Daily(selected, filter.FirstDay, filter.LastDay, settings);
        token.ThrowIfCancellationRequested();

        var projects = new DashboardGroup[projectMap.Count];
        int pi = 0;
        foreach (var pAcc in projectMap.Values)
        {
            string examples = pAcc.ExampleThreads.Count == 0 ? ""
                : string.Join("\n", pAcc.ExampleThreads.Select(id => titles.GetValueOrDefault(id) ?? id));
            projects[pi++] = new DashboardGroup(pAcc.Key, projectLookup.Name(pAcc.FirstPath), pAcc.Paths.ToArray(),
                pAcc.Totals.Build(), pAcc.Cost.Build(), examples);
        }
        Array.Sort(projects, static (a, b) => b.Totals.Total.CompareTo(a.Totals.Total));

        var orderedModelNames = ModelOrder.SortNames(modelMap.Values.Select(m => (m.Name, m.MaxAt)));
        var models = new DashboardGroup[orderedModelNames.Length];
        for (int i = 0; i < orderedModelNames.Length; i++)
        {
            var mAcc = modelMap[orderedModelNames[i]];
            models[i] = new DashboardGroup(mAcc.Name, mAcc.Name, [], mAcc.Totals.Build(), mAcc.Cost.Build());
        }

        token.ThrowIfCancellationRequested();
        var sessions = includeSessions ? HistoryQuery.Sessions(selected, all, settings, sessionSort) : [];
        token.ThrowIfCancellationRequested();
        return new(selected, totals, cost, days, projects, models, sessions) { SessionsLoaded = includeSessions };
    }
}
