using System.Globalization;

namespace CodexTokenMonitor.Core;

// Shared by history and live readers. A copied parent header never takes ownership.
public sealed record UsageOwnership
{
    public string? Owner { get; set; }
    public string? Parent { get; set; }
    public string? Fork { get; set; }
    public double? Created { get; set; }
    public string? ActiveTurn { get; set; }
    public bool InheritedTurn { get; set; }
    public string Agent { get; set; } = "主会话";
    public int Inherited { get; set; }

    public bool Accept(LogEvent e)
    {
        if (e.Kind == "session_meta")
        {
            if (Owner is not null) return e.Id == Owner;
            Owner = e.Id; Parent = e.ParentId; Fork = e.ForkedFrom; Created = e.CreatedAt ?? e.At;
            Agent = e.Context.AgentKind.Length > 0 && e.Context.AgentKind != "thread_spawn" ? "自动审查"
                : Parent is not null || e.Context.AgentKind == "thread_spawn" ? "子智能体" : "主会话";
            return true;
        }
        bool forked = Parent is not null || Fork is not null;
        if (e.Kind == "event_msg" && e.Type is "task_started" or "turn_started")
        {
            ActiveTurn = e.TurnId;
            InheritedTurn = forked && Created.HasValue &&
                (e.OriginalTaskStart.HasValue && e.OriginalTaskStart + 1000 <= Created || Predates(e.TurnId, Created.Value));
        }
        else if (e.Kind == "turn_context" && e.TurnId is string turn && turn != ActiveTurn)
        { ActiveTurn = turn; InheritedTurn = forked && Created.HasValue && Predates(turn, Created.Value); }
        bool foreign = Owner is not null && e.Kind == "token_usage_record" && e.ThreadId is string id && id != Owner;
        if (!foreign && !IsInheritedUsage(e)) return true;
        if (e.Kind == "token_usage_record" || e.Type == "token_count") Inherited++;
        return e.Kind == "turn_context"; // Configuration can be inherited; usage cannot.
    }
    internal bool IsInheritedUsage(LogEvent e) => (Parent is not null || Fork is not null)
        && (InheritedTurn || Created.HasValue && e.At < Created)
        && !(e.Kind == "token_usage_record" && e.ThreadId == Owner);

    private static bool Predates(string? turn, double created) => Guid.TryParse(turn, out var id) && id.Version == 7
        && long.TryParse(id.ToString("N")[..12], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long at) && at < created;
}
