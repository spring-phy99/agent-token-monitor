using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class ModelChartTests
{
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control c in parent.Controls) { yield return c; foreach (var nested in Descendants(c)) yield return nested; } }
    private static void PumpUntil(Func<bool> ready)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        while (!ready() && DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(15); }
        if (!ready()) throw new InvalidOperationException("Model chart UI timed out");
    }
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Model charts: " + why); }
        const string a = "gpt-6.1-sol", b = "gpt-6-astra";
        const string newSol = "gpt-6.2-sol", future = "gpt-6.9-sol", next = "gpt-6.9-astra";
        ModelPalette.Register([future]);
        var futureLight = ModelPalette.For(future);
        ModelPalette.Register([next, future.ToUpperInvariant()]);
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                DashboardStyle.IsDark = dark;
                var sol = ModelPalette.For(newSol);
                var astra = ModelPalette.For(b);
                Check(astra.G - sol.G >= 50 && sol.B > astra.B, "6.2 Sol crimson is visibly separated from 6 Astra copper in both themes");
                string[] names = [a, b, newSol, "gpt-6.3-astra", "gpt-6.2-astra", "gpt-6.1-terra", "gemini-4-carbon", "gemini-4-neon", "gemini-helium", future, next];
                Check(names.Select(name => ModelPalette.For(name).ToArgb()).Distinct().Count() == names.Length,
                    "New model colors stay distinct from reserved and previously assigned colors in both themes");
                double Luminance(Color color)
                {
                    static double Linear(byte channel) => channel <= 10 ? channel / 3294.6 : Math.Pow((channel / 255d + .055) / 1.055, 2.4);
                    return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
                }
                double[] backdrops = [Luminance(DashboardStyle.Canvas) + .05, Luminance(DashboardStyle.Surface) + .05];
                foreach (string model in new[] { a, newSol, "gpt-6.3-astra", "gpt-5.6-sol", "gpt-6-sol", "gemini-4-carbon", "gemini-4-neon", "gemini-helium", future })
                {
                    var tiers = new[] { "ultra", "max", "xhigh", "high", "medium", "low", "minimal", "none" }
                        .Select(tier => ModelPalette.For($"{model} ({tier})")).ToArray();
                    Check(tiers.Distinct().Count() == tiers.Length && tiers.All(c =>
                    {
                        double luminance = Luminance(c) + .05;
                        return backdrops.All(backdrop => (dark ? luminance / backdrop : backdrop / luminance) >= 3);
                    }), $"All tiers stay distinct and meet 3:1 graphical contrast for {model} (dark={dark})");
                }
            }
        }
        finally { DashboardStyle.IsDark = false; }
        Check(ModelPalette.For(future.ToUpperInvariant()) == futureLight, "Adding a model and changing themes keeps previous assignments");
        UsageEntry Entry(string id, string day, string model, long input, long output) => new(id, model, null, "主会话",
            DateTimeOffset.Parse(day + "T01:10:00+08:00").ToUnixTimeMilliseconds(), model, @"D:\demo", input, input / 2, output, 1, "逐请求记录");
        UsageEntry[] entries = [Entry("a1", "2026-10-24", a, 63, 7), Entry("b1", "2026-10-24", b, 27, 3),
            Entry("a2", "2026-10-25", a, 126, 14), Entry("b2", "2026-10-25", b, 54, 6), Entry("a3", "2026-10-26", a, 45, 5)];
        var settings = new HistorySettings(); var days = HistoryQuery.Daily(entries, "2026-10-24", "2026-10-26", settings);
        var bins = UsageTimeline.Build(days, entries, 0, settings, true);
        Check(bins.Length == 3 && bins[0].Models[a].Total == 70 && bins[0].Models[b].Total == 30 && bins[0].Totals.Total == 100, "The requested 70 + 30 example is one absolute 100-token bucket");
        Check(bins.All(bin => bin.Models.Values.Sum(t => t.Total) == bin.Totals.Total), "Every daily stack sums to its original bucket total");
        foreach (int hours in new[] { 1, 3, 6, 12 })
        {
            var hourly = UsageTimeline.Build(days, entries, hours, settings, true);
            Check(hourly.Length == 72 / hours && hourly.All(bin => bin.Models.Values.Sum(t => t.Total) == bin.Totals.Total)
                && hourly.Sum(bin => bin.Totals.Total) == 350, "Shared " + hours + " hour boundaries conserve all model usage");
        }
        var moved = UsageTimeline.Build(HistoryQuery.Daily([entries[0] with { At = DateTimeOffset.Parse("2025-11-03T01:10:00+08:00").ToUnixTimeMilliseconds() }, entries[1] with { At = DateTimeOffset.Parse("2026-04-19T01:10:00+08:00").ToUnixTimeMilliseconds() }]),
            [entries[0] with { At = DateTimeOffset.Parse("2025-11-03T01:10:00+08:00").ToUnixTimeMilliseconds() }, entries[1] with { At = DateTimeOffset.Parse("2026-04-19T01:10:00+08:00").ToUnixTimeMilliseconds() }], 1, settings, true);
        Check(moved.Length == 24 && moved[1].Totals.Total == 100 && moved[1].Models[a].Total == 70 && moved[1].Models[b].Total == 30, "The permanent historical merge applies identically to each model's hourly series");
        Check(UsageTimeline.ResolveHours(1, -1) == 1 && UsageTimeline.ResolveHours(2, -1) == 3 && UsageTimeline.ResolveHours(7, -1) == 3 && UsageTimeline.ResolveHours(8, -1) == 0, "Automatic granularity has explicit 1 / 2-7 / 8+ day boundaries");

        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        DashboardGroup[] example =
        [
            new("main", "main", [], new(1, 197, 0, 0, 0, 0), CostSummary.Empty),
            new("edge", "edge", [], new(1, 2, 0, 0, 0, 0), CostSummary.Empty),
            new("minor", "minor", [], new(1, 1, 0, 0, 0, 0), CostSummary.Empty)
        ];
        // 2 / 200 is exactly 1%. Checking these same rows manually does not turn on a dynamic rule.
        using (var dialog = new ChartModelsDialog([example[1], example[0], example[2]], 200, new(StringComparer.Ordinal) { "main", "edge" }, onlyMajor: false))
        {
            dialog.Show();
            var picker = Descendants(dialog).OfType<DataGridView>().Single();
            Check(picker.Rows.Cast<DataGridViewRow>().Select(row => row.Cells[1].Value?.ToString())
                .SequenceEqual(new[] { "edge", "main", "minor" }),
                "The chart picker retains the table's model order even when a later row accounts for more tokens");
            dialog.AcceptButton!.PerformClick();
            Check(!dialog.OnlyMajorSelected && dialog.SelectedModels!.SetEquals(["main", "edge"]),
                "An explicit selection that matches the threshold remains explicit");
        }
        using (var dialog = new ChartModelsDialog(example, 200, null, onlyMajor: false))
        {
            dialog.Show();
            Descendants(dialog).OfType<Button>().Single(b => b.Text == "仅选 ≥1%").PerformClick();
            var rows = Descendants(dialog).OfType<DataGridView>().Single().Rows;
            Check(rows[1].Cells[0].Value is true && rows[2].Cells[0].Value is false,
                "The threshold includes exactly 1% and omits smaller shares");
            dialog.AcceptButton!.PerformClick();
            Check(dialog.OnlyMajorSelected && dialog.SelectedModels is null, "The threshold command remains dynamic");
        }
        using var ui = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(ui);
        Control.CheckForIllegalCrossThreadCalls = true;
        string captures = Path.Combine(root, "artifacts/verification/v0.6.6"); Directory.CreateDirectory(captures);
        using (var chart = new UsageTrend { Size = new Size(1250, 310), BucketHours = 0 })
        {
            chart.SetDays(days, entries, settings, ModelChartStyle.Stacked);
            var models = chart.AlignedModels; var ma = models.Single(m => m.Name == a); var mb = models.Single(m => m.Name == b);
            Check(models.Length == 2 && ma.Buckets.Select(t => t.Total).SequenceEqual(new decimal[] { 70, 140, 50 })
                && mb.Buckets.Select(t => t.Total).SequenceEqual(new decimal[] { 30, 60, 0 }), "Model values are aligned, including zero for an absent model date");
            Check(ma.Color != mb.Color && ma.Color == ModelPalette.For(a) && mb.Color == ModelPalette.For(b), "The two models have stable distinct identity colors");
            Check(chart.CumulativeTotals().SequenceEqual(new decimal[] { 100, 300, 350 }), "Cumulative total adds every model exactly once");
            var originalDates = chart.DisplayedStarts;
            using (var image = new Bitmap(chart.Width, chart.Height))
            {
                chart.DrawToBitmap(image, chart.ClientRectangle); var plot = chart.PlotRectangle; decimal maximum = chart.ScaleMaxima().Distribution;
                int x = (int)(plot.Left + plot.Width / 6);
                Color lower = image.GetPixel(x, (int)(plot.Bottom - (float)(35 / maximum) * plot.Height));
                Color upper = image.GetPixel(x, (int)(plot.Bottom - (float)(85 / maximum) * plot.Height));
                Check(lower.ToArgb() == ma.Color.ToArgb() && upper.ToArgb() == mb.Color.ToArgb(), "Real native pixels show the 70-token lower model and 30-token upper model in one column");
                image.Save(Path.Combine(captures, "model-stack-example.png"));
            }
            string hover = chart.HoverText(0); Check(hover.Contains("70%") && hover.Contains("30%") && hover.Split('\n').Length <= 3, "A short hover reports actual model proportions");
            Check(chart.HoverText(0, b).Contains("6 astra 30 (30%)"), "Hovering a small segment identifies that exact model contribution");
            foreach (var series in new[] { UsageSeries.Input, UsageSeries.Output })
            {
                chart.Series = series;
                Check(ModelChartSeries.Value(chart.AlignedModels[0].Buckets[0], series) + ModelChartSeries.Value(chart.AlignedModels[1].Buckets[0], series)
                    == (series == UsageSeries.Input ? 90 : 10), "Input/output focus stacks the selected metric, with no cache or reasoning duplication");
            }
            chart.Cumulative = chart.CumulativeCost = true;
            Check(chart.CumulativeTotals()[^1] == 350 && chart.CumulativeCosts()[^1] == ApiPricing.Estimate(entries, settings), "Both overlays preserve complete totals/cost while output is focused");
            chart.Series = UsageSeries.Combined; chart.SetDays(days, entries, settings, ModelChartStyle.Lines);
            Check(ReferenceEquals(chart.AlignedModels, models), "Stack/comparison switching reuses aligned aggregation instead of rescanning requests");
            Check(chart.DisplayedStarts.SequenceEqual(originalDates) && chart.AlignedModels.Single(m => m.Name == b).Buckets[^1].Total == 0, "Comparison curves use exactly the same timeline and missing-model positions");
            Check(chart.HoverText(2, b).Contains("6 astra 0 (0%)"), "A zero-usage comparison point identifies that model rather than another model's contribution");
            using (var image = new Bitmap(chart.Width, chart.Height)) { chart.DrawToBitmap(image, chart.ClientRectangle); image.Save(Path.Combine(captures, "model-lines-example.png")); }
            var filtered = entries.Where(e => e.Model == b).ToArray(); chart.SetDays(HistoryQuery.Daily(filtered, days[0].Day, days[^1].Day), filtered, settings, ModelChartStyle.Stacked);
            Check(chart.AlignedModels.Single().Color == mb.Color && chart.CumulativeTotals()[^1] == 90, "Filtering retains model color and removes other models' quantities");
        }
        string[] manyNames = [a, b, "gpt-6-sol", "gpt-5.6-sol", "gpt-6-luna", "gpt-5.5", "gpt-5.4", "gpt-5.6-luna", "gpt-5.6-terra", "codex-auto-review", "未知模型", "gpt-5", "gpt-6.2-sol"];
        var manyEntries = manyNames.SelectMany((name, i) => Enumerable.Range(0, 8).Select(day => Entry("many-" + i + "-" + day, new DateTime(2026, 10, 1).AddDays(day * 3).ToString("yyyy-MM-dd"), name, (i + 1) * 1000, 10 + i))).ToArray();
        using (var chart = new UsageTrend { Size = new Size(900, 270), BucketHours = 0, Cumulative = true, CumulativeCost = true })
        {
            chart.SetDays(HistoryQuery.Daily(manyEntries, settings: settings), manyEntries, settings, ModelChartStyle.Stacked);
            Check(chart.AlignedModels.Length == manyNames.Length && chart.PlotRectangle.Height >= 100, "Thirteen model legends retain a usable plot at compact desktop width");
            using var image = new Bitmap(chart.Width, chart.Height); chart.DrawToBitmap(image, chart.ClientRectangle); image.Save(Path.Combine(captures, "model-stack-many.png"));
        }
        var gapEntries = new[] { entries[0] with { At = DateTimeOffset.Parse("2026-09-01T01:00:00+08:00").ToUnixTimeMilliseconds() }, entries[1] with { At = DateTimeOffset.Parse("2026-09-10T01:00:00+08:00").ToUnixTimeMilliseconds() } };
        var crowdedEntries = Enumerable.Range(0, 50).Select(i =>
            Entry($"dense-{i}", "2026-10-24", new string('W', 80) + i, 90, 10)).ToArray();
        const System.Reflection.BindingFlags privateInstance = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        T ChartField<T>(UsageTrend chart, string name) => (T)typeof(UsageTrend).GetField(name, privateInstance)!.GetValue(chart)!;
        foreach (int dpi in new[] { 96, 120, 144 })
        {
            using var chart = new UsageTrend { Size = new Size(850, 300), Professional = true, BucketHours = 0, Cumulative = true, CumulativeCost = true };
            chart.SetDays(days, entries, settings, ModelChartStyle.Stacked);
            using var image = new Bitmap(chart.Width, chart.Height);
            image.SetResolution(dpi, dpi);
            using var graphics = Graphics.FromImage(image);
            typeof(UsageTrend).GetMethod("PaintChart", privateInstance)!.Invoke(chart, [graphics]);
            using var font = Presentation.TextFont(8.5f);
            int line = (int)Math.Ceiling(font.GetHeight(graphics));
            int tickTop = (int)Math.Floor(chart.PlotRectangle.Top - line / 2f);
            int left = (int)ChartField<float>(chart, "tokenAxisX");
            int usd = (int)ChartField<float>(chart, "costAxisX");
            foreach (var (start, end) in new[] { (left, usd), (usd, chart.Width) })
            {
                bool HasInk(int y) => Enumerable.Range(start, end - start).Any(x => image.GetPixel(x, y).ToArgb() != DashboardStyle.Ground.ToArgb());
                Check(Enumerable.Range(tickTop - line - 4, line).Any(HasInk)
                    && !Enumerable.Range(tickTop - 3, 3).Any(HasInk)
                    && Enumerable.Range(tickTop, line).Any(HasInk),
                    $"Axis title and top tick have a clear band between their painted pixels at {dpi} DPI (x={start})");
            }
        }
        foreach (bool projects in new[] { false, true })
        {
            using var chart = new UsageTrend { Size = new Size(760, 218), BucketHours = 0, Cumulative = true, CumulativeCost = true, ProjectSeries = projects };
            string noun = projects ? "项目" : "模型";
            chart.SetDays(HistoryQuery.Daily(crowdedEntries), crowdedEntries, settings, ModelChartStyle.Stacked);
            Check(chart.PlotRectangle.Height >= 100 && chart.AlignedModels.Length == 50 && chart.CumulativeTotals()[^1] == 5000,
                $"Crowded {noun} legends preserve plot height and every series and token");
            var visible = ChartField<(string Name, RectangleF Bounds)[]>(chart, "modelLegend");
            int hidden = 50 - visible.Length;
            var disclosure = ChartField<RectangleF>(chart, "collapsedLegendBounds");
            Check(visible.Length > 0 && hidden > 0 && visible[0].Bounds.Right <= chart.Width - 265 - 18 &&
                !disclosure.IsEmpty && visible.All(item => !item.Bounds.IntersectsWith(disclosure)) &&
                ChartField<string>(chart, "collapsedLegendLabel") == $"另 {hidden} 个{noun}",
                $"Long first legend fits beside its overflow label and cumulative keys (visible={visible.Length}, hidden={hidden}, {noun})");
            var args = new MouseEventArgs(MouseButtons.Left, 1, (int)(disclosure.Left + disclosure.Width / 2), (int)(disclosure.Top + disclosure.Height / 2), 0);
            int selections = 0;
            chart.LegendSelectRequested += () => selections++;
            typeof(Control).GetMethod("OnMouseMove", privateInstance)!.Invoke(chart, [args]);
            string tip = ChartField<HoverTip>(chart, "tooltip").Native.GetToolTip(chart) ?? "";
            typeof(Control).GetMethod("OnMouseClick", privateInstance)!.Invoke(chart, [args]);
            Check(tip.Contains($"{noun}图例") && !tip.Contains("低占比") && tip.Contains("点击") == !projects && selections == (projects ? 0 : 1),
                $"The {noun} overflow disclosure describes 2% entries correctly and exposes only applicable actions");
        }
        using (var chart = new UsageTrend { Size = new Size(760, 218), BucketHours = 0 })
        {
            var minorEntries = new[] { Entry("head", "2026-10-24", "main", 998, 0), Entry("tail1", "2026-10-24", "small1", 1, 0), Entry("tail2", "2026-10-24", "small2", 1, 0) };
            chart.SetDays(HistoryQuery.Daily(minorEntries, "2026-10-24", "2026-10-25", settings), minorEntries, settings, ModelChartStyle.Stacked);
            Check(chart.PlotRectangle.Height >= 100 && ChartField<string>(chart, "collapsedLegendLabel") == "+2 个 <1% 模型" &&
                ChartField<string>(chart, "collapsedLegendTip").Contains("低占比模型"), "Minor-only disclosure retains the existing <1% contract");
            chart.Series = UsageSeries.Output;
            string outputTip = chart.HoverText(0);
            Check(outputTip.Contains("输出 0 Token") && outputTip.Contains("3 次请求") && !outputTip.Contains("无本地请求记录") &&
                chart.HoverText(1).Contains("无本地请求记录"), "Zero output for recorded requests is distinguishable from a day without requests");
        }
        using (var chart = new UsageTrend { Size = new Size(1250, 310), BucketHours = 0 })
        {
            chart.SetDays(HistoryQuery.Daily(gapEntries), gapEntries); chart.SetFolding(true, new HashSet<string>());
            Check(chart.DisplayedBuckets == 3 && chart.FoldedDates == 8 && chart.HoverText(1).Contains("点击展开"), "Quiet gap markers retain the same folding and expansion behavior");
            using var image = new Bitmap(chart.Width, chart.Height); chart.DrawToBitmap(image, chart.ClientRectangle);
            var plot = chart.PlotRectangle; int x = (int)(plot.Left + plot.Width / 2), y = (int)(plot.Top + plot.Height * .13f);
            Check(image.GetPixel(x, y).ToArgb() == Color.White.ToArgb(), "The folded interval has no full-height grey fill");
            image.Save(Path.Combine(captures, "quiet-gap.png"));
        }

        string area = Path.Combine(root, "artifacts/tests/model-charts-" + Guid.NewGuid().ToString("N"));
        try { CheckDashboard(area, entries, ui, captures, Check); }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(area)) Directory.Delete(area, true);
        }
        Console.WriteLine($"PASS: {checks} model chart assertions (aligned buckets, absolute stacks, fixed colors, metric focus, native pixels, quiet gaps and real UI).");

    }

    private static void CheckDashboard(string area, UsageEntry[] entries, WindowsFormsSynchronizationContext ui,
        string captures, Action<bool, string> Check)
    {
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), folder = Path.Combine(home, "sessions"); Directory.CreateDirectory(folder);
        foreach (var group in entries.GroupBy(e => e.Model))
        {
            File.WriteAllLines(Path.Combine(folder, group.Key + ".jsonl"), new[] {
                JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = group.Key, cwd = @"D:\demo", source = "vscode" } }),
                JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = group.Key } })
            }.Concat(group.Select(e => JsonSerializer.Serialize(new { timestamp = DateTimeOffset.FromUnixTimeMilliseconds(e.At!.Value).ToString("o"), type = "token_usage_record", payload = new { response_id = e.Id, thread_id = group.Key,
                usage = new { input_tokens = e.Input, cached_input_tokens = e.Cached, output_tokens = e.Output, reasoning_output_tokens = e.Reasoning } } }))));
        }
        // Closing the preceding native fixtures can uninstall WinForms' thread context.
        // The asynchronous dashboard must run with the same UI dispatcher as Application.Run.
        SynchronizationContext.SetSynchronizationContext(ui);
        using var dispatcher = new Form { Opacity = 0, ShowInTaskbar = false, Size = new Size(1, 1) };
        Exception? uiFailure = null;
        dispatcher.Shown += (_, _) =>
        {
        try
        {
        using (var window = new UsageDashboard(home, data) { MaximumSize = new Size(3840, 2160) })
        {
            void Settle() => PumpUntil(() => window.PendingPresentation.IsCompleted && window.PendingTrend.IsCompleted);
            window.Show(); PumpUntil(() => window.LoadedHistory); var controls = Descendants(window).ToArray();
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期").SelectedItem = "全部历史";
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == "时间粒度").SelectedItem = "每天";
            var tabs = controls.OfType<TabControl>().Single();
            controls.OfType<Button>().Single(b => b.AccessibleName == "导航：模型分析").PerformClick();
            Settle();
            var mode = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "模型图表");
            var series = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "用量系列");
            var exact = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示精确数字");
            var detail = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示表格详细列");
            var trend = controls.OfType<UsageTrend>().Single(); var grid = tabs.TabPages[2].Controls.OfType<DataGridView>().Single();
            static Rectangle OnScreen(Control c) => c.RectangleToScreen(c.ClientRectangle);
            static bool Fits(Control c)
            {
                var rect = OnScreen(c);
                if (!c.Visible || rect.IsEmpty) return false;
                for (Control? parent = c.Parent; parent != null; parent = parent.Parent)
                    if (!OnScreen(parent).Contains(rect)) return false;
                return true;
            }
            void CheckWideTools()
            {
                var chart = OnScreen(trend);
                var summary = OnScreen(controls.OfType<MetricsStrip>().Single());
                foreach (var selector in new[] { series, mode })
                {
                    var rect = OnScreen(selector);
                    Check(Fits(selector) && rect.Left >= chart.Right && rect.Top >= chart.Top
                        && rect.Bottom + 8 <= summary.Top && summary.Bottom <= chart.Bottom + trend.Margin.Bottom,
                        $"Wide {selector.AccessibleName} sits above the spaced sidebar summary (selector={rect}, summary={summary}, trend={chart})");
                }
                foreach (var toggle in new[] { exact, detail })
                {
                    var rect = OnScreen(toggle);
                    Check(Fits(toggle) && rect.Left >= OnScreen(grid).Right && rect.Top >= chart.Bottom,
                        $"Wide {toggle.Text} is fully visible in the lower right (toggle={rect}, grid={OnScreen(grid)}, trend={chart})");
                }
            }
            string header = grid.Columns[0].HeaderText;
            Check(header.Contains("模型") && header.Contains(grid.Rows.Count.ToString("N0")) &&
                !controls.OfType<Label>().Any(label => label.Visible && label.Text.Contains("模型明细")),
                $"Model header includes the full visible row count without a separate model detail strip (header='{header}')");
            Check(mode.Visible && mode.SelectedItem?.ToString() == "模型堆叠" && trend.ModelStyle == ModelChartStyle.Stacked && trend.AlignedModels.Length == 2, "The actual model page defaults to a discoverable all-model stack");
            grid.CurrentCell = grid.Rows[1].Cells[0]; Check(trend.CumulativeTotals()[^1] == 350, "Selecting a model row cannot accidentally reduce the all-model stack");
            var dates = trend.DisplayedStarts; mode.SelectedItem = "模型对比";
            Settle();
            Check(trend.ModelStyle == ModelChartStyle.Lines && trend.DisplayedStarts.SequenceEqual(dates), "The real comparison selector keeps the aligned timeline");
            mode.SelectedItem = "单个模型";
            Settle();
            Check(trend.ModelStyle == ModelChartStyle.Single && trend.DisplayedStarts.SequenceEqual(dates) && trend.CumulativeTotals()[^1] == 90,
                $"Single-model inspection remains available on the common date range (style={trend.ModelStyle}, dates={trend.DisplayedStarts.SequenceEqual(dates)}, total={trend.CumulativeTotals()[^1]}, model={grid.CurrentRow?.Cells[0].Value})");
            mode.SelectedItem = "模型堆叠";
            Settle();
            var options = controls.OfType<Button>().Single(b => b.AccessibleName == "图表选项");
            var grain = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "时间粒度");
            var summaryControl = controls.OfType<MetricsStrip>().Single();
            var totalLine = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token");
            var costLine = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计API估算");
            var composition = controls.OfType<CheckBox>().Single(c => c.Text == "用量构成");
            Rectangle[] LayoutBounds() => [OnScreen(trend), Rectangle.Round(trend.PlotRectangle), OnScreen(tabs),
                OnScreen(summaryControl), OnScreen(series), OnScreen(grain), OnScreen(options)];
            foreach (var size in new[] { new Size(1060, 860), new Size(1280, 860), new Size(1500, 940), new Size(1920, 1000) })
            {
                window.Size = size; Application.DoEvents();
                Check(mode.Parent!.ClientRectangle.Contains(mode.Bounds) && trend.Height >= 180,
                    $"Model chart controls fit {size}: selector {mode.Bounds} in {mode.Parent.ClientRectangle}, chart {trend.Size}, visible={trend.Visible}");
                var reference = LayoutBounds();
                void CheckLayout(string action)
                {
                    var current = LayoutBounds();
                    Check(current.SequenceEqual(reference), $"{size} {action} keeps chart, plotting area, table, summary and common controls anchored (expected {string.Join(", ", reference)}, actual {string.Join(", ", current)})");
                }
                foreach (int page in new[] { 0, 1, 2 })
                {
                    tabs.SelectedIndex = page; Settle(); CheckLayout($"page {page}");
                }
                if (size.Width == 1920)
                    Check(trend.Height >= 425 && grid.Height >= grid.ColumnHeadersHeight + 3 * grid.RowTemplate.Height,
                        $"At screenshot height the chart receives more than 425 pixels and table rows remain visible (trend={trend.Height}, grid={grid.Height})");
                detail.Checked = true; composition.Checked = false; totalLine.Checked = costLine.Checked = false;
                mode.SelectedItem = "单个模型"; series.SelectedItem = "仅输出"; Settle(); CheckLayout("table detail, hidden axes, composition and single model");
                detail.Checked = false; composition.Checked = true; totalLine.Checked = costLine.Checked = true;
                mode.SelectedItem = "模型堆叠"; series.SelectedItem = "输入与输出"; Settle();
                if (size.Width == 1500) continue;
                PumpUntil(() => UiMotion.ActiveTransitions == 0);
                using var image = new Bitmap(window.Width, window.Height); window.DrawToBitmap(image, new Rectangle(Point.Empty, window.Size)); image.Save(Path.Combine(captures, size.Width == 1060 ? "model-dashboard-narrow.png" : size.Width == 1280 ? "model-dashboard-normal.png" : "model-dashboard-wide.png"));
            }
            CheckWideTools();
            int compactColumns = grid.Columns.GetColumnCount(DataGridViewElementStates.Visible);
            detail.Checked = true; exact.Checked = true; Settle(); Application.DoEvents();
            Check(Fits(detail) && Fits(exact) && grid.Columns.GetColumnCount(DataGridViewElementStates.Visible) > compactColumns,
                "Expanding the model table adds detail columns and keeps both formatting controls accessible");
            PumpUntil(() => UiMotion.ActiveTransitions == 0);
            using (var image = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(image, new Rectangle(Point.Empty, window.Size));
                image.Save(Path.Combine(captures, "model-dashboard-wide-detail.png"));
            }
            detail.Checked = false; Settle(); Application.DoEvents();
            CheckWideTools();
            mode.SelectedItem = "模型对比"; series.SelectedItem = "仅输出"; Settle();
            options.PerformClick(); Application.DoEvents();
            Check(options.Text == "收起选项" && Fits(options) && Fits(composition),
                "Expanded checkboxes fit cleanly inside the docked chart options container");
            window.Size = new Size(1060, 860); Application.DoEvents();
            var toolbar = options.Parent!;
            Check(toolbar.Controls.Cast<Control>().Where(c => c.Visible).All(c => toolbar.ClientRectangle.Contains(c.Bounds)),
                "Expanded controls wrap inside the narrow toolbar");
            options.PerformClick(); Application.DoEvents();
            Check(!composition.Visible, "Chart options can be collapsed from the narrow layout");
            window.Size = new Size(1920, 1080); Application.DoEvents(); Settle();
            CheckWideTools();
            Check(mode.SelectedItem?.ToString() == "模型对比" && series.SelectedItem?.ToString() == "仅输出"
                && trend.ModelStyle == ModelChartStyle.Lines && exact.Checked && !detail.Checked
                && grid.Columns.GetColumnCount(DataGridViewElementStates.Visible) == compactColumns,
                "Model mode, series, numeric format and table detail survive a narrow-to-wide round trip");
            tabs.SelectedIndex = 0; Settle(); Check(!mode.Visible && trend.ModelStyle == ModelChartStyle.Single, "Other pages retain their existing input/output presentation");
            window.Close(); Application.DoEvents();
        }
        }
        catch (Exception ex) { uiFailure = ex; }
        finally { dispatcher.Close(); }
        };
        Application.Run(dispatcher);
        if (uiFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(uiFailure).Throw();
    }
}
