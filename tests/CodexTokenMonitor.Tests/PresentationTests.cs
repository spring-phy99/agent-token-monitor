using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class PresentationTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool test, string why) { checks++; if (!test) throw new InvalidOperationException("Presentation: " + why); }
        var names = new[] { "未知模型", "gpt-5.6-sol", "gpt-6-sol", "gpt-6.2-sol", "codex-auto-review", "gpt-6.10-sol", "gpt-5.4" };
        UsageEntry Entry(string name, int i) => new(name, "thread", null, "主会话", DateTimeOffset.Parse("2026-10-20T00:00:00+08:00").AddHours(i).ToUnixTimeMilliseconds(), name, @"D:\demo", 1000, 800, 100, 20, "逐请求记录");
        var entries = names.Select(Entry).ToArray();
        Check(ModelOrder.Names(entries).SequenceEqual(new[] { "gpt-6.10-sol", "gpt-6.2-sol", "gpt-6-sol", "gpt-5.6-sol", "gpt-5.4", "codex-auto-review", "未知模型" }), "Numeric version order handles 6.10 versus 6.2, with non-model identities last");
        var latestModels = new[] { "gemini-4-hydrogen", "gemini-helium", "gpt-6.2-astra", "gemini-4-neon", "gpt-6.3-astra", "gemini-4-carbon" }.Select(Entry).ToArray();
        Check(ModelOrder.Names(latestModels).SequenceEqual(new[] { "gpt-6.3-astra", "gpt-6.2-astra", "gemini-4-carbon", "gemini-4-neon", "gemini-helium", "gemini-4-hydrogen" }),
            "GPT-6.3 Astra leads GPT-6.2, and Gemini 4 variants order Carbon, Neon, Helium, Hydrogen");
        const string astra = "gpt-6.2-astra", sol = "gpt-6.2-sol";
        (string Model, string Effort)[] history = [
            (sol, "high"), (astra, "max"), (sol, "xhigh"), (astra, "high"), (sol, "ultra"),
            (astra, "ultra"), (astra, "medium"), (astra, "xhigh"), (astra, "low"), (astra, "none"),
            (astra, "minimal"), ("gpt-6.10-sol", "low"), (sol, "future-tier"), (sol, ""), (sol, "high")
        ];
        var tierEntries = history.Select((item, i) =>
            Entry(item.Model, i) with { Id = $"tier-{i}", Effort = item.Effort, Input = 1000 + i }).ToArray();
        var collapsed = new[] { "gpt-6.10-sol", astra, sol };
        Check(ModelOrder.Names(tierEntries).SequenceEqual(collapsed),
            "A newer numeric version leads, then Astra precedes Sol even when Sol was used more recently");
        var splitSettings = new HistorySettings { SplitModelByEffort = true };
        var projection = DashboardQuery.Build(tierEntries, new(), splitSettings, new Dictionary<string, string>(),
            CancellationToken.None, includeSessions: false);
        string[] orderedRows = projection.Models.Select(m => m.Name).ToArray();
        string[] expectedKnown = [
            "gpt-6.10-sol (low)", $"{astra} (ultra)", $"{astra} (max)", $"{astra} (xhigh)", $"{astra} (high)",
            $"{astra} (medium)", $"{astra} (low)", $"{astra} (minimal)", $"{astra} (none)",
            $"{sol} (ultra)", $"{sol} (xhigh)", $"{sol} (high)"
        ];
        Check(orderedRows.Take(expectedKnown.Length).SequenceEqual(expectedKnown)
            && orderedRows.Skip(expectedKnown.Length).ToHashSet().SetEquals([sol, $"{sol} (future-tier)"]),
            "Table rows place all Astra tiers before Sol and retain unreported and unfamiliar Sol efforts in the Sol group");
        using (var tierChart = new UsageTrend { BucketHours = 0 })
        {
            tierChart.SetDays(projection.Days, tierEntries, splitSettings, ModelChartStyle.Stacked);
            Check(tierChart.AlignedModels.Select(s => s.Name).SequenceEqual(orderedRows),
                "Effort-split chart series and table use the same group and tier order");
            var expectedTotals = tierEntries.GroupBy(e => e.ModelWithEffort).ToDictionary(g => g.Key, g => g.Sum(e => e.Total));
            Check(orderedRows.Length == expectedTotals.Count && projection.Models.All(m => m.Totals.Total == expectedTotals[m.Name])
                && tierChart.AlignedModels.All(s => s.Buckets.Sum(bucket => bucket.Total) == expectedTotals[s.Name]),
                "Grouping preserves each tier's total in both the table and chart");
        }
        var cost = new CostSummary(123.456789m, 100, 2, 30000) { ReferencePriced = 8, ReferenceUsd = 1.23456789m };
        string tip = Presentation.CostTip(cost);
        Check(tip.Split('\n').Length == 3 && tip.Contains("$123.46") && !tip.Contains("123.456789"), "Cost hover uses three brief lines and currency precision");
        Check(tip.Contains("未计价 2") && tip.Contains("参考估算 8") && tip.Contains("非账单"), "Short hover retains coverage and estimate boundary");
        Check(cost.Description.Contains("实际后端模型未知"), "Detailed pricing explanation is retained outside the hover");
        string longTip = Presentation.ShortTip(string.Join('\n', Enumerable.Repeat(new string('字', 80), 8)));
        Check(longTip.Split('\n').Length == 3 && longTip.Split('\n').All(l => l.Length <= 49), "Long user content cannot create an unbounded popup");
        string emoji = Presentation.ShortTip("A😀B", 1, 2);
        Check(emoji == "A😀…", "Tooltip truncation keeps Unicode text elements intact");
        var chartEntries = Enumerable.Range(0, 7).Select(i => Entry("gpt-6-sol", i) with
        { Id = "bar-" + i, At = DateTimeOffset.Parse("2026-10-17T12:00:00+08:00").AddDays(i).ToUnixTimeMilliseconds() }).ToArray();
        var days = HistoryQuery.Daily(chartEntries, "2026-10-17", "2026-10-23");
        using var chart = new UsageTrend { Size = new Size(1100, 280), BucketHours = 0 };
        chart.SetDays(days, chartEntries);
        var before = chart.ScaleMaxima(); chart.Cumulative = true; var after = chart.ScaleMaxima();
        Check(before.Distribution == after.Distribution && after.Cumulative > after.Distribution, "Overlay retains the distribution scale and a distinct cumulative scale");
        Check(chart.CumulativeTotals()[^1] == 7700 && chart.HoverText(6).Contains("范围内累计"), "Overlay reports exact scoped cumulative total");
        Check(chart.HoverText(6).Split('\n').Length == 3, "Combined chart hover remains three lines");
        using var bitmap = new Bitmap(chart.Width, chart.Height); chart.DrawToBitmap(bitmap, chart.ClientRectangle);
        int blue = 0, green = 0, rightAxisGreen = 0;
        for (int x = 90; x < bitmap.Width; x++) for (int y = 65; y < bitmap.Height - 35; y++)
        {
            var c = bitmap.GetPixel(x, y);
            if (c.R < 15 && c.G is > 80 and < 125 && c.B > 170) blue++;
            if (c.R < 60 && c.G > 80 && c.G > c.B && c.G > c.R + 30) { green++; if (x > bitmap.Width - 100) rightAxisGreen++; }
        }
        Check(blue > 1000 && green > 100, "Real overlay rendering retains blue distribution bars and adds a green curve");
        Check(rightAxisGreen > 10, "Cumulative axis has visible green tick labels at the right");
        using var metrics = new MetricsStrip { Totals = UsageTotals.Of([Entry("gpt-6-sol", 0) with { Input = 8_718_517_498, Cached = 8_289_348_608, Output = 33_065_641, Reasoning = 11_292_253 }]) };
        foreach (int width in new[] { 800, 1100, 1720 })
        {
            metrics.Size = new Size(width, width < 1180 ? 126 : 90);
            using var rendered = new Bitmap(metrics.Width, metrics.Height);
            metrics.SetPresentation(true, cost); metrics.DrawToBitmap(rendered, metrics.ClientRectangle);
            float compactSize = metrics.RenderedValuePointSize;
            metrics.SetPresentation(false, cost); metrics.DrawToBitmap(rendered, metrics.ClientRectangle);
            Check(compactSize == metrics.RenderedValuePointSize && compactSize >= 11, $"Exact-number toggle retains the same readable number size at width {width}");
        }
        Console.WriteLine($"PASS: {checks} presentation assertions (model order, concise tips, retained bars, dual scales and actual rendering).");
    }
}
