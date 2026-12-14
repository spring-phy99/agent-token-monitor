namespace CodexTokenMonitor.History;

public sealed record RealtimeUsage(string Id, string ThreadId, long At, string Model,
    long Input, long? Cached, long Output, long? Reasoning, string AuthMode, string Project = "")
{
    public string? ResponseId { get; init; }
    public long? CacheWriteInput { get; init; }
    internal string? LegacyId { get; init; }
}

public sealed record RealtimeObservation(UsageEntry Entry, string Reason);
public sealed record SourceReconciliation(int Included, int Matched, int Pending, decimal PendingInput, decimal PendingOutput);

public sealed record LiveCaptureStatus(bool Running, long? LastBatchAt = null, long? LastUsageAt = null,
    long Received = 0, long Inserted = 0, long Ignored = 0, string? Error = null);
