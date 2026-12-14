using System.Runtime.InteropServices;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class DetailPolishTests
{
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
    private static IEnumerable<Control> Children(Control owner)
    { foreach (Control child in owner.Controls) { yield return child; foreach (var item in Children(child)) yield return item; } }
    internal static void Run(string root)
    {
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Detail polish: " + why); }
        foreach (decimal maximum in new decimal[] { 0, 3300, 9999, 10000, 90_000_000, 100_000_000, 583_000_000, 1_000_000_000, 9_599_000_000 })
        {
            var (step, count) = UsageDisplay.AxisScale(maximum);
            var labels = Enumerable.Range(0, count + 1).Select(i => UsageDisplay.Axis(step * i, maximum)).ToArray();
            string suffix = maximum >= 100_000_000 ? "亿" : maximum >= 10000 ? "万" : "";
            Check(labels.Skip(1).All(s => s.EndsWith(suffix) && !s.Contains('.')) && labels[0] == "0", "All ticks share one whole-number unit, including a boundary-crossing top tick");
            Check(step * count >= maximum && count is >= 1 and <= 5 && labels.Distinct().Count() == labels.Length, "The complete enclosing axis has distinct, legible tick values");
        }
        var (billionStep, billionCount) = UsageDisplay.AxisScale(1_000_000_000);
        Check(Enumerable.Range(0, billionCount + 1).Select(i => UsageDisplay.Axis(i * billionStep, 1_000_000_000))
            .SequenceEqual(new[] { "0", "2亿", "4亿", "6亿", "8亿", "10亿" }), "The reported mixed-axis example becomes a consistent integer 亿 scale");
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        string area = Path.Combine(root, "artifacts/verification/v0.9.6"); Directory.CreateDirectory(area);
        using var form = new Form { ClientSize = new(850, 550), Font = Presentation.TextFont(9.5f) };
        using var picker = new SearchableComboBox { Width = 260, Location = new(20, 20), DropDownStyle = ComboBoxStyle.DropDownList };
        picker.Items.AddRange(Enumerable.Range(0, 24).Select(i => (object)$"项目 {i:00} & 实验").ToArray()); picker.SelectedIndex = 7;
        form.Controls.Add(picker); form.Show(); Application.DoEvents();
        Check(picker.Height == 34 && picker.Text == "项目 07 & 实验", "Closed selector keeps its original 34px height and literal name");
        int changes = 0; picker.SelectedIndexChanged += (_, _) => changes++;
        picker.OpenPicker(false); Application.DoEvents(); var popup = picker.ActivePicker!;
        var panel = ((ToolStripControlHost)popup.Items[0]).Control;
        var list = Children(panel).OfType<ListBox>().Single(); var input = Children(panel).OfType<TextBox>().Single();
        int Marks(int row)
        {
            list.TopIndex = 0;
            using var image = new Bitmap(list.Width, list.Height); list.DrawToBitmap(image, list.ClientRectangle);
            var bounds = list.GetItemRectangle(row); int hits = 0;
            for (int x = list.Width - 28; x < list.Width - 4; x++) for (int y = Math.Max(0, bounds.Top); y < Math.Min(image.Height, bounds.Bottom); y++)
                if (image.GetPixel(x, y).ToArgb() == DashboardStyle.Accent.ToArgb()) hits++;
            return hits;
        }
        input.Text = "07"; Application.DoEvents(); Check(Marks(0) > 0, "The filtered committed item retains its checkmark");
        input.Text = "08"; Application.DoEvents();
        Check(list.SelectedIndex == 0 && Marks(0) == 0 && picker.SelectedIndex == 7 && changes == 0, "A search preview never paints a false committed checkmark or changes the owner");
        input.Text = ""; Application.DoEvents();
        var boundsBefore = popup.Bounds; form.Size = new(form.Width + 30, form.Height + 20); Application.DoEvents();
        Check(!popup.Visible && !popup.IsDisposed, "Ordinary owner resize dismisses the native popup without destroying it");
        picker.OpenPicker(false); Application.DoEvents();
        Check(ReferenceEquals(popup, picker.ActivePicker) && popup.Width == picker.Width, "Reopening after resize keeps one correctly aligned popup");
        panel = ((ToolStripControlHost)popup.Items[0]).Control; input = Children(panel).OfType<TextBox>().Single(); list = Children(panel).OfType<ListBox>().Single();
        input.Text = "no match"; Application.DoEvents();
        using (var image = new Bitmap(list.Width, list.Height))
        {
            list.DrawToBitmap(image, list.ClientRectangle);
            Check(image.GetPixel(8, 8).ToArgb() == DashboardStyle.Surface.ToArgb(), "Zero-result filtering erases previous row pixels");
        }
        input.Text = "23"; Application.DoEvents();
        using (var image = new Bitmap(panel.Width, panel.Height)) { panel.DrawToBitmap(image, panel.ClientRectangle); image.Save(Path.Combine(area, "filtered-popup.png")); }
        SendMessage(input.Handle, 0x0100, (IntPtr)Keys.Enter, IntPtr.Zero); Application.DoEvents();
        Check(picker.SelectedIndex == 23 && changes == 1 && !popup.Visible, "An explicit commit changes the owner exactly once");
        picker.OpenPicker(false); Application.DoEvents(); panel = ((ToolStripControlHost)popup.Items[0]).Control;
        list = Children(panel).OfType<ListBox>().Single(); input = Children(panel).OfType<TextBox>().Single(); input.Text = "23"; Application.DoEvents();
        Check(Marks(0) > 0, "A reopened popup shows the newly committed value as current");
        popup.Close();
        using var chart = new UsageTrend { Location = new(20, 100), Size = new(800, 350), BucketHours = 0, Cumulative = true, CumulativeCost = true };
        var rows = Enumerable.Range(0, 5).Select(i => new UsageEntry("r" + i, "t", null, "主会话", DateTimeOffset.Parse("2026-10-24T12:00:00+08:00").AddDays(i).ToUnixTimeMilliseconds(), "gpt-6.1-sol", "synthetic", 190_000_000, 180_000_000, 10_000_000, 1000, "synthetic")).ToArray();
        form.Controls.Add(chart); chart.SetDays(HistoryQuery.Daily(rows, null, null), rows); form.Refresh();
        using (var image = new Bitmap(chart.Width, chart.Height)) { chart.DrawToBitmap(image, chart.ClientRectangle); image.Save(Path.Combine(area, "unified-axis.png")); }
        Check(chart.CumulativeTotals()[^1] == 1_000_000_000 && chart.PlotRectangle.Right < chart.Width - 50, "Multiple axes retain exact totals and measured label space");
        form.Close();
        Console.WriteLine($"PASS: {checks} GUI-detail assertions (shared integer axis units, committed marks, literal names, sizing and popup lifecycle).");
    }
}
