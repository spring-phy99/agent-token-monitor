namespace CodexTokenMonitor.History;

// Logs remain canonical. Unidentified overlapping observations are visible as pending, never silently lost or added twice.
public static class UsageReconciliation
{
    public sealed record Result(UsageEntry[] Entries, RealtimeObservation[] Pending, SourceReconciliation Summary);
    private readonly record struct Quantities(string Thread, string Model, long? Input, long? Cached, long? Output, long? Reasoning);
    private static Quantities Key(UsageEntry e) => new(e.ThreadId, e.Model, e.Input, e.Cached, e.Output, e.Reasoning);

    private static PaymentChannel ConfirmPaymentChannel(UsageEntry canonical, List<UsageEntry> observations)
    {
        if (canonical.ContextConflict || canonical.UsageConflict || canonical.IsAntigravity) return PaymentChannel.Unknown;
        var channel = canonical.PaymentChannel;
        var quantities = Key(canonical);
        foreach (var observation in observations)
        {
            if (observation.ContextConflict || quantities != Key(observation)) return PaymentChannel.Unknown;
            var candidate = observation.PaymentChannel;
            if (candidate == PaymentChannel.Unknown) continue;
            if (channel != PaymentChannel.Unknown && channel != candidate) return PaymentChannel.Unknown;
            channel = candidate;
        }
        return channel;
    }

    private static int CompareEntries(UsageEntry a, UsageEntry b)
    {
        int cmp = Nullable.Compare(a.At, b.At);
        return cmp != 0 ? cmp : string.CompareOrdinal(a.Id, b.Id);
    }

    public static Result Build(IReadOnlyList<UsageEntry> logs, IReadOnlyList<UsageEntry> live)
    {
        if (live.Count == 0)
        {
            var sorted = new UsageEntry[logs.Count];
            for (int i = 0; i < logs.Count; i++) sorted[i] = logs[i];
            Array.Sort(sorted, CompareEntries);
            return new(sorted, [], new(0, 0, 0, 0, 0));
        }

        // Only index log threads that actually appear in live observations.
        var liveThreads = new HashSet<string>(StringComparer.Ordinal);
        bool anyLiveHasResponseId = false;
        for (int i = 0; i < live.Count; i++)
        {
            liveThreads.Add(live[i].ThreadId);
            if (live[i].ResponseId is not null) anyLiveHasResponseId = true;
        }

        var byId = anyLiveHasResponseId ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
        var threads = new HashSet<string>(StringComparer.Ordinal);
        var legacyThreads = anyLiveHasResponseId ? new HashSet<string>(StringComparer.Ordinal) : null;
        var quantities = new Dictionary<Quantities, List<UsageEntry>>();

        for (int i = 0; i < logs.Count; i++)
        {
            var e = logs[i];
            if (!liveThreads.Contains(e.ThreadId)) continue;
            threads.Add(e.ThreadId);
            byId?.TryAdd(e.Id, i);
            if (legacyThreads is not null && e.Evidence == "兼容记录") legacyThreads.Add(e.ThreadId);
            var key = Key(e);
            if (!quantities.TryGetValue(key, out var bucket)) quantities[key] = bucket = [];
            bucket.Add(e);
        }

        var rows = new List<UsageEntry>(logs.Count + live.Count);
        rows.AddRange(logs);
        var pending = new List<RealtimeObservation>();
        int matched = 0, included = 0;
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        var weak = new List<UsageEntry>(live.Count);
        Dictionary<string, List<UsageEntry>>? byResponseKey = anyLiveHasResponseId ? new(StringComparer.Ordinal) : null;

        for (int i = 0; i < live.Count; i++)
        {
            var e = live[i];
            if (e.ResponseId is null) weak.Add(e);
            else
            {
                string rKey = UsageEntry.Hash("response:" + e.ThreadId + ":" + e.ResponseId);
                if (!byResponseKey!.TryGetValue(rKey, out var list)) byResponseKey[rKey] = list = [];
                list.Add(e);
            }
        }

        if (byResponseKey is not null)
        {
            foreach (var (rKey, list) in byResponseKey)
            {
                if (list.Count > 1) list.Sort(CompareEntries);
                if (byId!.TryGetValue(rKey, out var logIndex))
                {
                    var log = rows[logIndex];
                    var channel = ConfirmPaymentChannel(log, list);
                    if (channel != log.PaymentChannel) rows[logIndex] = log with { PaymentChannel = channel };
                    // An exact ID reserves its corresponding log even when quantities disagree.
                    consumed.Add(log.Id);
                    var logKey = Key(log);
                    int match = -1;
                    for (int i = 0; i < list.Count; i++)
                        if (logKey == Key(list[i])) { match = i; break; }
                    for (int i = 0; i < list.Count; i++)
                    {
                        var e = list[i];
                        if (i == match) matched++;
                        else pending.Add(new(e, logKey == Key(e) ? "同一响应 ID 的重复观测" : "相同响应 ID 的用量或模型冲突"));
                    }
                    continue;
                }
                var first = list[0];
                var liveChannel = ConfirmPaymentChannel(first, list);
                if (liveChannel != first.PaymentChannel) first = first with { PaymentChannel = liveChannel };
                if (legacyThreads!.Contains(first.ThreadId)) weak.Add(first);
                else { rows.Add(first); included++; }
                for (int i = 1; i < list.Count; i++)
                    pending.Add(new(list[i], "同一响应 ID 的重复或修订观测，等待对账"));
            }
        }

        var claims = new Dictionary<string, int>(StringComparer.Ordinal);
        var weakMatches = new List<(UsageEntry Entry, List<string>? Candidates)>(weak.Count);
        for (int i = 0; i < weak.Count; i++)
        {
            var e = weak[i];
            if (!threads.Contains(e.ThreadId)) { rows.Add(e); included++; continue; }
            List<string>? candidates = null;
            if (e.At is long at && quantities.TryGetValue(Key(e), out var same))
            {
                for (int j = 0; j < same.Count; j++)
                {
                    var x = same[j];
                    if (x.At is long time && Math.Abs((decimal)time - at) <= 2000
                        && !consumed.Contains(x.Id) && (e.ResponseId is null || x.Evidence == "兼容记录"))
                    {
                        candidates ??= [];
                        candidates.Add(x.Id);
                        claims[x.Id] = claims.GetValueOrDefault(x.Id) + 1;
                    }
                }
            }
            weakMatches.Add((e, candidates));
        }

        for (int i = 0; i < weakMatches.Count; i++)
        {
            var (entry, candidates) = weakMatches[i];
            if (candidates is { Count: 1 } && claims[candidates[0]] == 1) matched++;
            else
            {
                string reason = candidates is { Count: > 0 } ? "多个观测或日志候选，无法唯一配对" : "缺少跨来源响应关联依据；保留观测，未加入确定总量";
                pending.Add(new(entry, reason));
            }
        }

        var finalEntries = rows.ToArray();
        Array.Sort(finalEntries, CompareEntries);
        var finalPending = pending.ToArray();
        Array.Sort(finalPending, static (a, b) => CompareEntries(a.Entry, b.Entry));
        decimal pendingInput = 0, pendingOutput = 0;
        for (int i = 0; i < finalPending.Length; i++)
        {
            pendingInput += finalPending[i].Entry.Input ?? 0;
            pendingOutput += finalPending[i].Entry.Output ?? 0;
        }
        return new(finalEntries, finalPending, new(included, matched, finalPending.Length, pendingInput, pendingOutput));
    }
}
