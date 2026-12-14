using System.Diagnostics;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class DenseChartTests
{
    private static IEnumerable<Control> Children(Control c)
    { foreach(Control child in c.Controls) { yield return child; foreach(var nested in Children(child)) yield return nested; } }
    internal static void Run(string root)
    {
        int checks=0;
        void Check(bool condition,string why) { checks++; if(!condition) throw new InvalidOperationException("Dense chart: "+why); }
        void Pump(Func<bool> done,int ms=1400) { var s=Stopwatch.StartNew();while(!done()&&s.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(4);}Application.DoEvents(); }
        Application.SetHighDpiMode(HighDpiMode.SystemAware);Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        using var sync=new WindowsFormsSynchronizationContext();SynchronizationContext.SetSynchronizationContext(sync);
        UiMotion.TestEnabled=true;UiMotion.InputIsKeyboard=false;
        var rows=Rows();var prices=new HistorySettings();var daily=HistoryQuery.Daily(rows,null,null,prices);
        var plain=UsageTimeline.Build(daily,rows,1,prices);
        var enriched=UsageTimeline.AddModels(plain,rows,1);
        Check(enriched.Select(b=>b.Totals).SequenceEqual(plain.Select(b=>b.Totals))&&enriched.Zip(plain).All(b=>ReferenceEquals(b.First.Cost,b.Second.Cost)),"Adding model totals reuses exact totals and priced cost objects");
        Check(enriched.All(b=>b.Models.Values.Sum(t=>t.Total)==b.Totals.Total),"Model contributions reconcile to each original hour");
        string output=Path.Combine(root,"artifacts/verification/v0.9.5");Directory.CreateDirectory(output);
        using(var host=new Form{ClientSize=new Size(1440,380)})
        using(var chart=new UsageTrend{Dock=DockStyle.Fill,Professional=true,BucketHours=1,Cumulative=true,CumulativeCost=true})
        {
            chart.SetDays(daily,rows,prices);host.Controls.Add(chart);host.Show();Application.DoEvents();host.Refresh();
            Check(chart.TotalBuckets==plain.Length&&chart.DisplayedBuckets==plain.Length,"Every selected hour remains on the full-range chart");
            Check(!chart.Controls.OfType<ScrollBar>().Any(),"The chart contains no horizontal or vertical viewport scrollbar");
            Check(chart.DisplayedStarts[0]==plain[0].Start&&chart.DisplayedStarts[^1]==plain[^1].Start,"Both selected endpoints remain visible");
            Check(chart.CumulativeTotals()[0]==plain[0].Totals.Total&&chart.CumulativeTotals()[plain.Length/2]==plain.Take(plain.Length/2+1).Sum(b=>b.Totals.Total)
                &&chart.CumulativeTotals()[^1]==plain.Sum(b=>b.Totals.Total),"Full-range cumulative values are preserved");
            var axis=chart.PlotRectangle;
            chart.SetDays(daily,rows,prices,ModelChartStyle.Stacked);host.Refresh();
            foreach(int width in new[]{900,1440,1800})
            {
                host.ClientSize=new Size(width,380);Application.DoEvents();host.Refresh();
                Check(chart.DisplayedBuckets==plain.Length&&chart.DisplayedStarts[0]==plain[0].Start,"Resizing never crops the selected dates");
                Check(chart.PlotRectangle.Bottom==axis.Bottom,"The horizontal axis keeps a fixed vertical position");
                var spans=chart.RenderedSpans;
                Check(spans[0].First==0&&spans[^1].Last==plain.Length-1&&Enumerable.Range(1,spans.Length-1).All(i=>spans[i].First==spans[i-1].Last+1),"Display sampling covers the complete selected period without gaps");
                Check(spans.All(span=>plain[span.Peak].Totals.Total==plain.Skip(span.First).Take(span.Last-span.First+1).Max(b=>b.Totals.Total)),"Dense columns preserve the actual peak hour instead of summing hours");
            }
            var month=daily[^30..];
            var monthRows=rows.Where(r=>string.CompareOrdinal(r.StatisticsDay,month[0].Day)>=0).ToArray();
            chart.SetDays(month,monthRows,prices);host.Refresh();
            Check(chart.DisplayedBuckets==720&&chart.DisplayedStarts[0].ToString("yyyy-MM-dd")==month[0].Day
                &&chart.DisplayedStarts[^1].ToString("yyyy-MM-dd")==month[^1].Day,"Thirty selected days display all 720 hours, including both endpoint dates");
            chart.BucketHours=0;host.Refresh();Check(chart.PlotRectangle.Bottom==axis.Bottom,"Daily and hourly charts share the same horizontal-axis baseline");
            chart.BucketHours=1;chart.SetDays(daily,rows,prices);host.Refresh();
            using(var image=new Bitmap(chart.Width,chart.Height)){chart.DrawToBitmap(image,chart.ClientRectangle);image.Save(Path.Combine(output,"full-hourly.png"));}
            var sample=chart.RenderedSpans.First(span=>span.First!=span.Last);
            Check(chart.HoverText(sample.Peak).Contains("峰值")&&chart.HoverText(sample.Peak).Contains("时段合计"),"Dense tooltips distinguish the representative peak from the entire covered interval");
            var curve=ChartSampling.Curve(chart.CumulativeTotals(),chart.RenderedSpans).ToArray();
            Check(curve[0]==0&&curve[^1]==plain.Length-1&&curve.SequenceEqual(curve.Order()),"Curve sampling keeps both endpoints and chronological order");
            var second=rows.Where(r=>r.Project==@"D:\project-a").ToArray();var secondDays=HistoryQuery.Daily(second,null,null,prices);
            chart.BeginSceneChange();chart.Scope="项目";chart.SetDays(secondDays,second,prices);chart.CommitSceneChange();host.Refresh();
            Check(chart.SceneRunning&&chart.SceneValue<1,"A dense scene change starts a raster transition");
            int beats=0;using var heartbeat=new System.Windows.Forms.Timer{Interval=10};heartbeat.Tick+=(_,_)=>beats++;heartbeat.Start();
            Pump(()=>chart.IntermediateScenePaints>0);
            Check(chart.IntermediateScenePaints>0,"The actual native message loop paints an intermediate scene");
            using(var image=new Bitmap(chart.Width,chart.Height)){chart.DrawToBitmap(image,chart.ClientRectangle);image.Save(Path.Combine(output,"navigation-mid.png"));}
            chart.BeginSceneChange();chart.SetDays(daily,rows,prices,ModelChartStyle.Stacked);chart.CommitSceneChange();host.Refresh();
            Check(chart.SceneValue<.01&&chart.SceneRunning,"A reversal samples the current scene and replaces the target immediately");
            Pump(()=>!chart.AnimationRunning);
            Check(!chart.SceneRunning&&chart.SceneFrames>=3&&beats>=2,"The transition finishes while other UI messages keep running");
            chart.BeginSceneChange();chart.SetDays(secondDays,second,prices);chart.CommitSceneChange();host.Refresh();
            UiMotion.InputIsKeyboard=true;chart.BeginSceneChange();chart.SetDays(daily,rows,prices);chart.CommitSceneChange();
            Check(!chart.AnimationRunning,"Keyboard navigation cancels an existing scene immediately");UiMotion.InputIsKeyboard=false;
            chart.BeginSceneChange();chart.SetDays(secondDays,second,prices);chart.CommitSceneChange();host.Refresh();host.Hide();Application.DoEvents();
            Check(UiMotion.ActiveTransitions==0,"Hiding the owner releases all scene and mark timers");host.Show();Application.DoEvents();
            UiMotion.TestEnabled=false;chart.BeginSceneChange();chart.SetDays(daily,rows,prices);chart.CommitSceneChange();
            Check(!chart.AnimationRunning,"Reduced-motion policy skips the raster transition");host.Close();
        }
        // Exercise the real navigation handlers, including layouts that resize the chart.
        string area=Path.Combine(root,"artifacts/tests/nav-"+Guid.NewGuid().ToString("N"));string home=Path.Combine(area,"home");Directory.CreateDirectory(Path.Combine(home,"sessions"));
        using(var store=new UsageStore(area))store.ReplaceFile("fixture","synthetic",new(rows,new()));
        using(var window=new UsageDashboard(home,area))
        {
            window.Show();Pump(()=>window.LoadedHistory,20000);
            var controls=Children(window).ToArray();controls.OfType<ComboBox>().Single(c=>c.AccessibleName=="统计日期").SelectedItem="全部历史";
            controls.OfType<ComboBox>().Single(c=>c.AccessibleName=="时间粒度").SelectedIndex=2;
            Pump(()=>window.PendingPresentation.IsCompleted && window.PendingTrend.IsCompleted,20000);
            var chart=controls.OfType<UsageTrend>().Single();var metrics=controls.OfType<MetricsStrip>().Single();window.Refresh();
            UiMotion.TestEnabled=true;UiMotion.InputIsKeyboard=false;
            foreach(var name in new[]{"项目分析","模型分析","用量总览"})
            {
                controls.OfType<Button>().Single(c=>c.AccessibleName=="导航："+name).PerformClick();
                Pump(()=>window.PendingTrend.IsCompleted,20000);window.Refresh();
                Check(chart.SceneRunning,"Real navigation fades the chart after layout: "+name);Pump(()=>!chart.AnimationRunning);
                Check(metrics.Totals.Total==UsageTotals.Of(rows).Total,"Navigation does not change the full-selection summary");
            }
            window.Close();Application.DoEvents();Check(UiMotion.ActiveTransitions==0,"Closing the dashboard leaves no idle scene timer");
        }
        UiMotion.TestEnabled=null;
        File.WriteAllText(Path.Combine(output,"checks.json"),JsonSerializer.Serialize(new{checks,synthetic=true,sourceHours=plain.Length},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"PASS: {checks} dense-history/navigation assertions.");
    }
    internal static UsageEntry[] Rows() => Enumerable.Range(0, 64_512).Select(i => new UsageEntry("r" + i, "t" + i % 8, null, "主会话",
        DateTimeOffset.Parse("2026-04-19T00:00:00+08:00").AddHours(i / 14).ToUnixTimeMilliseconds(),
        i % 3 == 0 ? "gpt-6-astra" : "gpt-6.1-sol", i % 4 == 0 ? @"D:\project-a" : @"D:\project-b",
        90_000 + i % 700_000, 80_000, 600 + i % 800, 200, "synthetic")).ToArray();
    internal static void Profile(string root, string label)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var sync = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(sync);
        UiMotion.TestEnabled = false;
        var rows = Rows(); var settings = new HistorySettings(); var daily = HistoryQuery.Daily(rows, null, null, settings);
        using var form = new Form { ClientSize = new Size(1440, 340) };
        using var chart = new UsageTrend { Dock = DockStyle.Fill, Professional = true, BucketHours = 1, Cumulative = true, CumulativeCost = true };
        form.Controls.Add(chart); form.Show(); Application.DoEvents();
        using var frame = new Bitmap(chart.Width, chart.Height);
        var s = Stopwatch.StartNew(); chart.SetDays(daily, rows, settings); double build = s.Elapsed.TotalMilliseconds;
        s.Restart(); chart.DrawToBitmap(frame, chart.ClientRectangle); double first = s.Elapsed.TotalMilliseconds;
        s.Restart(); chart.SetDays(daily, rows, settings, ModelChartStyle.Stacked); double style = s.Elapsed.TotalMilliseconds;
        chart.DrawToBitmap(frame, chart.ClientRectangle);
        var samples = new List<double>();
        for (int i = 0; i < 40; i++) { s.Restart(); chart.DrawToBitmap(frame, chart.ClientRectangle); samples.Add(s.Elapsed.TotalMilliseconds); }
        samples.Sort();
        var result = new { rows = rows.Length, requestedHours = daily.Length * 24, displayed = chart.DisplayedBuckets, buildMs = build, firstPaintMs = first,
            modelSwitchMs = style, cachedMedianMs = samples[20], cachedP95Ms = samples[38], method = "native DrawToBitmap; not display cadence" };
        string area = Path.Combine(root,"artifacts/verification/v0.9.5"); Directory.CreateDirectory(area);
        File.WriteAllText(Path.Combine(area,"profile-"+label+".json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(result)); form.Close(); UiMotion.TestEnabled = null;
    }
}
