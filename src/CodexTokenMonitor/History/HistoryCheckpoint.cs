using CodexTokenMonitor.Core;

namespace CodexTokenMonitor.History;

// Only the accounting projection survives between scans: never transcript/tool bodies.
public sealed record AccountingEvent(LogEvent Event, string? Parent = null, string? Fork = null,
    string? Agent = null, double? Created = null, double? TaskStart = null)
{
    internal string? CreditScope { get; init; }
    internal string? CreditBalance { get; init; }
    internal QuotaObservation[] QuotaObservations { get; init; } = [];
}

public sealed record HistoryCheckpoint(string Version, long Length, long Offset, long CreationTicks,
    long WriteTicks, int HeadLength, string HeadHash, int AnchorLength, string AnchorHash,
    AccountingEvent[] Events, int Malformed, int Oversized)
{
    public MeasurementState? State { get; init; }
    public string? CreditScope { get; init; }
}

public sealed record HistoryReadResult(ParsedHistory Parsed, HistoryCheckpoint? Checkpoint, long BytesRead, bool Incremental)
{
    public bool IsDelta { get; init; }
    public string[] RemovedIds { get; init; } = [];
}
