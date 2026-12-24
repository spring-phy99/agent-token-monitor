using System.Globalization;
using CodexTokenMonitor.Core;

namespace CodexTokenMonitor;

internal static class SessionLabels
{
    public static Dictionary<string, string> Create(IEnumerable<SessionInfo> sessions)
    {
        var items = sessions.Select(s => (Session: s, Label: Label(s))).ToArray();
        var repeated = items.GroupBy(i => i.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return items.ToDictionary(i => i.Session.Id, i => i.Label + (repeated.Contains(i.Label) ? " · " + i.Session.Id[^Math.Min(6, i.Session.Id.Length)..] : ""));
    }
    private static string Label(SessionInfo session)
    {
        string title = string.Join(' ', session.Title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrEmpty(title) || title.Equals(session.Id, StringComparison.OrdinalIgnoreCase) || Guid.TryParse(title, out _)) title = "未命名会话";
        var elements = new StringInfo(title);
        if (elements.LengthInTextElements > 12) title = elements.SubstringByTextElements(0, 12) + "…";
        var at = new DateTimeOffset(session.Updated).ToOffset(TimeSpan.FromHours(8));
        string time = at.Date == DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date ? at.ToString("HH:mm") : at.ToString("MM-dd HH:mm");
        string prefix = session.Tool == "Antigravity" ? "[AG] " : session.Tool == "WorkBuddy" ? "[WB] " : "";
        return prefix + title + " · " + time;
    }
}
