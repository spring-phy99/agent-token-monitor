using CodexTokenMonitor.History;

internal static class HistoryQueryTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException("Query: " + message); }
        var settings = new HistorySettings();
        var root = new UsageEntry("root-call", "root", null, "主会话", DateTimeOffset.Parse("2026-10-19T04:00:00Z").ToUnixTimeMilliseconds(), "gpt-6.1-sol", @"D:\project", 1_000_000, 800_000, 100_000, 40_000, "synthetic");
        var child = root with { Id = "child-1", ThreadId = "child", ParentId = "root", Agent = "子智能体" };
        var grandchild = child with { Id = "grandchild-call", ThreadId = "grandchild", ParentId = "child", Model = "unknown", Input = 200, Cached = 100, Output = 20, Reasoning = 2 };
        var sibling = child with { Id = "sibling-call", ThreadId = "sibling", Input = 100, Cached = 150, Output = 10, Reasoning = 2 };
        UsageEntry[] rows = [root, child, child with { Id = "child-2" }, grandchild, sibling];
        var tree = HistoryQuery.Sessions(rows, rows, settings);
        Check(tree.Select(r => r.Id).SequenceEqual(["root", "child", "grandchild", "sibling"]), "Depth-first ordering keeps larger own-use siblings first");
        Check(tree[0].Own.Total == 1_100_000 && tree[0].Subtree.Total == 3_300_330 && tree[0].Subtree.Requests == 5, "Branching tree aggregates each request once");
        Check(tree[0].Subtree.Cached == 2_400_100 && tree[0].Subtree.Reasoning == 120_004, "Invalid cache is excluded without adding reasoning twice");
        Check(tree[0].SubtreeCost.Usd == 4.44m && tree[0].SubtreeCost.Priced == 3 && tree[0].SubtreeCost.Unpriced == 2 && tree[0].SubtreeCost.UnpricedTokens == 330, "Mixed priced, unknown and invalid-cache descendants retain coverage");
        var subset = HistoryQuery.Sessions([child, rows[2], grandchild], rows, settings);
        Check(subset[0].ContextOnly && subset[0].Own.Requests == 0 && subset[0].Models.Length == 0 && subset[0].Subtree.Total == 2_200_220, "Filtered ancestor supplies context without its out-of-scope usage");
        Check(subset[0].OwnCost == CostSummary.Empty && subset[0].SubtreeCost.Usd == 2.96m && subset[0].SubtreeCost.Unpriced == 1, "Context-only ancestors never add their own price");
        var orphan = child with { ParentId = "absent" };
        Check(HistoryQuery.Sessions([orphan], [orphan]).Single().Depth == 0, "Missing parent remains a visible root");
        var a = root with { ThreadId = "a", ParentId = "b" }; var b = child with { ThreadId = "b", ParentId = "a" };
        var cycle = HistoryQuery.Sessions([a, b], [a, b]);
        Check(cycle.Length == 2 && cycle[0].Depth == 0 && cycle[0].Subtree.Requests == 2 && cycle[1].Depth == 1, "Cycle is detached before aggregation");
        var tail = child with { ThreadId = "tail", ParentId = "a" };
        var cycleWithTail = HistoryQuery.Sessions([tail], [tail, a, b], settings);
        Check(cycleWithTail.Length == 3 && cycleWithTail.Count(n => n.Depth == 0) == 1
            && cycleWithTail.Single(n => n.Id == "tail").Parent == "a"
            && cycleWithTail.Single(n => n.Id == "a").Subtree == UsageTotals.Of([tail]),
            "A malformed ancestor cycle preserves the valid child edge and its filtered usage");
        const int depth = 12000;
        var chain = Enumerable.Range(0, depth).Select(i => root with
        {
            Id = $"request-{i}", ThreadId = $"thread-{i}", ParentId = i == 0 ? null : $"thread-{i - 1}"
        }).ToArray();
        var deep = HistoryQuery.Sessions(chain, chain, settings);
        var byCost = HistoryQuery.SortSessionTree(deep, SessionSortOrder.SubtreeCost);
        Check(deep.Length == depth && deep[0].Subtree.Requests == depth && deep[^1].Depth == depth - 1
            && byCost.SequenceEqual(deep), "Deep call chains retain full totals and preorder when re-sorted by cost");
        var absentFields = sibling with { Id = "absent-fields", Input = null, Cached = null, Reasoning = null };
        var total = UsageTotals.Of([root, sibling, absentFields]);
        Check(total == new UsageTotals(3, 1_000_100, 800_000, 100_020, 40_002, 1) { CacheEligibleInput = 1_000_000, CacheRequests = 1 }, "Single-pass totals preserve missing-field and invalid-cache rules");
        Check(total.CachePercent == 80m && total.CacheRequests == 1, "Missing and invalid cache fields are excluded from the cache-rate denominator");
        Check(tree[0].Subtree.CacheEligibleInput == 3_000_200 && tree[0].Subtree.CacheRequests == 4, "Subtree combines valid cache denominators, rather than averaging percentages");
        Check(UsageTotals.Of([]) == new UsageTotals(0, 0, 0, 0, 0, 0), "Empty total keeps neutral values");
        Check(HistoryQuery.Apply(rows, new(Search: "PROJECT"), settings).Length == 5, "Project text search is ordinal case-insensitive");
        Check(HistoryQuery.Apply(rows, new("2026-10-20", "2026-10-20"), settings).Length == 0, "Date filtering does not leak the preceding day");
        Console.WriteLine($"PASS: {checks} query assertions (branching, filtered ancestors, cycles, coverage and missing fields).");
    }
}
