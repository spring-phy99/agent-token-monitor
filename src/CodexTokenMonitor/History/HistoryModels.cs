using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexTokenMonitor.History;

public enum UsageSource { Logs, Realtime }
public enum PaymentChannel { Unknown, ChatGpt, ApiKey }
public enum RequestedSpeed { Unknown, Standard, Fast }
public sealed record TurnSpeedEvidence(string ThreadId, string TurnId, RequestedSpeed Speed);

public sealed record UsageEntry(string Id, string ThreadId, string? ParentId, string Agent,
    long? At, string Model, string Project, long? Input, long? Cached, long? Output, long? Reasoning, string Evidence)
{
    internal const string RevisedEvidence = "逐请求记录 · 已修订";
    public Core.UsageContext Context { get; init; } = Core.UsageContext.Unknown;
    public UsageSource Source { get; init; } = UsageSource.Logs;
    // Per-request authentication evidence. The account that created a thread can differ from the caller.
    public PaymentChannel PaymentChannel { get; init; }
    public string? ResponseId { get; init; }
    public string? TurnId { get; init; }
    public RequestedSpeed RequestedSpeed { get; init; }
    public long? CacheWriteInput { get; init; }
    public bool ContextInferred { get; init; }
    public bool ContextConflict { get; init; }
    public bool UsageConflict { get; init; }
    public string Effort { get; init; } = "";
    public bool IsAntigravity => Context.Provider.Equals(Core.AntigravityDbReader.ProviderName, StringComparison.OrdinalIgnoreCase);
    public bool IsWorkBuddy => Context.Provider.Equals(Core.WorkBuddyLogReader.ProviderName, StringComparison.OrdinalIgnoreCase);
    public bool IsCodex => !IsAntigravity && !IsWorkBuddy;
    public string ToolName => IsAntigravity ? "Antigravity" : IsWorkBuddy ? "WorkBuddy" : "Codex";
    public string ModelWithEffort => Effort.Length > 0 ? $"{Model} ({Effort})" : Model;
    public decimal Total => (decimal)(Input ?? 0) + (Output ?? 0);
    public string? Day => At is long at ? UsageCalendar.DayString(UsageCalendar.DayNumberFromMs(at)) : null;
    public long? StatisticsAt => UsageCalendar.StatisticsAt(At);
    public string? StatisticsDay => UsageCalendar.StatisticsDay(At);
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

public sealed record ParseDiagnostics(int Malformed = 0, int Oversized = 0, int Inherited = 0,
    int InvalidUsage = 0, int MissingTimestamp = 0, int PendingTail = 0, int Legacy = 0)
{
    public int RevisedResponses { get; init; }
    public int UnallocatedBaselines { get; init; }
    public long UnallocatedInput { get; init; }
    public long UnallocatedOutput { get; init; }
    public long UnallocatedCached { get; init; }
    public long UnallocatedReasoning { get; init; }
}
public sealed record ParsedHistory(UsageEntry[] Entries, ParseDiagnostics Diagnostics)
{
    internal CreditSnapshot[] CreditSnapshots { get; init; } = [];
    internal QuotaObservation[] QuotaObservations { get; init; } = [];
    internal WorkBuddyCreditCharge[] WorkBuddyCredits { get; init; } = [];
}
internal sealed record WorkBuddyCreditCharge(string EventId, long AtMs, string Model, double Credit, double? OriginalCredit);
public sealed record ScanProgress(int Done, int Total, string Message);
public sealed record ScanFailure(string Path, string Kind, string Reason);
public sealed record ScanReport(int Files, int Updated, int Unchanged, int Failed, int MissingSources,
    int Compressed, int Malformed, int Oversized, int Inherited, int InvalidUsage, int MissingTimestamp,
    int PendingTail, int Legacy, int Records, double Seconds, DateTimeOffset CheckedAt)
{
    public int EmptyFiles { get; init; }
    public string[] EmptyPaths { get; init; } = [];
    public ScanFailure[] Failures { get; init; } = [];
    public int MetadataSkipped { get; init; }
    public int NewFiles { get; init; }
    public int ChangedFiles => Updated - NewFiles;
    public int ProbeFiles { get; init; }
    public int IncrementalFiles { get; init; }
    public int FullFiles { get; init; }
    public long SourceBytesRead { get; init; }
    public double DiscoverySeconds { get; init; }
    public double ProbeSeconds { get; init; }
    public double ReadSeconds { get; init; }
    public double WriteSeconds { get; init; }
    public int PendingRealtime { get; init; }
    public int MatchedRealtime { get; init; }
    public int RetainedSourceRecords { get; init; }
    public int ContextConflicts { get; init; }
    public int UsageConflicts { get; init; }
    public int RevisedResponses { get; init; }
    public int UnallocatedBaselines { get; init; }
    public long UnallocatedInput { get; init; }
    public long UnallocatedOutput { get; init; }
}

public sealed record ProjectRule(string Directory, string Name);
public sealed record SubscriptionUpgrade(
    string UpgradeDate,
    string TargetName,
    decimal TargetMonthlyUsd,
    string ProrationMode = "FullTarget",
    decimal? CustomPaidUsd = null,
    bool ApplyToFollowingCycles = true,
    string? CycleStartTime = null,
    string? UpgradeTime = null);
public sealed record SubscriptionPlan(
    string Id,
    string Name,
    decimal CostUsd,
    string StartDate,
    int CycleMonths = 1,
    int? CycleDays = null,
    bool Recurring = true,
    string ToolScope = "Codex",
    SubscriptionUpgrade? Upgrade = null,
    string? EndDate = null,
    string? PaidCurrency = null,
    decimal? PaidAmount = null,
    decimal? FxPerUsd = null);
public sealed class HistorySettings
{
    public List<ProjectRule> Projects { get; set; } = [];
    public string? DailyTime { get; set; }
    public bool CompactNumbers { get; set; } = true;
    public bool DarkMode { get; set; }
    public bool UseReviewReference { get; set; }
    public bool TreatAllReviewFree { get; set; }
    // User-selected default for this tool; missing legacy settings must retain the preference.
    // Raw timestamps remain unchanged and an explicit opt-out is still respected.
    public bool UseHistoricalDateMerge { get; set; } = true;
    public bool LiveCaptureEnabled { get; set; }
    public int LiveCapturePort { get; set; } = 49675;
    public bool IncludeCodex { get; set; } = true;
    public bool IncludeAntigravity { get; set; } = true;
    public bool IncludeWorkBuddy { get; set; } = true;
    public bool IsToolIncluded(string? toolName) => toolName switch
    {
        "Antigravity" => IncludeAntigravity,
        "WorkBuddy" => IncludeWorkBuddy,
        "Codex" => IncludeCodex,
        _ => true
    };
    public bool IsEntryIncluded(UsageEntry entry) =>
        entry.IsAntigravity ? IncludeAntigravity
        : entry.IsWorkBuddy ? IncludeWorkBuddy
        : IncludeCodex;
    public bool SplitModelByEffort { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }
    public long LastUpdateCheckUtcMs { get; set; }
    public List<ModelPrice> Prices { get; set; } = [];
    public List<SubscriptionPlan> Subscriptions { get; set; } = [];
    public string? ActiveSubscriptionId { get; set; }
    public Dictionary<string, string> ActiveSubscriptionByScope { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HistorySettings Clone() => new()
    {
        Projects = [.. Projects],
        DailyTime = DailyTime,
        CompactNumbers = CompactNumbers,
        DarkMode = DarkMode,
        UseReviewReference = UseReviewReference,
        TreatAllReviewFree = TreatAllReviewFree,
        UseHistoricalDateMerge = UseHistoricalDateMerge,
        LiveCaptureEnabled = LiveCaptureEnabled,
        LiveCapturePort = LiveCapturePort,
        IncludeCodex = IncludeCodex,
        IncludeAntigravity = IncludeAntigravity,
        IncludeWorkBuddy = IncludeWorkBuddy,
        SplitModelByEffort = SplitModelByEffort,
        AutoCheckUpdates = AutoCheckUpdates,
        SkippedUpdateVersion = SkippedUpdateVersion,
        LastUpdateCheckUtcMs = LastUpdateCheckUtcMs,
        Prices = [.. Prices],
        Subscriptions = [.. Subscriptions],
        ActiveSubscriptionId = ActiveSubscriptionId,
        ActiveSubscriptionByScope = new Dictionary<string, string>(ActiveSubscriptionByScope ?? [], StringComparer.OrdinalIgnoreCase)
    };
    public static HistorySettings Load(string directory)
    {
        string path = Path.Combine(directory, "settings.json");
        try { return File.Exists(path) ? JsonSerializer.Deserialize<HistorySettings>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException) { return new(); }
    }
    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "settings.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, true);
    }
    public const string UncategorizedProjectName = "未分类任务";
    public const string UncategorizedProjectKey = "uncategorized:";
    private static readonly System.Text.RegularExpressions.Regex CodexDateDirectoryPattern = new(
        @"/Documents/Codex/\d{4}-\d{2}-\d{2}(/|$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool IsCodexDateDirectory(string? directory) =>
        !string.IsNullOrWhiteSpace(directory) && CodexDateDirectoryPattern.IsMatch(directory.Replace('\\', '/'));

    public static bool IsUncategorizedDirectory(string? directory) =>
        string.IsNullOrWhiteSpace(directory) || IsCodexDateDirectory(directory);

    public string ProjectName(string directory) => Projects.FirstOrDefault(p =>
        NormalizePath(p.Directory).Equals(NormalizePath(directory), StringComparison.OrdinalIgnoreCase))?.Name
        ?? (IsUncategorizedDirectory(directory) ? UncategorizedProjectName : Path.GetFileName(directory.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : directory);
    public string ProjectKey(string directory) => Projects.FirstOrDefault(p =>
        NormalizePath(p.Directory).Equals(NormalizePath(directory), StringComparison.OrdinalIgnoreCase)) is { } rule
        ? "group:" + rule.Name : IsUncategorizedDirectory(directory) ? UncategorizedProjectKey : NormalizePath(directory);
    public string ProjectOrigin(string directory) => Projects.Any(p => NormalizePath(p.Directory) == NormalizePath(directory)) ? "自定义分组"
        : string.IsNullOrWhiteSpace(directory) ? "未记录工作目录"
        : IsCodexDateDirectory(directory) ? "Codex 日期目录" : "会话工作目录";
    public static string NormalizePath(string path) => path.Replace("\\\\?\\", "", StringComparison.Ordinal).TrimEnd('\\', '/').ToUpperInvariant();

    internal ProjectLookup CreateProjectLookup() => new(this);

    // Per-query cache avoids re-normalizing paths and scanning rules on every record.
    internal sealed class ProjectLookup
    {
        private readonly Dictionary<string, string>? rulesByNormalized;
        private readonly Dictionary<string, (string Key, string Name)> cache = new(StringComparer.Ordinal);

        internal ProjectLookup(HistorySettings settings)
        {
            if (settings.Projects.Count > 0)
            {
                rulesByNormalized = new Dictionary<string, string>(settings.Projects.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var rule in settings.Projects)
                    rulesByNormalized.TryAdd(NormalizePath(rule.Directory), rule.Name);
            }
        }

        internal (string Key, string Name) Resolve(string directory)
        {
            if (cache.TryGetValue(directory, out var hit)) return hit;
            string normalized = NormalizePath(directory);
            string key, name;
            if (rulesByNormalized is not null && rulesByNormalized.TryGetValue(normalized, out string? ruleName))
            {
                key = "group:" + ruleName;
                name = ruleName;
            }
            else if (IsUncategorizedDirectory(directory))
            {
                key = UncategorizedProjectKey;
                name = UncategorizedProjectName;
            }
            else
            {
                key = normalized;
                name = Path.GetFileName(directory.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : directory;
            }
            var pair = (key, name);
            cache[directory] = pair;
            return pair;
        }

        internal string Key(string directory) => Resolve(directory).Key;
        internal string Name(string directory) => Resolve(directory).Name;
    }
}

internal struct TotalsAccumulator
{
    private int requests, unknown, cacheRequests;
    private decimal input, cached, output, reasoning, cacheEligibleInput;

    internal void Add(UsageEntry row)
    {
        requests++;
        input += row.Input ?? 0;
        output += row.Output ?? 0;
        reasoning += row.Reasoning ?? 0;
        if (row.Input is long validInput && row.Cached is long cache && cache >= 0 && cache <= validInput)
        {
            cached += cache;
            cacheEligibleInput += validInput;
            cacheRequests++;
        }
        if (row.Input is null || row.Output is null || row.UsageConflict) unknown++;
    }

    internal readonly UsageTotals Build() => requests == 0
        ? UsageTotals.Empty
        : new(requests, input, cached, output, reasoning, unknown)
        {
            CacheEligibleInput = cacheEligibleInput,
            CacheRequests = cacheRequests
        };
}

public sealed record UsageTotals(int Requests, decimal Input, decimal Cached, decimal Output, decimal Reasoning, int Unknown)
{
    public static readonly UsageTotals Empty = new(0, 0, 0, 0, 0, 0);
    public decimal Total => Input + Output;
    public decimal CacheEligibleInput { get; init; }
    public int CacheRequests { get; init; }
    public decimal? CachePercent => CacheEligibleInput > 0 ? 100 * Cached / CacheEligibleInput : null;
    public UsageTotals Plus(UsageTotals other) => new(Requests + other.Requests, Input + other.Input,
        Cached + other.Cached, Output + other.Output, Reasoning + other.Reasoning, Unknown + other.Unknown)
        { CacheEligibleInput = CacheEligibleInput + other.CacheEligibleInput, CacheRequests = CacheRequests + other.CacheRequests };
    public static UsageTotals Of(IEnumerable<UsageEntry> entries)
    {
        int requests = 0, unknown = 0, cacheRequests = 0; decimal input = 0, cached = 0, output = 0, reasoning = 0, cacheEligibleInput = 0;
        foreach (var row in entries)
        {
            requests++; input += row.Input ?? 0; output += row.Output ?? 0; reasoning += row.Reasoning ?? 0;
            if (row.Input is long validInput && row.Cached is long cache && cache >= 0 && cache <= validInput)
            { cached += cache; cacheEligibleInput += validInput; cacheRequests++; }
            if (row.Input is null || row.Output is null || row.UsageConflict) unknown++;
        }
        return new(requests, input, cached, output, reasoning, unknown) { CacheEligibleInput = cacheEligibleInput, CacheRequests = cacheRequests };
    }
}
