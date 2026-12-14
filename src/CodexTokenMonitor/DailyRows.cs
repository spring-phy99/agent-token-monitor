using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed record DailyRow(DailyUsage? Usage, string First, string Last, int Count, bool Expanded = false)
{
    public bool Gap => Usage is null;
    public string Key => First + "/" + Last;
    public string Label => Gap ? $"{(Expanded ? "收起" : "展开")} {Count} 天空档" : Usage!.Day;
}

internal static class DailyRows
{
    // Generic gap folding is presentation only, applied after statistical-date consolidation.
    public static DailyRow[] Build(DailyUsage[] days, bool fold, IReadOnlySet<string> expanded)
    {
        var rows = new List<DailyRow>();
        for (int i = days.Length - 1; i >= 0;)
        {
            int end = i;
            if (fold && days[i].Totals.Requests == 0)
            {
                while (i >= 0 && days[i].Totals.Requests == 0) i--;
                int count = end - i;
                if (count >= 3)
                {
                    string first = days[i + 1].Day, last = days[end].Day;
                    bool open = expanded.Contains(first + "/" + last);
                    rows.Add(new(null, first, last, count, open));
                    if (open) for (int n = end; n > i; n--) rows.Add(new(days[n], days[n].Day, days[n].Day, 1));
                }
                else for (int n = end; n > i; n--) rows.Add(new(days[n], days[n].Day, days[n].Day, 1));
            }
            else { rows.Add(new(days[i], days[i].Day, days[i].Day, 1)); i--; }
        }
        return rows.ToArray();
    }
}
