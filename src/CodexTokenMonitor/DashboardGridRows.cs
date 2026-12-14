using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

// Build detached rows and attach once: per-row insertion triggers repeated fill-column layout.
internal sealed class DashboardGridRows : IDisposable
{
    private readonly DataGridView grid;
    private readonly List<DataGridViewRow> rows = [];
    private readonly string? selectedKey;
    private readonly int firstVisible;
    internal DashboardGridRows(DataGridView grid)
    {
        this.grid = grid; selectedKey = Key(grid.CurrentRow?.Tag);
        firstVisible = grid.FirstDisplayedScrollingRowIndex;
        grid.SuspendLayout();
    }
    private static string? Key(object? tag) => tag switch { string key => key, SessionUsage s => s.Id, DailyRow d => d.Key, _ => null };
    internal int Add(params object[] values)
    {
        var row = new DataGridViewRow(); row.CreateCells(grid, values); rows.Add(row); return rows.Count - 1;
    }
    internal DataGridViewRow this[int index] => rows[index];
    public void Dispose()
    {
        try
        {
            grid.Rows.Clear();
            if (rows.Count == 0) return;
            grid.Rows.AddRange(rows.ToArray());
            int index = selectedKey is null ? -1 : rows.FindIndex(r => Key(r.Tag) == selectedKey);
            if (index >= 0) grid.CurrentCell = grid.Rows[index].Cells[0];
            if (firstVisible >= 0) grid.FirstDisplayedScrollingRowIndex = Math.Min(firstVisible, rows.Count - 1);
        }
        finally { grid.ResumeLayout(); }
    }
}
