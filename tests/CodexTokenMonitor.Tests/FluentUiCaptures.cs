using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class FluentUiCaptures
{
    public static void Run(string root)
    {
        UiMotion.TestEnabled = false; // Deterministic, fully settled native captures.
        string area = Path.Combine(root, "artifacts/tests/fluent-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), folder = Path.Combine(home, "sessions"), data = Path.Combine(area, "data");
        string captures = Path.Combine(root, "artifacts/verification/v0.8.1"); Directory.CreateDirectory(folder); Directory.CreateDirectory(captures);
        string[] projects = ["本地工具", "噪声分析", "文献阅读", "设备控制"];
        var today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
        var titles = new List<string>();
        for (int project = 0; project < 4; project++)
        {
            string id = "demo-session-" + project;
            var lines = new List<string> { JsonSerializer.Serialize(new { timestamp = new DateTimeOffset(today.AddDays(-30), TimeSpan.FromHours(8)), type = "session_meta", payload = new { id, cwd = @"D:\演示\" + projects[project], source = "vscode" } }),
                JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = project % 2 == 0 ? "gpt-6.1-sol" : "gpt-6-sol" } }) };
            titles.Add(JsonSerializer.Serialize(new { id, thread_name = projects[project] + "演示会话" }));
            for (int day = -29; day <= 0; day++)
            {
                if (day is > -22 and < -11) continue;
                for (int hour = 0; hour < 24; hour += 3)
                for (int request = 0; request < 4; request++)
                {
                    long input = (80_000L + (day + 30) * 5_000 + project * 8_000) * (hour is 9 or 15 ? 3 : 1);
                    var timestamp = new DateTimeOffset(today.AddDays(day).AddHours(hour).AddMinutes(7 * request + 2), TimeSpan.FromHours(8));
                    lines.Add(JsonSerializer.Serialize(new { timestamp, type = "token_usage_record", payload = new { response_id = $"{id}-{day}-{hour}-{request}", thread_id = id,
                        usage = new { input_tokens = input, cached_input_tokens = input * 94 / 100, output_tokens = 2500 + project * 700, reasoning_output_tokens = 800 } } }));
                }
            }
            File.WriteAllLines(Path.Combine(folder, id + ".jsonl"), lines);
        }
        File.WriteAllLines(Path.Combine(home, "session_index.jsonl"), titles);
        var sampleAt = new DateTimeOffset(today.AddHours(12), TimeSpan.FromHours(8));
        File.WriteAllLines(Path.Combine(folder, "child.jsonl"), [
            JsonSerializer.Serialize(new { timestamp = sampleAt, type = "session_meta", payload = new { id = "demo-child", cwd = @"D:\演示\本地工具", source = new { subagent = new { thread_spawn = new { parent_thread_id = "demo-session-0" } } } } }),
            JsonSerializer.Serialize(new { type = "turn_context", payload = new { model = "gpt-6.1-sol" } }),
            JsonSerializer.Serialize(new { timestamp = sampleAt, type = "token_usage_record", payload = new { response_id = "demo-child-usage", thread_id = "demo-child", usage = new { input_tokens = 92000, cached_input_tokens = 84000, output_tokens = 1800, reasoning_output_tokens = 400 } } })]);
        using (var store = new UsageStore(data)) store.AppendRealtime([
            new("demo-live", "demo-no-log", sampleAt.ToUnixTimeMilliseconds(), "gpt-6.1-sol", 165000, 151000, 2400, 500, "chatgpt", @"D:\演示\本地工具"),
            new("demo-review", "demo-review-thread", sampleAt.ToUnixTimeMilliseconds(), "codex-auto-review", 48000, 41000, 120, 40, "chatgpt", @"D:\演示\本地工具") ]);
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        using var window = new UsageDashboard(home, data) { MaximumSize = new Size(3840, 2160) };
        window.Show(); var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
        if (!window.LoadedHistory) throw new InvalidOperationException("Demo indexing did not finish");
        var controls = Descendants(window).ToArray();
        var range = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
        var step = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "时间粒度");
        var mode = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token");
        void Capture(string name)
        {
            Application.DoEvents(); window.Refresh();
            using var bitmap = new Bitmap(window.Width, window.Height); window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size));
            bitmap.Save(Path.Combine(captures, name + ".png"));
        }
        window.ClientSize = new Size(1280, 860); range.SelectedItem = "近 7 天"; Capture("dashboard-seven-days");
        var sources = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "数据来源");
        var more = controls.OfType<Button>().Single(c => c.AccessibleName == "展开来源与角色筛选");
        more.PerformClick(); sources.SelectedIndex = 2; Capture("dashboard-live-source"); sources.SelectedIndex = 0; more.PerformClick();
        window.Size = new Size(1280, 885); Capture("dashboard-user-1280");
        window.ClientSize = new Size(1280, 860);
        step.SelectedItem = "每小时"; Capture("dashboard-hourly");
        step.SelectedItem = "每 6 小时"; mode.Checked = true; Capture("dashboard-cumulative");
        var api = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计API估算"); api.Checked = true; Capture("dashboard-both-cumulative");
        var series = controls.OfType<ChoiceSegments>().Single(c => c.AccessibleName == "用量系列"); series.SelectedItem = "仅输出"; Capture("dashboard-output-focus"); series.SelectedItem = "输入与输出";
        controls.OfType<Button>().Single(b => b.AccessibleName == "导航：模型分析").PerformClick(); Capture("dashboard-model");
        controls.OfType<Button>().Single(b => b.AccessibleName == "导航：用量总览").PerformClick();
        step.SelectedItem = "自动粒度"; mode.Checked = false; api.Checked = false;
        window.Size = new Size(1920, 1080); Capture("dashboard-wide");
        range.SelectedItem = "近 30 天"; mode.Checked = api.Checked = true; Capture("dashboard-wide-both-cumulative");
        step.SelectedItem = "每小时"; Capture("dashboard-wide-hourly-overlay");
        window.Size = new Size(1060, 720); Capture("dashboard-minimum");
        window.Size = new Size(1920, 1080);
        var exact = controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示精确数字");
        exact.Checked = false; Capture("dashboard-format-compact");
        exact.Checked = true; Capture("dashboard-format-exact");
        window.Close(); Application.DoEvents();
        Console.WriteLine("PASS: fourteen Fluent dashboard captures; controlled synthetic data, not actual account usage.");
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control c in parent.Controls) { yield return c; foreach (var nested in Descendants(c)) yield return nested; } }
}
