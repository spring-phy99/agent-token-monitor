using System.Runtime.InteropServices;
using CodexTokenMonitor;
using CodexTokenMonitor.Core;

internal static class SpeedWidgetTests
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    public static void Run(string root)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        var now = DateTimeOffset.UtcNow;
        var session = new SessionInfo("speed-example", "速度测试", "fixture", now.UtcDateTime, []);
        // Independent expected result: 600 output tokens / 10 seconds = 60 tok/s.
        var sample = new Sample(now.AddSeconds(-1).ToUnixTimeMilliseconds(), "example", "turn", "gpt-6.1-sol",
            new Usage(1000, 800, 600, 200), 10_000, "request", "native");
        int checks = Verify(root, Path.Combine(root, "artifacts/tests/unused-speed-home"),
            new(session, sample, "idle", sample.At, 1, 0), now, [session]);
        checks += VerifyLiveLog(root);
        Console.WriteLine($"PASS: {checks} one-line speed widget assertions (native chrome/topmost, drag, session menu, missing/stale timing, scaling and close).");
    }

    private static int VerifyLiveLog(string root)
    {
        int checks = 0;
        void Check(bool ok, string message) { checks++; if (!ok) throw new InvalidOperationException(message); }
        string area = Path.Combine(root, "artifacts/tests/speed-source-" + Guid.NewGuid().ToString("N"));
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(area, "sessions"));
            string file = Path.Combine(folder.FullName, "example.jsonl");
            string meta = System.Text.Json.JsonSerializer.Serialize(new { type = "session_meta",
                payload = new { instructions = new string('x', 70000), id = "large-header", source = "vscode" } });
            string Response(string id, string timestamp) => System.Text.Json.JsonSerializer.Serialize(new {
                timestamp, type = "token_usage_record", payload = new { response_id = id, thread_id = "large-header",
                    usage = new { input_tokens = 100, output_tokens = 20 } } });
            File.WriteAllLines(file, [meta, Response("newer", "2026-10-29T01:01:00Z")], System.Text.Encoding.UTF8);
            var catalog = new SessionCatalog(area);
            var session = catalog.Refresh().Single();
            Check(session.Id == "large-header" && session.Source == "vscode",
                "Automatic discovery reads the complete session header, including an ID beyond the first 64 KiB");

            using var reader = new SessionReader();
            reader.Update(session.Paths);
            File.AppendAllLines(file, [Response("earlier", "2026-10-29T01:00:00Z")]);
            reader.Update(session.Paths);
            var samples = reader.Measurements.Samples;
            Check(reader.Changed && reader.Reloads == 1 && samples.Count == 2 &&
                samples.Select(s => s.ResponseId).ToHashSet().SetEquals(["newer", "earlier"]),
                "An out-of-order append rebuilds the live session exactly once and preserves both responses");
            long bytesRead = reader.BytesRead;
            reader.Update(session.Paths);
            Check(!reader.Changed && reader.Reloads == 1 && reader.BytesRead == bytesRead,
                "An unchanged poll after replay reads no further log payload");
        }
        finally { if (Directory.Exists(area)) Directory.Delete(area, recursive: true); }
        return checks;
    }

    public static int Verify(string root, string home, SpeedReading reading, DateTimeOffset now, SessionInfo[] found)
    {
        int checks = 0;
        void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException("Speed widget: " + message); }
        string captures = Path.Combine(root, "artifacts/verification/v0.6.11"); Directory.CreateDirectory(captures);
        void Capture(Form window, string name)
        {
            Application.DoEvents(); window.Refresh();
            using var bitmap = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(Path.Combine(captures, name + ".png"));
        }
        using var mini = new SpeedWindow(home, collect: false);
        mini.Show(); Application.DoEvents();
        var label = mini.Controls.OfType<Label>().Single();
        Check(label.Text == "— tok/s", "Startup stays one short line while waiting for a valid sample");
        mini.Present(reading, now, found); Application.DoEvents();
        Check(label.Text == "60.00 tok/s", "Known output and duration show 60.00 tok/s with the unit on the same line");
        Check(mini.Controls.Count == 1 && !label.Text.Contains('\n'), "Only one label is visible, without selectors, status or pin controls");
        long style = GetWindowLongPtr(mini.Handle, -16).ToInt64(), extended = GetWindowLongPtr(mini.Handle, -20).ToInt64();
        Check(mini.FormBorderStyle == FormBorderStyle.None && (style & 0x00C00000) == 0,
            "Actual HWND has no caption or title-bar close/minimize row");
        Check(mini.TopMost && (extended & 8) != 0 && !mini.ShowInTaskbar,
            "Shown widget is natively always-on-top and adds no taskbar button");
        float dpi = mini.DeviceDpi / 96f;
        Check(mini.Width <= 176 * dpi && mini.Height <= 32 * dpi,
            $"The whole window fits a compact single-line footprint ({mini.Width}x{mini.Height} at {mini.DeviceDpi} DPI)");
        Check(label.ClientSize.Width >= TextRenderer.MeasureText(label.Text, label.Font).Width + label.Padding.Horizontal
            && label.ClientSize.Height >= TextRenderer.MeasureText(label.Text, label.Font).Height, "Rate and unit fit without clipping");
        var rateLabel = (OdometerRateLabel)label;
        Check(rateLabel.ToolBadge == "CDX", $"Codex reading shows CDX badge (got '{rateLabel.ToolBadge}')");
        Check(mini.Tooltip.Native.ShowAlways && mini.Tooltip.Native.Active,
            "Speed widget hover tooltip enables ShowAlways so hovering while inactive displays tool/model details");
        SendMessage(mini.Handle, 0x0006, IntPtr.Zero, IntPtr.Zero); Application.DoEvents();
        Check(mini.Tooltip.Native.Active, "Deactivating the floating speed widget keeps its hover tooltip enabled");
        string tip1 = mini.Tooltip.Native.GetToolTip(label) ?? "";
        mini.Present(reading, now.AddSeconds(2), found); Application.DoEvents();
        string tip2 = mini.Tooltip.Native.GetToolTip(label) ?? "";
        Check(tip1.Contains("Codex") && tip1.Contains("gpt-6.1-sol") && tip1.Contains("60.00 tok/s") && tip1 == tip2,
            $"Tooltip exposes tool/model/rate without per-second churn (tip1='{tip1}', tip2='{tip2}')");
        Check(mini.AccessibleDescription?.Contains("空闲") == true && mini.AccessibleDescription.Contains("最近完成响应平均值"),
            "Hidden state and response-average timing remain available to accessibility");
        Capture(mini, "speed-single-line");

        Rectangle area = Screen.FromControl(mini).WorkingArea; mini.Location = new(area.Left + 100, area.Top + 100);
        Point before = mini.Location;
        IntPtr MousePoint(int x, int y) => (IntPtr)((y << 16) | (x & 0xffff));
        SendMessage(label.Handle, 0x0201, (IntPtr)1, MousePoint(8, 8));
        SendMessage(label.Handle, 0x0200, (IntPtr)1, MousePoint(45, 20));
        SendMessage(label.Handle, 0x0202, IntPtr.Zero, MousePoint(45, 20));
        Check(mini.Location == new Point(before.X + 37, before.Y + 12) && !label.Capture,
            $"Dragging the actual text moves the borderless window and releases mouse capture (before={before}, after={mini.Location}, capture={label.Capture})");
        Check(mini.TopMost && (GetWindowLongPtr(mini.Handle, -20).ToInt64() & 8) != 0, "Dragging keeps the native topmost style");

        var extra = new SessionInfo("chosen-session", "分析 Codex 每日 Token 统计和项目明细", "fixture", now.UtcDateTime, []);
        var choices = found.Append(extra).ToArray(); mini.Present(reading, now, choices);
        var menu = mini.ContextMenuStrip!;
        Check(ReferenceEquals(label.ContextMenuStrip, menu), "The single visible line exposes the context menu");
        var picker = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "选择会话");
        void OpenChoices()
        { menu.Show(mini, new Point(0, mini.Height)); picker.ShowDropDown(); Application.DoEvents(); }
        OpenChoices();
        Check(picker.DropDownItems.OfType<ToolStripMenuItem>().First() is { Text: "自动跟随", Checked: true },
            "Automatic following remains the checked default in the real session submenu");
        var chosen = picker.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Tag as string == extra.Id);
        Check(chosen.Text!.StartsWith("分析 Codex") && chosen.Text.Contains('…'), "Session choices retain concise, distinguishable labels");
        chosen.PerformClick(); menu.Close(); Application.DoEvents();
        Check(label.Text == "— tok/s", "Switching sessions clears the previous session's speed immediately");
        mini.Present(reading with { Session = extra }, now, choices.Select(s => s with { Updated = s.Updated.AddSeconds(1) }).ToArray());
        OpenChoices();
        Check(picker.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Checked).Tag as string == extra.Id,
            "The chosen session survives a catalog refresh");
        picker.DropDownItems.OfType<ToolStripMenuItem>().First().PerformClick(); menu.Close();
        OpenChoices();
        Check(picker.DropDownItems.OfType<ToolStripMenuItem>().First().Checked, "Automatic following can be restored from the same menu");
        menu.Close();

        mini.Present(reading with { Latest = null }, now, found);
        Check(label.Text == "— tok/s", "Missing completion is unknown rather than zero speed");
        mini.Present(reading, now.AddSeconds(121), found);
        Check(label.Text == "— tok/s", "The previous response is cleared after 120 seconds");
        mini.Present(reading with { Latest = reading.Latest! with { DurationMs = null } }, now, found);
        Check(label.Text == "— tok/s", "Missing duration never fabricates a speed");
        mini.Present(reading with { Stage = "generating", LastEvent = now.ToUnixTimeMilliseconds(), StageSince = now.AddSeconds(-4.5).ToUnixTimeMilliseconds() }, now, found);
        Check(label.Text == "生成中 4.5s" && rateLabel.ToolBadge == "CDX" && rateLabel.Streaming && mini.AccessibleDescription!.Contains("生成中"),
            $"A running response displays live elapsed timer with CDX badge without fabricating instantaneous tok/s (got '{label.Text}', badge='{rateLabel.ToolBadge}')");
        var agSession = new SessionInfo("ag-live", "AG 实时测试", "Antigravity", now.UtcDateTime, []) { Tool = "Antigravity" };
        var agSample = new Sample(now.AddSeconds(-2).ToUnixTimeMilliseconds(), "ag-r1", "0", "gemini-4-neon",
            new Usage(2000, 1000, 500, 100), 4000, "stream", "antigravity") { Effort = "high", TtftMs = 1500 };
        mini.Present(new SpeedReading(agSession, agSample, "tools", now.ToUnixTimeMilliseconds(), 1, 0, now.AddSeconds(-2.3).ToUnixTimeMilliseconds()), now, [agSession]);
        Check(label.Text == "工具中 2.3s" && rateLabel.ToolBadge == "AG" && (mini.Tooltip.Native.GetToolTip(label)?.Contains("Antigravity · gemini-4-neon (high)") ?? false),
            $"Active Antigravity tool step shows AG badge, live tool timer, and model+TTFT tooltip (text='{label.Text}', badge='{rateLabel.ToolBadge}')");
        mini.Present(new SpeedReading(agSession, agSample, "idle", agSample.At, 1, 0), now, [agSession]);
        Check(label.Text == "125.00 tok/s" && rateLabel.ToolBadge == "AG" && !rateLabel.Streaming,
            $"Completed Antigravity response transitions cleanly from live timer to exact tok/s with AG badge (text='{label.Text}', badge='{rateLabel.ToolBadge}')");
        mini.Scale(new SizeF(1.5f, 1.5f)); mini.PerformLayout(); Application.DoEvents();
        Check(label.ClientSize.Width >= TextRenderer.MeasureText(label.Text, label.Font).Width + label.Padding.Horizontal
            && label.ClientSize.Height >= TextRenderer.MeasureText(label.Text, label.Font).Height, "The one-line layout survives proportional 150% scaling");
        Capture(mini, "speed-scaled-layout");
        menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "关闭小窗").PerformClick(); Application.DoEvents();
        Check(mini.IsDisposed, "Context-menu close disposes the widget without requiring a title bar");
        return checks;
    }
}
