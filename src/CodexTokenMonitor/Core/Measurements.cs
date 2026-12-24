namespace CodexTokenMonitor.Core;

public sealed class Measurements
{
    public List<Sample> Samples { get; } = [];
    private readonly List<UserMessage> messageEvents = [];
    private readonly Dictionary<string, int> responses = new(StringComparer.Ordinal);
    private readonly HashSet<LogEvent> events = [];
    private readonly HashSet<string> pending = [];
    private Usage? legacyTotal;
    private double? boundary, modelStart, lastUsage, toolBoundary;
    private UserMessage[]? messageCache;
    public UsageOwnership Ownership { get; private set; } = new();
    public int RevisedResponses { get; private set; }
    public int UnallocatedBaselines { get; private set; }
    public long UnallocatedInput { get; private set; }
    public long UnallocatedCached { get; private set; }
    public long UnallocatedOutput { get; private set; }
    public long UnallocatedReasoning { get; private set; }
    public int LegacySamples { get; private set; }
    private long observedInput, observedCached, observedOutput, observedReasoning;
    private readonly HashSet<int> pairedNative = [];
    private readonly Dictionary<(string? Turn, long? Input, long? Cached, long? Output, long? Reasoning), List<int>> nativeMatches = [], legacyMatches = [];
    private bool hasOlderSamples, olderUnmatchedLegacy;
    public bool NeedsReplay { get; private set; }
    public HashSet<int> ChangedSamples { get; } = [];
    public List<Sample> SupersededSamples { get; } = [];
    public string? Model { get; private set; }
    public string? Effort { get; private set; }
    private UsageContext context = UsageContext.Unknown;
    private string? contextOwner;
    public string? TurnId { get; private set; }
    private string? activeAccountingTurn;
    public string? ProjectPath { get; private set; }
    public string Stage { get; private set; } = "idle";
    public double? StageSince { get; private set; }
    public int DuplicateRecords { get; private set; }
    public int InvalidUsage { get; private set; }
    public int MissingTimestamps { get; private set; }
    public double? LastEvent { get; private set; }
    public IReadOnlyList<UserMessage> Messages
    {
        get
        {
            if (messageCache is not null) return messageCache;
            var canonical = messageEvents.Where(m => m.Canonical).GroupBy(m => m.Hash)
                .ToDictionary(g => g.Key, g => g.Select(m => m.At).ToArray());
            messageCache = messageEvents.Where(m => m.Canonical || !canonical.TryGetValue(m.Hash, out var times)
                || !times.Any(t => Math.Abs(t - m.At) < 2000)).DistinctBy(m => m.Id).OrderBy(m => m.At).ToArray();
            return messageCache;
        }
    }

    public void Feed(LogEvent e)
    {
        // Replay from overlapping resume files must not reset request state either.
        if (!events.Add(e)) { DuplicateRecords++; return; }
        if (!Ownership.Accept(e))
        {
            if (e.Kind == "session_meta" || e.Type is "task_started" or "turn_started") activeAccountingTurn = null;
            return;
        }
        if (e.At is double at) LastEvent = Math.Max(LastEvent ?? at, at);
        if (e.MessageHash is string hash && e.At is double messageAt)
        {
            messageEvents.Add(new($"{messageAt:0}:{hash[..16].ToLowerInvariant()}", messageAt, hash, e.Preview ?? "", e.Kind == "event_msg"));
            messageCache = null;
        }
        if (e.Kind == "session_meta")
        {
            activeAccountingTurn = null;
            if (contextOwner is null) { contextOwner = e.Id; context = e.Context; }
            else if (e.Id == contextOwner && e.Context != UsageContext.Unknown) context = e.Context;
            boundary = modelStart = toolBoundary = null;
            pending.Clear();
            Model = e.Model ?? Model;
            Effort = null;
            ProjectPath = e.Cwd ?? ProjectPath;
            Stage = "idle";
            StageSince = null;
            legacyTotal = null;
            return;
        }
        if (e.Kind == "turn_context")
        {
            activeAccountingTurn = Ownership.InheritedTurn ? null : e.TurnId;
            Model = e.Model ?? Model; Effort = e.Effort ?? Effort; ProjectPath = e.Cwd ?? ProjectPath; TurnId = e.TurnId ?? TurnId;
            return;
        }
        if (e.Kind == "event_msg" && e.Type is "task_started" or "turn_started")
        {
            activeAccountingTurn = TurnId = e.TurnId; boundary = e.At; modelStart = toolBoundary = null; pending.Clear(); Stage = "generating"; StageSince = e.At;
            return;
        }
        if (e.Kind == "event_msg" && e.Type is "task_complete" or "task_completed" or "turn_complete" or "turn_aborted")
        {
            activeAccountingTurn = null;
            Stage = "idle"; StageSince = null; boundary = modelStart = toolBoundary = null; pending.Clear(); return;
        }
        if (e.Kind == "event_msg" && e.Type == "item_completed")
        {
            string item = (e.Origin ?? "").Replace("_", "").ToLowerInvariant();
            if (item is "reasoning" or "agentmessage" or "assistantmessage" && e.StartedAt is double start && e.At is double stop
                && start > 0 && start <= stop && (!lastUsage.HasValue || start >= lastUsage) && (!boundary.HasValue || start >= boundary))
                modelStart = Math.Min(modelStart ?? start, start);
            return;
        }
        if (e.Kind == "response_item")
        {
            if (e.Type is "function_call" or "custom_tool_call")
            {
                if (pending.Count == 0) toolBoundary = e.At;
                if (Stage != "tools" || StageSince is null) StageSince = toolBoundary ?? e.At;
                pending.Add(e.CallId ?? "$unknown:" + e.At);
                Stage = "tools";
            }
            else if (e.Type is "function_call_output" or "custom_tool_call_output")
            {
                // Ignore orphan/duplicate outputs; they cannot establish a known request start.
                bool removed = e.CallId is string id && pending.Remove(id);
                if (removed && pending.Count == 0) { boundary = e.At; modelStart = null; Stage = "generating"; StageSince = e.At; }
                else if (!removed) boundary = modelStart = null;
            }
            else if (e.Type == "message" && e.Role == "user" && e.MessageHash is not null)
            { boundary = e.At; }
            return;
        }
        if (e.Kind == "event_msg" && e.Type == "user_message" && e.MessageHash is not null)
        { boundary = e.At; return; }
        if (e.Kind == "token_usage_record")
        {
            if (e.Usage is null) { InvalidUsage++; return; }
            if (e.Id is string id && responses.TryGetValue(id, out int existing))
            {
                var old = Samples[existing];
                string? accountingTurn = MergeAccountingTurn(old.AccountingTurnId, e.TurnId);
                if (SameCounts(old.Usage, e.Usage) && old.Usage.CacheWriteInput == e.Usage.CacheWriteInput
                    && (e.Model is null || e.Model == old.Model))
                {
                    if (old.AccountingTurnId != accountingTurn)
                    {
                        Samples[existing] = old with { AccountingTurnId = accountingTurn };
                        ChangedSamples.Add(existing);
                    }
                    DuplicateRecords++; return;
                }
                // A revision replaces one complete observation, never old usage + new timestamp.
                Samples[existing] = old with { At = e.At, Usage = e.Usage, Model = e.Model ?? Model,
                    TurnId = e.TurnId ?? TurnId, AccountingTurnId = accountingTurn, DurationMs = null, Source = "response-revised" };
                if (old.At is null) MissingTimestamps--;
                if (e.At is null) MissingTimestamps++;
                if (Invalid(old.Usage)) InvalidUsage--;
                if (Invalid(e.Usage)) InvalidUsage++;
                AdjustObserved(old.Usage, -1); AdjustObserved(e.Usage, 1);
                pairedNative.Remove(existing); IndexSample(existing);
                ChangedSamples.Add(existing); RevisedResponses++; return;
            }
            int li = FindMatch(e, legacy: true);
            if (li >= 0)
            {
                var prior = Samples[li]; SupersededSamples.Add(prior);
                Samples[li] = prior with { At = e.At, ResponseId = e.Id, Usage = e.Usage,
                    Model = e.Model ?? prior.Model, TurnId = e.TurnId ?? prior.TurnId, Source = "response+legacy",
                    AccountingTurnId = MergeAccountingTurn(prior.AccountingTurnId, e.TurnId) };
                if (e.Id is string responseId) responses[responseId] = li;
                LegacySamples--; pairedNative.Add(li); ChangedSamples.Add(li);
                DuplicateRecords++; return;
            }
            if (olderUnmatchedLegacy) NeedsReplay = true;
            Add(e, "response");
            if (e.Id is string newId) responses[newId] = Samples.Count - 1;
        }
        else if (e.Kind == "event_msg" && e.Type == "token_count" && e.Usage is not null)
        {
            bool repeat = e.Total is not null && SameCounts(e.Total, legacyTotal);
            int paired = FindMatch(e, legacy: false);
            bool pair = paired >= 0;
            if (!repeat && !pair && hasOlderSamples) NeedsReplay = true;
            if (legacyTotal is null && e.Total is not null)
            {
                long Gap(long? total, long observed, long? current) => Math.Max(0, (total ?? 0) - observed - (pair ? 0 : current ?? 0));
                long input = Gap(e.Total.Input, observedInput, e.Usage.Input), output = Gap(e.Total.Output, observedOutput, e.Usage.Output);
                if (input > 0 || output > 0)
                {
                    UnallocatedBaselines++; UnallocatedInput += input; UnallocatedOutput += output;
                    UnallocatedCached += Gap(e.Total.Cached, observedCached, e.Usage.Cached);
                    UnallocatedReasoning += Gap(e.Total.Reasoning, observedReasoning, e.Usage.Reasoning);
                }
            }
            legacyTotal = e.Total;
            if (pair) pairedNative.Add(paired);
            if (repeat || pair) { DuplicateRecords++; return; }
            Add(e, "legacy");
        }
    }

    private void Add(LogEvent e, string source)
    {
        if (e.At is null) MissingTimestamps++;
        Usage usage = e.Usage!;
        if (Invalid(usage)) InvalidUsage++;
        double? start = modelStart ?? boundary;
        double? end = toolBoundary.HasValue && e.At.HasValue ? Math.Min(toolBoundary.Value, e.At.Value) : e.At;
        double? duration = end - start;
        Samples.Add(new(e.At, e.Id, e.TurnId ?? TurnId, Model, usage, duration > 0 ? duration : null,
            modelStart.HasValue ? "stream" : "request", source, ProjectPath)
            { Context = context, Effort = Effort, AccountingTurnId = e.TurnId ?? activeAccountingTurn });
        if (e.Model is not null) Samples[^1] = Samples[^1] with { Model = e.Model };
        if (source == "legacy") LegacySamples++;
        AdjustObserved(usage, 1); ChangedSamples.Add(Samples.Count - 1);
        IndexSample(Samples.Count - 1);
        lastUsage = e.At;
        modelStart = toolBoundary = null;
        // If tools are still running a future sample cannot time the remaining tool interval.
        boundary = pending.Count == 0 ? e.At : null;
        if (Stage == "generating" && e.At.HasValue) StageSince = e.At;
    }

    private static bool SameCounts(Usage? a, Usage? b) => a is not null && b is not null
        && a.Input == b.Input && a.Cached == b.Cached && a.Output == b.Output && a.Reasoning == b.Reasoning;
    internal static string? MergeAccountingTurn(string? first, string? second) =>
        first is null ? second : second is null || first.Equals(second, StringComparison.OrdinalIgnoreCase) ? first : "";
    private static bool Invalid(Usage usage) => usage.Output is null or < 0 || usage.Input is null or < 0
        || usage.Reasoning < 0 || usage.Reasoning > usage.Output || usage.Cached < 0 || usage.Cached > usage.Input;
    private int FindMatch(LogEvent e, bool legacy)
    {
        string? turn = e.TurnId ?? TurnId;
        var u = e.Usage!;
        if (!(legacy ? legacyMatches : nativeMatches).TryGetValue((turn, u.Input, u.Cached, u.Output, u.Reasoning), out var candidates)) return -1;
        // Equal quantities in a known turn are paired one-for-one. A cursor that
        // discarded possible candidates requests a source replay instead of guessing.
        for (int j = candidates.Count - 1; j >= 0; j--)
        {
            int i = candidates[j];
            var s = Samples[i];
            if ((s.Source == "legacy") != legacy || !SameCounts(s.Usage, e.Usage) || !legacy && pairedNative.Contains(i))
            { candidates.RemoveAt(j); continue; }
            if (turn is not null && s.TurnId == turn || turn is null && s.TurnId is null
                && e.At.HasValue && s.At.HasValue && Math.Abs(e.At.Value - s.At.Value) <= 2000)
            { candidates.RemoveAt(j); return i; }
        }
        return -1;
    }
    private void IndexSample(int index)
    {
        var s = Samples[index]; var u = s.Usage;
        var map = s.Source == "legacy" ? legacyMatches : nativeMatches;
        var key = (s.TurnId, u.Input, u.Cached, u.Output, u.Reasoning);
        if (!map.TryGetValue(key, out var indices)) map[key] = indices = [];
        indices.Add(index);
    }
    private void AdjustObserved(Usage usage, int sign)
    {
        observedInput += sign * (usage.Input ?? 0); observedCached += sign * (usage.Cached ?? 0);
        observedOutput += sign * (usage.Output ?? 0); observedReasoning += sign * (usage.Reasoning ?? 0);
    }

    public MeasurementState Capture()
    {
        int first = Math.Max(0, Samples.Count - 128);
        return new()
        {
            Ownership = Ownership with { }, Recent = Samples.Skip(first).ToArray(), Paired = pairedNative.Where(i => i >= first).Select(i => i - first).ToArray(),
            HasOlderSamples = hasOlderSamples || first > 0,
            OlderUnmatchedLegacy = olderUnmatchedLegacy || Samples.Take(first).Any(s => s.Source == "legacy"),
            Model = Model, Effort = Effort, TurnId = TurnId, ActiveAccountingTurn = activeAccountingTurn, ProjectPath = ProjectPath, Context = context, ContextOwner = contextOwner,
            LegacyTotal = legacyTotal, Boundary = boundary, ModelStart = modelStart, LastUsage = lastUsage, ToolBoundary = toolBoundary,
            Pending = pending.ToArray(), Stage = Stage, LastEvent = LastEvent,
            InvalidUsage = InvalidUsage, MissingTimestamps = MissingTimestamps, LegacySamples = LegacySamples,
            RevisedResponses = RevisedResponses, UnallocatedBaselines = UnallocatedBaselines,
            UnallocatedInput = UnallocatedInput, UnallocatedCached = UnallocatedCached, UnallocatedOutput = UnallocatedOutput, UnallocatedReasoning = UnallocatedReasoning,
            ObservedInput = observedInput, ObservedCached = observedCached, ObservedOutput = observedOutput, ObservedReasoning = observedReasoning
        };
    }
    public static Measurements Restore(MeasurementState s)
    {
        var m = new Measurements
        {
            Ownership = s.Ownership with { }, Model = s.Model, Effort = s.Effort, TurnId = s.TurnId, activeAccountingTurn = s.ActiveAccountingTurn, ProjectPath = s.ProjectPath, context = s.Context, contextOwner = s.ContextOwner,
            legacyTotal = s.LegacyTotal, boundary = s.Boundary, modelStart = s.ModelStart, lastUsage = s.LastUsage, toolBoundary = s.ToolBoundary,
            Stage = s.Stage, LastEvent = s.LastEvent, InvalidUsage = s.InvalidUsage, MissingTimestamps = s.MissingTimestamps, LegacySamples = s.LegacySamples,
            RevisedResponses = s.RevisedResponses, UnallocatedBaselines = s.UnallocatedBaselines,
            UnallocatedInput = s.UnallocatedInput, UnallocatedCached = s.UnallocatedCached, UnallocatedOutput = s.UnallocatedOutput, UnallocatedReasoning = s.UnallocatedReasoning,
            observedInput = s.ObservedInput, observedCached = s.ObservedCached, observedOutput = s.ObservedOutput, observedReasoning = s.ObservedReasoning
        };
        m.hasOlderSamples = s.HasOlderSamples; m.olderUnmatchedLegacy = s.OlderUnmatchedLegacy;
        m.Samples.AddRange(s.Recent); m.pairedNative.UnionWith(s.Paired); m.pending.UnionWith(s.Pending);
        for (int i = 0; i < m.Samples.Count; i++)
        { if (m.Samples[i].ResponseId is string id) m.responses[id] = i; m.IndexSample(i); }
        return m;
    }

    internal static Measurements FromAntigravity(AntigravitySessionData data)
    {
        var m = new Measurements
        {
            Model = data.LatestModel,
            ProjectPath = data.ProjectPath,
            Stage = data.Stage,
            StageSince = data.StageSince,
            LastEvent = data.LastEvent
        };
        m.Samples.AddRange(data.Samples);
        return m;
    }

    internal static Measurements FromWorkBuddy(WorkBuddySessionData data)
    {
        var m = new Measurements
        {
            Model = data.LatestModel,
            ProjectPath = data.ProjectPath,
            Stage = data.Stage,
            LastEvent = data.LastEvent
        };
        m.Samples.AddRange(data.Samples);
        return m;
    }
}
