using CodexTokenMonitor;

// Explicit opt-in visual verification against local retained usage metadata.
// No source, configuration or scheduled-task controls are changed.
internal static class HistoryUiCaptures
{
    public static void Run(string home, string data, string directory)
    {
        Directory.CreateDirectory(directory);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        using var window = new UsageDashboard(home, data) { MaximumSize = new Size(3840, 2160) };
        window.Show(); var deadline = DateTime.UtcNow.AddMinutes(2);
        while (!window.LoadedHistory && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
        if (!window.LoadedHistory) throw new InvalidOperationException("Real-history UI did not finish loading.");
        var controls = Descendants(window).ToArray();
        var tabs = controls.OfType<TabControl>().Single();
        var range = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "统计日期");
        var project = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "项目");
        void Capture(string name)
        {
            Application.DoEvents(); window.Refresh();
            using var bitmap = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(Path.Combine(directory, name + ".png"));
        }
        window.ClientSize = new Size(1280, 860); tabs.SelectedIndex = 0; range.SelectedItem = "近 30 天"; Capture("dashboard-normal");
        window.Size = new Size(1920, 1080); range.SelectedItem = "全部历史"; tabs.SelectedIndex = 0;
        var daily = tabs.SelectedTab!.Controls.OfType<DataGridView>().Single();
        int gap = daily.Rows.Cast<DataGridViewRow>().First(r => r.Tag is DailyRow { Gap: true }).Index;
        daily.FirstDisplayedScrollingRowIndex = Math.Max(0, gap - 2); Capture("dashboard-idle-folded");
        controls.OfType<CheckBox>().Single(c => c.Text == "折叠无请求日期").Checked = false;
        daily.FirstDisplayedScrollingRowIndex = Math.Max(0, daily.Rows.Count - 15); Capture("dashboard-idle-expanded");
        controls.OfType<CheckBox>().Single(c => c.Text == "折叠无请求日期").Checked = true;
        controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token").Checked = true;
        daily.FirstDisplayedScrollingRowIndex = 0; Capture("dashboard-cumulative");
        tabs.SelectedIndex = 2; Capture("dashboard-model-cumulative");
        tabs.SelectedIndex = 1; Capture("dashboard-project-cumulative");
        controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "起始日期").Value = new DateTime(2026, 7, 12);
        controls.OfType<DateTimePicker>().Single(c => c.AccessibleName == "结束日期").Value = new DateTime(2026, 7, 12);
        project.SelectedItem = project.Items.Cast<object>().Single(i => i.ToString()!.StartsWith("hatch-pet", StringComparison.OrdinalIgnoreCase));
        controls.OfType<CheckBox>().Single(c => c.AccessibleName == "显示累计Token").Checked = false;
        tabs.SelectedIndex = 1; Capture("dashboard-wide-july12");
        window.Size = new Size(1060, 720); Capture("dashboard-minimum");
        window.Close(); Application.DoEvents();
        Console.WriteLine("PASS: eight native real-history UI captures (month, folded/expanded idle, cumulative daily/model/project, single day, minimum).");
    }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
}
