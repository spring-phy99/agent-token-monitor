using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;

internal static class DashboardBenchmark
{
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control c in parent.Controls) { yield return c; foreach (var nested in Descendants(c)) yield return nested; } }
    private static void Invoke(object instance, string name) => instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, null);
    public static void Run(string root, string output)
    {
        const int count = 50_000, sessions = 500, repeats = 5;
        var today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
        var rows = Enumerable.Range(0, count).Select(i =>
        {
            int thread = i % sessions;
            return new UsageEntry("request-" + i, "session-" + thread, thread == 0 ? null : "session-" + (thread - 1) / 4,
                thread == 0 ? "主会话" : "子智能体", new DateTimeOffset(today.AddDays(-29 + i / sessions % 30).AddHours(i % 24), TimeSpan.FromHours(8)).ToUnixTimeMilliseconds(),
                i % 10 == 0 ? "unpublished" : i % 3 == 0 ? "gpt-6-astra" : "gpt-6.1-sol", @"D:\project-" + thread % 31,
                1000 + i % 100, 500, 100, 20, "synthetic");
        }).ToArray();
        if (UsageTotals.Of(rows).Total != 57_475_000m) throw new InvalidOperationException("Independent fixture total differs");
        string area = Path.Combine(root, "artifacts/tests/dashboard-benchmark-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"); Directory.CreateDirectory(Path.Combine(home, "sessions"));
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        using var window = new UsageDashboard(home, Path.Combine(area, "data")) { Size = new Size(1920, 1080) };
        window.Show(); var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(15); }
        if (!window.LoadedHistory) throw new InvalidOperationException("Benchmark initialization timed out");
        typeof(UsageDashboard).GetField("all", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, rows);
        Invoke(window, "BindFilters");
        var controls = Descendants(window).ToArray();
        var range = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期"); range.SelectedItem = "全部历史";
        var step = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "时间粒度");
        var series = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "用量系列");
        var model = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "模型");
        var tokens = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token");
        var cost = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计API估算");
        var trend = controls.OfType<UsageTrend>().Single(); var metrics = controls.OfType<MetricsStrip>().Single();
        step.SelectedItem = "每小时"; tokens.Checked = cost.Checked = true;
        var stages = new List<object>();
        Measure("filter_model_roundtrip", () => { model.SelectedIndex = 1; model.SelectedIndex = 0; });
        Measure("toggle_token_roundtrip", () => { tokens.Checked = false; tokens.Checked = true; });
        Measure("toggle_cost_roundtrip", () => { cost.Checked = false; cost.Checked = true; });
        Measure("change_granularity_roundtrip", () => { step.SelectedItem = "每天"; step.SelectedItem = "每小时"; });
        Measure("focus_output_roundtrip", () => { series.SelectedIndex = 2; series.SelectedIndex = 0; });
        using var bitmap = new Bitmap(trend.Width, trend.Height);
        Measure("paint_hourly_chart", () => trend.DrawToBitmap(bitmap, trend.ClientRectangle));
        Measure("hover_200_positions", () => { for (int i = 0; i < 200; i++) GC.KeepAlive(trend.HoverText(i % trend.DisplayedBuckets)); });
        Measure("render_daily_ledger_only", () => Invoke(window, "RenderDaily"));
        Measure("query_daily_only", () => GC.KeepAlive(HistoryQuery.Daily(rows)));
        var state = new { metrics.Totals, Cost = ApiPricing.Estimate(rows, new()), CurveToken = trend.CumulativeTotals()[^1], CurveCost = trend.CumulativeCosts()[^1], Models = ModelOrder.Names(rows).ToArray() };
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state))));
        var report = new { scope = "Synthetic 50,000 requests / 500 sessions / 31 projects, actual WinForms control event and rendering paths; excludes real-log ingestion", count, sessions, repeats, warmups = 1, digest, stages };
        Save(output, report); Console.WriteLine(JsonSerializer.Serialize(report));
        window.Close(); Application.DoEvents();
        void Measure(string name, Action action)
        {
            action(); Application.DoEvents();
            var elapsed = new double[repeats]; var allocated = new long[repeats];
            for (int i = 0; i < repeats; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread(); long at = Stopwatch.GetTimestamp();
                action(); elapsed[i] = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
                allocated[i] = GC.GetAllocatedBytesForCurrentThread() - before; Application.DoEvents();
            }
            stages.Add(new { name, median_ms = elapsed.Order().ElementAt(repeats / 2), max_ms = elapsed.Max(), median_allocated_bytes = allocated.Order().ElementAt(repeats / 2) });
        }
    }
    public static void Audit(string home, string data, string output)
    {
        // Read-only connection and parser: no collect/store writes and no body output.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(data, "usage.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "select path,fingerprint from files";
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = command.ExecuteReader()) while (reader.Read()) known[reader.GetString(0)] = reader.GetString(1);
        var fingerprint = typeof(HistoryCollector).GetMethod("Fingerprint", BindingFlags.Static | BindingFlags.NonPublic)!;
        var canonical = typeof(HistoryCollector).GetMethod("Canonical", BindingFlags.Static | BindingFlags.NonPublic)!;
        int checkedFiles = 0, unchanged = 0, parsed = 0; var failures = new List<object>(); var emptyPaths = new List<string>();
        foreach (string path in HistoryCollector.Discover(home))
        {
            checkedFiles++;
            try
            {
                if (new FileInfo(path).Length == 0) { emptyPaths.Add(path); continue; }
                string key = (string)canonical.Invoke(null, [path])!;
                string mark = (string)fingerprint.Invoke(null, [path])!;
                if (known.GetValueOrDefault(key) == mark) { unchanged++; continue; }
                GC.KeepAlive(HistoryLogReader.Read(path)); parsed++;
            }
            catch (Exception error)
            {
                var ex = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
                failures.Add(new { path, bytes = new FileInfo(path).Length, kind = ex.GetType().Name, reason = ex.Message });
            }
        }
        var report = new { checkedFiles, unchanged, parsed, emptyPaths, failures, sourceLogsWritten = false, statisticsDatabaseWritten = false };
        Save(output, report); Console.WriteLine(JsonSerializer.Serialize(report));
    }
    private static void Save(string output, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    }
}
