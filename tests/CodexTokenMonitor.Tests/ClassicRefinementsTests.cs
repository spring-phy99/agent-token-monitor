using System.Diagnostics;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class ClassicRefinementsTests
{
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    internal static void Run(string root)
    {
        int checks = 0;
        void Check(bool yes, string reason) { checks++; if (!yes) throw new InvalidOperationException("Classic refinements: " + reason); }
        var cases = new PointF[][] {
            [new(0, 0), new(1, 2), new(2, 2), new(3, 2.01f), new(4, 100), new(8, 101)],
            [new(0, 100), new(1, 98), new(2, 98), new(3, 97.99f), new(4, 0), new(8, -1)],
            [new(0, 0), new(1, 2), new(1.1f, 8), new(3, -2), new(4, -2), new(8, 100)] };
        foreach (var samples in cases)
        {
            var bezier = new PointF[3 * samples.Length - 2]; var slopes = new float[samples.Length]; var tangents = new float[samples.Length];
            int count = SmoothCurve.Write(samples, bezier, slopes, tangents);
            Check(count == bezier.Length && Enumerable.Range(0, samples.Length).All(i => bezier[3 * i] == samples[i]), "Smoothing passes through every original data point");
            bool bounded = true, ordered = true, continuous = true;
            for (int i = 0; i < samples.Length - 1; i++)
            {
                double previous = samples[i].Y, sign = Math.Sign(samples[i + 1].Y - samples[i].Y);
                for (int step = 0; step <= 100; step++)
                {
                    double t = step / 100d, s = 1 - t;
                    double y = s * s * s * bezier[3 * i].Y + 3 * s * s * t * bezier[3 * i + 1].Y + 3 * s * t * t * bezier[3 * i + 2].Y + t * t * t * bezier[3 * i + 3].Y;
                    bounded &= y >= Math.Min(samples[i].Y, samples[i + 1].Y) - .0001 && y <= Math.Max(samples[i].Y, samples[i + 1].Y) + .0001;
                    ordered &= sign == 0 ? Math.Abs(y - previous) < .0001 : sign * (y - previous) >= -.0001;
                    previous = y;
                }
                if (i > 0)
                {
                    double left = (samples[i].Y - bezier[3 * i - 1].Y) / (samples[i].X - bezier[3 * i - 1].X);
                    double right = (bezier[3 * i + 1].Y - samples[i].Y) / (bezier[3 * i + 1].X - samples[i].X);
                    continuous &= Math.Abs(left - right) < .002;
                }
            }
            Check(bounded && ordered, "Flat regions remain flat, cumulative values never reverse, and local extrema do not overshoot");
            Check(continuous, "Adjacent cubic segments share a continuous tangent");
        }
        var dense = Enumerable.Range(0, 1000).Select(i => new PointF(i, i / 4)).ToArray();
        var output = new PointF[3 * dense.Length - 2]; var scratchA = new float[dense.Length]; var scratchB = new float[dense.Length];
        for (int i = 0; i < 100; i++) SmoothCurve.Write(dense, output, scratchA, scratchB);
        long allocated = GC.GetAllocatedBytesForCurrentThread(); var elapsed = Stopwatch.StartNew();
        for (int i = 0; i < 300; i++) SmoothCurve.Write(dense, output, scratchA, scratchB);
        elapsed.Stop(); long geometryBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(geometryBytes <= 128, "Dense curve geometry reuses buffers instead of allocating per segment/frame");
        var complete = UsageTotals.Of([new("one", "one", null, "主会话", 0, "gpt-6.1-sol", "demo", 100, 80, 10, 1, "synthetic")]);
        Check(Presentation.CacheTip(complete) == "", "Complete cache coverage does not duplicate the visible percentage in a tooltip");
        var incomplete = complete.Plus(UsageTotals.Of([new("missing", "two", null, "主会话", 0, "gpt-6.1-sol", "demo", 100, null, 10, 1, "synthetic")]));
        Check(!Presentation.CacheTip(incomplete).Contains('\n') && Presentation.CacheTip(incomplete).Contains("1/2"), "Partial cache coverage keeps only one useful line");

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        string data = Path.Combine(root, "artifacts/tests/classic-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(data, "home"); Directory.CreateDirectory(Path.Combine(home, "sessions"));
        try
        {
            // A remembered workspace preference must not revive the removed WebView2 design.
            File.WriteAllText(Path.Combine(data, "ui-style.json"), "{\"style\":\"workspace\"}");
            using (var window = new UsageDashboard(home, data))
            {
                window.Show(); var timer = Stopwatch.StartNew();
                while (!window.LoadedHistory && timer.ElapsedMilliseconds < 10_000) { Application.DoEvents(); Thread.Sleep(5); }
                var controls = Descendants(window).ToArray();
                Check(window.LoadedHistory && controls.OfType<HomeOverviewSurface>().Any(h => h.Visible),
                    "Normal launch displays the native home overview even when legacy ui-style.json requests workspace");
                var range = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "主页时间范围");
                Check(range.Items.Cast<string>().SequenceEqual(["今天", "近 7 天", "全部历史", "近 30 天", "自定义"]),
                    "Without an active subscription the home range selector offers all history in the cycle slot");
                window.OpenDailyDetails(); Application.DoEvents();
                Check(controls.OfType<TabControl>().Any(t => t.Visible) && controls.OfType<MetricsStrip>().Any(m => m.Visible),
                    "Opening daily details exposes the native TabControl and MetricsStrip");
                Check(!controls.Any(c => c.GetType().FullName?.Contains("WebView", StringComparison.OrdinalIgnoreCase) == true
                    || c.GetType().Name.Contains("Workspace", StringComparison.OrdinalIgnoreCase)),
                    "No WebView2 or Workspace control is instantiated");
                Check(!controls.OfType<Button>().Any(b => b.AccessibleName == "切换面板风格：工作台" || b.Text == "新版工作台"), "The removed workspace entry is absent");
                window.Close(); Application.DoEvents();
            }
            var rows = new long[] { 100, 0, 0, 2, 3, 200, 4, 0, 150, 10 }.Select((amount, i) =>
                new UsageEntry("r" + i, "main", null, "主会话", DateTimeOffset.Parse("2026-10-01T12:00:00+08:00").AddDays(i).ToUnixTimeMilliseconds(),
                    "gpt-6.1-sol", "demo", amount * 1000, amount * 900, amount * 100, 0, "synthetic")).ToArray();
            using (var chart = new UsageTrend { Size = new Size(1300, 320), Professional = true, BucketHours = 0, Cumulative = true, CumulativeCost = true })
            {
                chart.SetDays(HistoryQuery.Daily(rows), rows);
                Check(chart.CumulativeTotals()[^1] == UsageTotals.Of(rows).Total && chart.CumulativeCosts()[^1] == ApiPricing.Estimate(rows, new()), "Curved presentation leaves token and cost endpoints unchanged");
                using var image = new Bitmap(chart.Width, chart.Height); chart.DrawToBitmap(image, chart.ClientRectangle);
                image.Save(Path.Combine(data, "smooth-curves.png"));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(data)) { try { Directory.Delete(data, true); } catch { } }
        }
        Console.WriteLine($"PASS: {checks} classic refinement assertions (shape-preserving curves, allocation bounds, concise tips and legacy ui-style isolation).");
    }
}
