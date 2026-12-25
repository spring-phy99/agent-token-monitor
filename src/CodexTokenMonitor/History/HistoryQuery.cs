namespace CodexTokenMonitor.History;

public sealed record HistoryFilter(string? FirstDay = null, string? LastDay = null, string? Model = null,
    string? ProjectKey = null, string? Agent = null, string Search = "", UsageSource? Source = null, string? Tool = null);
public sealed record DailyUsage(string Day, UsageTotals Totals)
{
    public CostSummary Cost { get; init; } = CostSummary.Empty;
    public string[] MergedFromDays { get; init; } = [];
    public int MergedRequests { get; init; }
}
public enum SessionSortOrder { SubtreeTokens, SubtreeCost }

public sealed record SessionUsage(string Id, string? Parent, string Agent, string Project, string[] Models,
    UsageTotals Own, UsageTotals Subtree, int Depth, bool ContextOnly, bool HasChildren)
{
    public CostSummary OwnCost { get; init; } = CostSummary.Empty;
    public CostSummary SubtreeCost { get; init; } = CostSummary.Empty;
}

public static class HistoryQuery
{
    public static UsageEntry[] Apply(IEnumerable<UsageEntry> entries, HistoryFilter filter, HistorySettings settings,
        IReadOnlyDictionary<string, string>? titles = null)
    {
        bool hasDateFilter = filter.FirstDay is not null || filter.LastDay is not null;
        bool useBounds = false;
        long? firstMs = null, lastExclusiveMs = null;
        if (hasDateFilter)
            useBounds = UsageCalendar.TryParseDayBounds(filter.FirstDay, filter.LastDay, out firstMs, out lastExclusiveMs);
        bool merge = settings.UseHistoricalDateMerge;
        string? model = filter.Model;
        string? projectKey = filter.ProjectKey;
        string? agent = filter.Agent;
        UsageSource? source = filter.Source;
        string? tool = filter.Tool;
        string search = filter.Search;
        bool hasSearch = search.Length > 0;
        var projectLookup = projectKey is not null || hasSearch ? settings.CreateProjectLookup() : null;

        var result = entries.TryGetNonEnumeratedCount(out int count) ? new List<UsageEntry>(count) : new List<UsageEntry>();
        foreach (var entry in entries)
        {
            if (!settings.IsEntryIncluded(entry)) continue;
            if (hasDateFilter)
            {
                if (entry.At is not long rawAt) continue;
                if (useBounds)
                {
                    long statAt = UsageCalendar.StatisticsAt(rawAt, merge);
                    if (firstMs.HasValue && statAt < firstMs.Value || lastExclusiveMs.HasValue && statAt >= lastExclusiveMs.Value) continue;
                }
                else
                {
                    string day = UsageCalendar.DayString(UsageCalendar.StatisticsDayNumber(rawAt, merge));
                    if (filter.FirstDay is not null && string.CompareOrdinal(day, filter.FirstDay) < 0
                        || filter.LastDay is not null && string.CompareOrdinal(day, filter.LastDay) > 0) continue;
                }
            }
            if (model is not null && entry.Model != model && entry.ModelWithEffort != model
                || agent is not null && entry.Agent != agent
                || source is not null && entry.Source != source
                || tool is not null && !entry.ToolName.Equals(tool, StringComparison.OrdinalIgnoreCase)) continue;
            if (projectKey is not null && projectLookup!.Key(entry.Project) != projectKey) continue;
            if (hasSearch && !entry.ThreadId.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !entry.Project.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !entry.Model.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !entry.ModelWithEffort.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !entry.ToolName.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !projectLookup!.Name(entry.Project).Contains(search, StringComparison.OrdinalIgnoreCase)
                && !(titles is not null && titles.TryGetValue(entry.ThreadId, out string? title) && title.Contains(search, StringComparison.OrdinalIgnoreCase)))
                continue;
            result.Add(entry);
        }
        return result.ToArray();
    }

    private sealed class DayAccumulator
    {
        public TotalsAccumulator Totals;
        public ApiPricing.CostAccumulator Cost;
        public int MergedRequests;
        public HashSet<int>? MergedFromDayNumbers;
    }

    public static DailyUsage[] Daily(IEnumerable<UsageEntry> entries, string? start = null, string? end = null, HistorySettings? settings = null)
    {
        settings ??= new();
        bool merge = settings.UseHistoricalDateMerge;
        var prices = new ApiPricing.PriceLookup(settings);
        var byDay = new Dictionary<int, DayAccumulator>();
        int minDay = int.MaxValue, maxDay = int.MinValue;

        foreach (var entry in entries)
        {
            if (entry.At is not long rawAt) continue;
            long statAt = UsageCalendar.StatisticsAt(rawAt, merge);
            int statDay = UsageCalendar.DayNumberFromMs(statAt);
            if (!byDay.TryGetValue(statDay, out var acc))
            {
                acc = new DayAccumulator();
                byDay.Add(statDay, acc);
                if (statDay < minDay) minDay = statDay;
                if (statDay > maxDay) maxDay = statDay;
            }
            acc.Totals.Add(entry);
            acc.Cost.Add(entry, prices);
            if (statAt != rawAt)
            {
                int rawDay = UsageCalendar.DayNumberFromMs(rawAt);
                if (rawDay != statDay)
                {
                    acc.MergedRequests++;
                    acc.MergedFromDayNumbers ??= [];
                    acc.MergedFromDayNumbers.Add(rawDay);
                }
            }
        }

        DateOnly first, last;
        if (start is not null)
        {
            if (!DateOnly.TryParse(start, out first)) return [];
        }
        else if (byDay.Count > 0) first = DateOnly.FromDayNumber(minDay);
        else return [];

        if (end is not null)
        {
            if (!DateOnly.TryParse(end, out last)) return [];
        }
        else if (byDay.Count > 0) last = DateOnly.FromDayNumber(maxDay);
        else return [];

        if (first > last) return [];

        int firstNum = first.DayNumber, lastNum = last.DayNumber;
        var result = new List<DailyUsage>(lastNum - firstNum + 1);
        for (int dayNum = firstNum; dayNum <= lastNum; dayNum++)
        {
            if (byDay.TryGetValue(dayNum, out var acc))
            {
                string[] mergedFrom = acc.MergedFromDayNumbers is null ? []
                    : acc.MergedFromDayNumbers.Select(UsageCalendar.DayString).ToArray();
                result.Add(new DailyUsage(UsageCalendar.DayString(dayNum), acc.Totals.Build())
                {
                    Cost = acc.Cost.Build(),
                    MergedFromDays = mergedFrom,
                    MergedRequests = acc.MergedRequests
                });
            }
            else
            {
                var date = DateOnly.FromDayNumber(dayNum);
                if (UsageCalendar.OmitEmptyDate(date, settings)) continue;
                result.Add(new DailyUsage(UsageCalendar.DayString(dayNum), UsageTotals.Empty));
            }
        }
        return result.ToArray();
    }

    private sealed class SessionAccumulator
    {
        public TotalsAccumulator OwnTotals;
        public ApiPricing.CostAccumulator OwnCost;
        public readonly HashSet<string> Models = new(StringComparer.Ordinal);
    }

    public static SessionUsage[] Sessions(UsageEntry[] selected, UsageEntry[] all, HistorySettings? settings = null,
        SessionSortOrder sortBy = SessionSortOrder.SubtreeTokens)
    {
        settings ??= new();
        if (selected.Length == 0) return [];
        var metadata = new Dictionary<string, UsageEntry>(StringComparer.Ordinal);
        foreach (var entry in all) metadata.TryAdd(entry.ThreadId, entry);
        var prices = new ApiPricing.PriceLookup(settings);
        var groups = new Dictionary<string, SessionAccumulator>(StringComparer.Ordinal);
        for (int i = 0; i < selected.Length; i++)
        {
            var e = selected[i];
            if (!groups.TryGetValue(e.ThreadId, out var acc))
            {
                metadata.TryAdd(e.ThreadId, e);
                groups[e.ThreadId] = acc = new SessionAccumulator();
            }
            acc.OwnTotals.Add(e);
            acc.OwnCost.Add(e, prices);
            acc.Models.Add(e.Model);
        }

        // Resolve each selected session and its context once. Unwinding a path emits parents first.
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var nodes = new List<SessionUsage>(groups.Count);
        var path = new Stack<string>();
        var onPath = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in groups.Keys)
        {
            string? parent = id;
            while (parent is not null && !positions.ContainsKey(parent) && metadata.TryGetValue(parent, out var entry))
            {
                if (!onPath.Add(parent))
                {
                    // Cut the edge that closes the cycle, preserving descendants leading into it.
                    parent = null;
                    break;
                }
                path.Push(parent);
                parent = entry.ParentId;
            }
            while (path.TryPop(out var child))
            {
                onPath.Remove(child);
                var entry = metadata[child];
                groups.TryGetValue(child, out var acc);
                var totals = acc?.OwnTotals.Build() ?? UsageTotals.Empty;
                var cost = acc?.OwnCost.Build() ?? CostSummary.Empty;
                int depth = parent is not null && positions.TryGetValue(parent, out int index) ? nodes[index].Depth + 1 : 0;
                positions.Add(child, nodes.Count);
                nodes.Add(new(child, parent, entry.Agent, entry.Project, acc?.Models.ToArray() ?? [],
                    totals, totals, depth, ContextOnly: acc is null, HasChildren: false)
                {
                    OwnCost = cost, SubtreeCost = cost
                });
                parent = child;
            }
        }

        // Reverse parent-first order guarantees that a child's rollup is final before it is added.
        var rows = nodes.ToArray();
        for (int i = rows.Length - 1; i >= 0; i--)
        {
            var child = rows[i];
            if (child.Depth == 0) continue;
            int parentIndex = positions[child.Parent!];
            var parent = rows[parentIndex];
            rows[parentIndex] = parent with
            {
                HasChildren = true,
                Subtree = parent.Subtree.Plus(child.Subtree),
                SubtreeCost = parent.SubtreeCost.Plus(child.SubtreeCost)
            };
        }
        return SortSessionTree(rows, sortBy);
    }

    public static SessionUsage[] SortSessionTree(SessionUsage[] tree, SessionSortOrder sortBy)
    {
        if (tree.Length <= 1) return tree;
        var byId = new Dictionary<string, SessionUsage>(tree.Length, StringComparer.Ordinal);
        foreach (var node in tree) byId[node.Id] = node;

        var roots = new List<SessionUsage>();
        var childrenMap = new Dictionary<string, List<SessionUsage>>(StringComparer.Ordinal);
        foreach (var node in tree)
        {
            if (node.Depth > 0 && node.Parent is string parent && byId.ContainsKey(parent))
            {
                if (!childrenMap.TryGetValue(parent, out var list)) childrenMap[parent] = list = [];
                list.Add(node);
            }
            else roots.Add(node);
        }

        int CompareNodes(SessionUsage a, SessionUsage b) => CompareSessionMetrics(
            a.Subtree, a.SubtreeCost, a.Own.Total, a.Id,
            b.Subtree, b.SubtreeCost, b.Own.Total, b.Id, sortBy);

        roots.Sort(CompareNodes);
        foreach (var list in childrenMap.Values) if (list.Count > 1) list.Sort(CompareNodes);

        var ordered = new List<SessionUsage>(tree.Length);
        var pending = new Stack<SessionUsage>();
        for (int i = roots.Count - 1; i >= 0; i--) pending.Push(roots[i]);
        while (pending.TryPop(out var node))
        {
            ordered.Add(node);
            if (childrenMap.TryGetValue(node.Id, out var kids))
                for (int i = kids.Count - 1; i >= 0; i--) pending.Push(kids[i]);
        }
        return ordered.ToArray();
    }

    private static bool IsCompletelyUnpriced(CostSummary cost) => cost.Priced == 0 && cost.Unpriced > 0;

    private static int CompareSessionMetrics(
        UsageTotals subA, CostSummary costA, decimal ownA, string idA,
        UsageTotals subB, CostSummary costB, decimal ownB, string idB,
        SessionSortOrder sortBy)
    {
        if (sortBy == SessionSortOrder.SubtreeCost)
        {
            bool unpricedA = IsCompletelyUnpriced(costA), unpricedB = IsCompletelyUnpriced(costB);
            if (unpricedA != unpricedB) return unpricedA ? 1 : -1;
            int usdCmp = costB.Usd.CompareTo(costA.Usd);
            if (usdCmp != 0) return usdCmp;
        }
        int subCmp = subB.Total.CompareTo(subA.Total);
        if (subCmp != 0) return subCmp;
        int ownCmp = ownB.CompareTo(ownA);
        if (ownCmp != 0) return ownCmp;
        return string.CompareOrdinal(idA, idB);
    }
}
