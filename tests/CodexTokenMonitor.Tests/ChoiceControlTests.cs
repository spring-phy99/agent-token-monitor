using System.Runtime.InteropServices;
using CodexTokenMonitor;

internal static class ChoiceControlTests
{
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var item in Descendants(child)) yield return item; } }
    public static void Run(string root)
    {
        if (Environment.GetEnvironmentVariable("CODEX_POPUP_AUDIT") is { Length: > 0 } mode)
        { PopupStabilityTests.Run(root, mode); return; }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        int checks = 0;
        void Check(bool condition, string why) { checks++; if (!condition) throw new InvalidOperationException("Choices: " + why); }
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        using var form = new Form { ClientSize = new Size(640, 350), StartPosition = FormStartPosition.Manual, Font = Presentation.TextFont() };
        var work = Screen.PrimaryScreen!.WorkingArea; form.Location = new Point(work.Left + 80, work.Bottom - form.Height - 8);
        var segments = new ChoiceSegments { Location = new Point(12, 12), AccessibleName = "三选项" };
        segments.Items.AddRange(["输入与输出", "仅输入", "仅输出"]); segments.SelectedIndex = 0; form.Controls.Add(segments);
        using var picker = new SearchableComboBox { Width = 300, Location = new Point(12, 290), DropDownStyle = ComboBoxStyle.DropDownList };
        picker.Items.AddRange(Enumerable.Range(0, 45).Select(i => (object)$"项目 {i:00}").ToArray()); picker.SelectedIndex = 17; form.Controls.Add(picker);
        form.Show(); Application.DoEvents();
        Check(segments.Controls.OfType<RadioButton>().Count(r => r.Visible) == 3, "All three exclusive choices are visible without opening a dropdown");
        int changes = 0; segments.SelectedIndexChanged += (_, _) => changes++;
        var output = segments.Controls.OfType<RadioButton>().Single(r => r.Text == "仅输出");
        SendMessage(output.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero); Application.DoEvents();
        Check(segments.SelectedIndex == 2 && Equals(segments.SelectedItem, "仅输出") && changes == 1, "One real button click selects output exactly once");
        Check(segments.Controls.OfType<RadioButton>().Count(r => r.Checked) == 1, "The segment group remains mutually exclusive");
        int before = picker.SelectedIndex; SendMessage(picker.Handle, 0x020A, (IntPtr)(-120 << 16), IntPtr.Zero);
        Check(picker.SelectedIndex == before && picker.ActivePicker is null, "Wheel input over the closed selector neither changes selection nor opens it");
        SendMessage(picker.Handle, 0x0201, (IntPtr)1, IntPtr.Zero); Application.DoEvents();
        var popup = picker.ActivePicker!;
        Check(popup.Visible && !picker.DroppedDown, "Clicking a long selector opens its searchable popup without the native long list");
        SendMessage(picker.Handle, 0x0203, (IntPtr)1, IntPtr.Zero); Application.DoEvents();
        Check(!picker.DroppedDown && ReferenceEquals(popup, picker.ActivePicker), "Double-click uses the same searchable picker and never opens a second native list");
        if (!popup.Visible) picker.OpenPicker();
        var panel = ((ToolStripControlHost)popup.Items[0]).Control;
        var input = Descendants(panel).OfType<TextBox>().Single(); var list = Descendants(panel).OfType<ListBox>().Single();
        Check(list.Items.Count == 45, "The popup initially retains all candidates");
        input.Text = "12"; Application.DoEvents();
        Check(list.Items.Count == 1 && list.Items[0].ToString() == "项目 12" && picker.SelectedIndex == 17,
            "Search filters locally without silently changing the selected project");
        input.Text = "没有这个名称";
        Check(list.Items.Count == 0 && Descendants(panel).OfType<Label>().Any(l => l.Text.Contains("没有匹配项")), "Empty search has an explicit recovery hint");
        input.Text = "12";
        Check(popup.Visible, "Filtering keeps the picker open until an explicit selection or cancellation");
        SendMessage(input.Handle, 0x0100, (IntPtr)Keys.Enter, IntPtr.Zero); Application.DoEvents();
        Check(picker.SelectedIndex == 12 && !popup.Visible, $"Enter commits the matching original item and closes the popup (selected={picker.SelectedIndex}, popup={popup.Visible}, focus={input.Focused})");

        picker.OpenPicker(); Application.DoEvents(); popup = picker.ActivePicker!;
        Check(!popup.IsDisposed, "Closing a picker leaves its native menu alive until the owner is disposed");
        panel = ((ToolStripControlHost)popup.Items[0]).Control;
        input = Descendants(panel).OfType<TextBox>().Single(); list = Descendants(panel).OfType<ListBox>().Single();
        Check(popup.Bounds.Bottom <= picker.PointToScreen(Point.Empty).Y + 2, "A selector near the bottom opens upward");
        Check(work.Contains(popup.Bounds), "The whole popup remains in the screen work area");
        Check(popup.Height <= 266 * picker.DeviceDpi / 96f, $"Popup height remains about 264 source pixels ({popup.Height})");
        list.TopIndex = 0;
        for (int i = 0; i < 6; i++) SendMessage(list.Handle, 0x020A, (IntPtr)(-120 << 16), IntPtr.Zero);
        Check(list.TopIndex > 0 && picker.SelectedIndex == 12, "The expanded candidate list scrolls without committing a new selection");
        input.Text = "44"; SendMessage(input.Handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero); Application.DoEvents();
        Check(picker.SelectedIndex == 12 && !popup.Visible, "Escape cancels a filtered search and preserves the previous selection");
        SendMessage(picker.Handle, 0x0203, (IntPtr)1, IntPtr.Zero); Application.DoEvents();
        Check(picker.ActivePicker!.Visible && !picker.DroppedDown && picker.SelectedIndex == 12, "A double-click from the closed state also opens only the search picker");
        picker.ActivePicker.Close(); Application.DoEvents();

        form.Location = new Point(work.Left + 80, work.Top + 20); picker.Location = new Point(12, 60); picker.OpenPicker(); Application.DoEvents(); popup = picker.ActivePicker!;
        Check(popup.Top >= picker.PointToScreen(new Point(0, picker.Height)).Y, "A selector near the top opens downward");
        panel = ((ToolStripControlHost)popup.Items[0]).Control;
        input = Descendants(panel).OfType<TextBox>().Single(); input.Text = "03";
        var captures = Path.Combine(root, "artifacts/verification/v0.9.2"); Directory.CreateDirectory(captures);
        using (var image = new Bitmap(panel.Width, panel.Height)) { panel.DrawToBitmap(image, panel.ClientRectangle); image.Save(Path.Combine(captures, "popup-search.png")); }
        form.Hide(); Application.DoEvents(); Check(!popup.Visible, "Hiding the owner dismisses its popup");
        form.Show(); form.Activate(); Application.DoEvents();
        var ownedPopup = popup;
        ToolStripDropDownCloseReason? lastClose = null;
        popup.Closing += (_, e) => lastClose = e.CloseReason;
        for (int i = 0; i < 25; i++)
        {
            picker.OpenPicker(); Application.DoEvents(); popup = picker.ActivePicker!;
            Check(ReferenceEquals(popup, ownedPopup) && popup.Visible,
                $"Repeated openings reuse one live popup (iteration={i}, same={ReferenceEquals(popup, ownedPopup)}, visible={popup.Visible}, disposed={popup.IsDisposed}, close={lastClose})");
            panel = ((ToolStripControlHost)popup.Items[0]).Control;
            input = Descendants(panel).OfType<TextBox>().Single();
            SendMessage(input.Handle, 0x0100, (IntPtr)(i % 2 == 0 ? Keys.Enter : Keys.Escape), IntPtr.Zero);
            Application.DoEvents();
            Check(!popup.Visible && !popup.IsDisposed, "Repeated Enter/Escape closes without destroying menu handles");
        }
        picker.Dispose(); Application.DoEvents();
        Check(ownedPopup.IsDisposed, "Disposing the owner releases its popup");
        using var speedAnchor = new Label { Text = "48.24 tok/s", AutoSize = true, Location = new Point(12, 140) };
        form.Controls.Add(speedAnchor);
        var speedPopup = SearchChoicePopup.Open(speedAnchor, ["自动跟随", "会话 A"], null, item => item.ToString()!, item => item.ToString(), _ => { });
        Application.DoEvents(); speedPopup.Close();
        Check(!speedPopup.IsDisposed, "The speed menu follows the same safe close lifecycle");
        var reopened = SearchChoicePopup.Open(speedAnchor, ["自动跟随", "会话 B"], null, item => item.ToString()!, item => item.ToString(), _ => { });
        Check(ReferenceEquals(speedPopup, reopened), "The speed menu also reuses one popup");
        speedAnchor.Dispose(); Application.DoEvents();
        Check(speedPopup.IsDisposed, "Disposing the speed anchor while its menu is open releases the menu");
        form.Close();
        Console.WriteLine($"PASS: {checks} choice-control assertions (one-click segments, searchable metadata, wheel, Enter/Esc, bounded popup placement and owner lifecycle).");
    }
}
