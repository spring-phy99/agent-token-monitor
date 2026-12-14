namespace CodexTokenMonitor.Core;

// Bounded reconciliation state; historical rows remain in SQLite, not in this cursor.
public sealed class MeasurementState
{
    public UsageOwnership Ownership { get; init; } = new();
    public Sample[] Recent { get; init; } = [];
    public int[] Paired { get; init; } = [];
    public bool HasOlderSamples { get; init; }
    public bool OlderUnmatchedLegacy { get; init; }
    public string? Model { get; init; }
    public string? Effort { get; init; }
    public string? TurnId { get; init; }
    public string? ActiveAccountingTurn { get; init; }
    public string? ProjectPath { get; init; }
    public UsageContext Context { get; init; } = UsageContext.Unknown;
    public string? ContextOwner { get; init; }
    public Usage? LegacyTotal { get; init; }
    public double? Boundary { get; init; }
    public double? ModelStart { get; init; }
    public double? LastUsage { get; init; }
    public double? ToolBoundary { get; init; }
    public string[] Pending { get; init; } = [];
    public string Stage { get; init; } = "idle";
    public double? LastEvent { get; init; }
    public int InvalidUsage { get; init; }
    public int MissingTimestamps { get; init; }
    public int LegacySamples { get; init; }
    public int RevisedResponses { get; init; }
    public int UnallocatedBaselines { get; init; }
    public long UnallocatedInput { get; init; }
    public long UnallocatedCached { get; init; }
    public long UnallocatedOutput { get; init; }
    public long UnallocatedReasoning { get; init; }
    public long ObservedInput { get; init; }
    public long ObservedCached { get; init; }
    public long ObservedOutput { get; init; }
    public long ObservedReasoning { get; init; }
}
