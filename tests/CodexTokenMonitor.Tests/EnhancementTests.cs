using System.Runtime.InteropServices;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;

internal static class EnhancementTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo { public int Size; public int L1, T1, R1, B1, L2, T2, R2, B2; public uint State; public IntPtr Combo, Edit, List; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetComboBoxInfo(IntPtr handle, ref ComboInfo info);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rectangle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool test, string why) { checks++; if (!test) throw new InvalidOperationException("Enhancements: " + why); }
        var entries = new[] {
            new UsageEntry("a", "p", null, "主会话", DateTimeOffset.Parse("2026-10-01T00:00:00Z").ToUnixTimeMilliseconds(), "gpt-6.1-sol", "demo", 1000, 800, 100, 20, "native"),
            new UsageEntry("b", "p", null, "主会话", DateTimeOffset.Parse("2026-10-10T00:00:00Z").ToUnixTimeMilliseconds(), "gpt-6.1-sol", "demo", 2000, 1700, 200, 30, "native") };
        var days = HistoryQuery.Daily(entries);
        var folded = DailyRows.Build(days, true, new HashSet<string>());
        Check(folded.Length == 3 && folded[1].Gap && folded[1].Count == 8 && folded[1].First == "2026-10-02" && folded[1].Last == "2026-10-09", "Eight idle calendar dates collapse without swallowing either active boundary");
        var expanded = DailyRows.Build(days, true, new HashSet<string> { folded[1].Key });
        Check(expanded.Length == 11 && expanded.Count(r => r.Gap) == 1 && expanded.Where(r => r.Usage is not null).Sum(r => r.Usage!.Totals.Total) == 3300, "Expanded gap restores all eight dates plus its collapse header and preserves 3300 tokens");
        Check(DailyRows.Build(days, false, new HashSet<string>()).Length == 10, "Unfold-all restores ten calendar rows");
        var settings = new HistorySettings();
        Check(settings.ProjectOrigin(@"C:\Users\u\Documents\Codex\2026-10-10\new-chat") == "Codex 日期目录" && settings.ProjectOrigin(@"D:\demo") == "会话工作目录", "Project origin describes the dated path without claiming who created it or sidebar membership");
        settings.Projects.Add(new(@"D:\demo", "工作项目"));
        Check(settings.ProjectOrigin(@"D:\demo") == "自定义分组", "Explicit alias retains its chosen origin");
        var labelTime = DateTimeOffset.Parse("2026-10-21T08:00:00Z").UtcDateTime;
        const string unknownId = "00000000-0000-7000-8000-000000000001";
        var labelSessions = new[] { new SessionInfo("one-123456", "Guardian review", "Codex Desktop", labelTime, []),
            new SessionInfo("two-654321", "Guardian review", "Codex Desktop", labelTime, []),
            new SessionInfo(unknownId, unknownId, "Codex Desktop", labelTime, []),
            new SessionInfo("long", "分析 Codex 每日 Token 统计和项目明细", "Codex Desktop", labelTime, []) };
        var shortLabels = SessionLabels.Create(labelSessions);
        Check(shortLabels[unknownId].StartsWith("未命名会话") && !shortLabels.Values.Any(v => v.Contains(unknownId) || v.Contains("Desktop")), "Selector labels hide full IDs/client provenance and name untitled sessions plainly");
        Check(shortLabels["one-123456"] != shortLabels["two-654321"] && shortLabels["long"].Contains('…'), "Repeated titles/timestamps stay distinct and long titles are shortened");
        string area = Path.Combine(root, "artifacts/tests/enhancements-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), path = Path.Combine(home, "sessions", "live.jsonl"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var start = DateTimeOffset.Parse("2026-10-21T08:00:00Z");
        string Line(int second, string kind, object payload) => JsonSerializer.Serialize(new { timestamp = start.AddSeconds(second).ToString("o"), type = kind, payload });
        string Usage(int second, string id, long output) => Line(second, "token_usage_record", new { response_id = id, thread_id = "live", usage = new { input_tokens = 1000, cached_input_tokens = 800, output_tokens = output, reasoning_output_tokens = 20 } });
        File.WriteAllLines(path, [Line(0, "session_meta", new { id = "live", model = "gpt-6.1-sol", cwd = @"D:\demo" }), Line(0, "event_msg", new { type = "task_started", turn_id = "turn-1" }), Usage(5, "r1", 200), Line(5, "event_msg", new { type = "task_complete" })]);
        using var source = new LiveSpeedSource(home);
        var first = source.Poll(null, start.AddSeconds(6));
        Check(first.Latest?.Usage.Output == 200 && first.RecentRate(start.AddSeconds(6)) == 40, "Initial speed is 200 completed tokens / 5 response seconds");
        Check(!first.Active(start.AddSeconds(6)) && first.RecentRate(start.AddSeconds(126)) is null, "Idle is distinct from generating and stale speed clears after 120 seconds");
        File.AppendAllText(path, Line(10, "event_msg", new { type = "task_started", turn_id = "turn-2" }) + "\n");
        var pending = source.Poll("live", start.AddSeconds(11));
        Check(pending.Active(start.AddSeconds(11)) && pending.Latest?.ResponseId == "r1" && pending.RecentRate(start.AddSeconds(11)) == 40, "In-flight generation retains a clearly labelled completed-response rate instead of fabricating a new rate");
        File.AppendAllText(path, Usage(12, "r2", 120) + "\n" + Line(12, "event_msg", new { type = "task_complete" }) + "\n");
        byte[] before = File.ReadAllBytes(path);
        var latest = source.Poll("live", start.AddSeconds(14));
        Check(latest.Latest?.ResponseId == "r2" && latest.RecentRate(start.AddSeconds(14)) == 60 && latest.Watched == 1, "Appended response changes displayed speed to 120 / 2 = 60, scoped to the selected session");
        Check(before.SequenceEqual(File.ReadAllBytes(path)), "Polling preserves source log bytes");
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        using var combo = new WheelSafeComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        combo.Items.AddRange(["one", "two", "three"]); combo.SelectedIndex = 1; _ = combo.Handle;
        SendMessage(combo.Handle, 0x020A, (IntPtr)(120 << 16), IntPtr.Zero);
        Check(combo.SelectedIndex == 1, "Actual wheel message leaves selector unchanged");
        using (var selectorHost = new Form())
        {
            selectorHost.Controls.Add(combo); combo.Items.Clear(); combo.Items.AddRange(Enumerable.Range(0, 100).Select(i => (object)("Item " + i)).ToArray()); combo.SelectedIndex = 50;
            selectorHost.Show(); combo.DroppedDown = true; Application.DoEvents();
            var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
            Check(GetComboBoxInfo(combo.Handle, ref info) && info.List != IntPtr.Zero, "Actual native dropdown list is open for wheel verification");
            Check(GetWindowRect(info.List, out var popupRect), "Obtain the real popup bounds for a wheel event inside the list");
            var point = (IntPtr)(((popupRect.Top + popupRect.Bottom) / 2 << 16) | ((popupRect.Left + popupRect.Right) / 2 & 0xffff));
            var top = SendMessage(combo.Handle, 0x015B, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < 6; i++) SendMessage(info.List, 0x020A, (IntPtr)(-120 << 16), point);
            var scrolled = SendMessage(combo.Handle, 0x015B, IntPtr.Zero, IntPtr.Zero);
            Check(scrolled.ToInt64() > top.ToInt64(), "Wheel scrolls downward through candidates when the popup is open");
            for (int i = 0; i < 6; i++) SendMessage(info.List, 0x020A, (IntPtr)(120 << 16), point);
            Check(SendMessage(combo.Handle, 0x015B, IntPtr.Zero, IntPtr.Zero).ToInt64() < scrolled.ToInt64(), "Wheel also scrolls upward through the open candidate list");
            combo.DroppedDown = false; selectorHost.Controls.Remove(combo); selectorHost.Close();
        }
        using var date = new WheelSafeDateTimePicker { Value = new DateTime(2026, 10, 21) }; _ = date.Handle;
        SendMessage(date.Handle, 0x020A, (IntPtr)(-120 << 16), IntPtr.Zero);
        Check(date.Value == new DateTime(2026, 10, 21), "Wheel leaves date selector unchanged");
        using var trend = new UsageTrend { Cumulative = true }; trend.SetDays(days, entries);
        Check(trend.CumulativeTotals().SequenceEqual(new decimal[] { 1100, 1100, 1100, 1100, 1100, 1100, 1100, 1100, 1100, 3300 }), "Cumulative curve remains flat across gaps and ends at the exact 3300-token total");
        Check(trend.HoverText(9).Contains("3,300") && trend.HoverText(9).Contains("范围内累计"), "Cumulative hover identifies the scoped running total");
        string captures = Path.Combine(root, "artifacts/verification/v0.6.3"); Directory.CreateDirectory(captures);
        void Capture(Form window, string name) { Application.DoEvents(); using var bitmap = new Bitmap(window.Width, window.Height); window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(Path.Combine(captures, name + ".png")); }
        checks += SpeedWidgetTests.Verify(root, home, latest, start.AddSeconds(14), source.Sessions);
        using (var single = new MainWindow(home: home))
        {
            single.Show(); var deadline = DateTime.UtcNow.AddSeconds(12);
            while (Descendants(single).OfType<DataGridView>().Single().RowCount < 2 && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
            Check(Descendants(single).OfType<DataGridView>().Single().RowCount == 2 && Descendants(single).OfType<MetricsStrip>().Single().Totals.Output == 120, "Styled session monitor retains the actual latest-response selection");
            Descendants(single).OfType<ComboBox>().Single(c => c.Name == "Mode").SelectedIndex = 1;
            Descendants(single).OfType<Button>().Single(b => b.Name == "Apply").PerformClick();
            Descendants(single).OfType<CheckBox>().Single(c => c.AccessibleName == "单会话显示图表").Checked = true;
            Descendants(single).OfType<CheckBox>().Single(c => c.AccessibleName == "单会话显示累计Token").Checked = true;
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (Descendants(single).OfType<MetricsStrip>().Single().Totals.Output != 320 && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
            var curve = Descendants(single).OfType<UsageTrend>().Single();
            Check(curve.Visible && curve.CumulativeTotals().Last() == 2320, "Session cumulative option uses the entire selected conversation and ends at input plus output");
            Capture(single, "session-normal"); single.Size = single.MinimumSize; Application.DoEvents(); Capture(single, "session-minimum"); single.Close();
        }
        Console.WriteLine($"PASS: {checks} enhancement assertions (gap expansion, cumulative sums, wheel messages, speed append/stale states, unified session UI).");
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
}
