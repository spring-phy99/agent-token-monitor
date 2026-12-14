using System.Diagnostics;
using System.Reflection;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class DashboardOptimizationTests
{
    private static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;
    private static void Call(object o, string name) => o.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(o, null);
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    internal static void Run(string root)
    {
        string directory = Path.Combine(root, "artifacts", "tests", "dashboard-query-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); string home = Path.Combine(directory, "empty-home"); Directory.CreateDirectory(home);
        using var dispatcher = new Form { ShowInTaskbar = false, Opacity = 0, Size = new(1, 1) };
        Exception? failure = null;
        dispatcher.Shown += async (_, _) =>
        {
            try
            {
                using var window = new UsageDashboard(home, directory); window.Show();
                for (int i = 0; i < 500 && !window.LoadedHistory; i++) await Task.Delay(10);
                Check(window.LoadedHistory, "Empty isolated dashboard finishes loading");
                var records = Enumerable.Range(0, 36_000).Select(i => new UsageEntry(i.ToString(), "thread" + i % 150, null,
                    "主会话", new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.FromHours(8)).AddDays(i / 200).ToUnixTimeMilliseconds(),
                    i == 39 ? "rare-model" : "gpt-6.1-sol", "D:/synthetic/project" + i % 40, 1000 + i, 500, 100, 20, "synthetic")).ToArray();
                window.GetType().GetField("all", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, records);
                Call(window, "BindFilters"); Field<ComboBox>(window, "range").SelectedItem = "全部历史";
                await window.PendingPresentation.WaitAsync(TimeSpan.FromSeconds(10));
                Check(!Field<CheckBox>(window, "foldIdle").Checked, "Selected range is expanded by default");
                var search = Field<TextBox>(window, "search");
                var watch = Stopwatch.StartNew(); search.Text = "project1"; double inputMs = watch.Elapsed.TotalMilliseconds;
                await Task.Delay(55); // allow the earlier query to begin before replacing it
                search.Text = "project2"; search.Text = "project39";
                await window.PendingPresentation.WaitAsync(TimeSpan.FromSeconds(10));
                await window.PendingTrend.WaitAsync(TimeSpan.FromSeconds(10));
                var selected = Field<UsageEntry[]>(window, "selected");
                var expected = records.Where(e => e.Project == "D:/synthetic/project39").ToArray();
                Check(selected.Length == 900 && selected.All(e => e.Project == "D:/synthetic/project39"), "Only latest query commits");
                Check(Field<MetricsStrip>(window, "metrics").Totals.Input == expected.Sum(e => (decimal)e.Input!.Value), "Latest summary conserves independent input sum");
                var chart = Field<UsageTrend>(window, "trend");
                Check(chart.TotalBuckets == 180, "All 180 selected dates remain accessible");
                var exactCumulative = chart.CumulativeTotals().ToArray();
                chart.Cumulative = true; chart.CumulativeCost = true; await Task.Delay(40);
                Check(chart.CumulativeTotals().SequenceEqual(exactCumulative), "Scene motion does not interpolate cumulative accounting values");
                Check(chart.CumulativeTotals().Last() == expected.Sum(e => e.Total), "Cumulative end equals source sum");
                var summary = Field<object>(window, "subscriptionSummary");
                Field<TabControl>(window, "tabs").SelectedIndex = 2;
                await window.PendingTrend;
                Check(chart.AlignedModels.Length == 2, "Unfiltered model chart includes the rare model");
                Call(window, "SetRange");
                Field<CheckBox>(window, "onlyMajorModels").Checked = true;
                await window.PendingPresentation.WaitAsync(TimeSpan.FromSeconds(10));
                await window.PendingTrend.WaitAsync(TimeSpan.FromSeconds(10));
                Check(chart.AlignedModels.Length == 1 && chart.AlignedModels[0].Name == "gpt-6.1-sol"
                    && chart.CumulativeTotals().Last() == expected.Where(e => e.Model != "rare-model").Sum(e => e.Total),
                    "A model selection made while the main query is pending wins over the unfiltered prebuilt chart");
                Check(ReferenceEquals(summary, Field<object>(window, "subscriptionSummary")),
                    "Project and chart filtering reuse the existing billing-cycle evaluation");
                var pending = new[] { new RealtimeObservation(records[0], "missing response identity") };
                using (var dialog = new PendingObservationsDialog(pending))
                {
                    dialog.Show(window); await Task.Delay(30);
                    var grid = dialog.Controls.OfType<DataGridView>().Single();
                    Check(grid.RowCount == 1 && Equals(grid.Rows[0].Cells[6].Value, pending[0].Reason), "Pending observations expose reason without joining totals");
                    dialog.Close();
                }
                search.Text = "project3"; var abandoned = window.PendingPresentation; window.Close(); await abandoned;
                Check(window.IsDisposed, "Closing cancels pending work without reopening UI");
                Console.WriteLine($"Search input callback {inputMs:F2} ms on {records.Length:N0} synthetic requests");
            }
            catch (Exception ex) { failure = ex; }
            finally { dispatcher.Close(); }
        };
        try { Application.Run(dispatcher); }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        if (failure is not null) throw failure;
        Console.WriteLine("PASS: async latest-query UI, full range, cumulative endpoints, pending observations, close cancellation.");
    }
}
