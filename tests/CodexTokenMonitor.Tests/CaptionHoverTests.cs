using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CodexTokenMonitor;

// Observe the actual caption HWND while the pointer crosses native popup rows.
internal static class CaptionHoverTests
{
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    private sealed class PaintProbe : NativeWindow, IDisposable
    {
        internal int NativeItemDraws;
        internal PaintProbe(Control control) => AssignHandle(control.Handle);
        protected override void WndProc(ref Message m)
        { if (m.Msg == 0x202B) NativeItemDraws++; base.WndProc(ref m); }
        public void Dispose() => ReleaseHandle();
    }
    private static IEnumerable<Control> Children(Control owner)
    { foreach (Control child in owner.Controls) { yield return child; foreach (var item in Children(child)) yield return item; } }
    private static Bitmap Capture(Rectangle region, IntPtr owner)
    {
        var actual = GetAncestor(WindowFromPoint(new(region.Left + region.Width / 2, region.Top + region.Height / 2)), 2);
        if (actual != owner)
            throw new InvalidOperationException($"Caption capture is restricted to the isolated test window (expected={owner}, actual={actual}, region={region}).");
        var image = new Bitmap(region.Width, region.Height);
        using var graphics = Graphics.FromImage(image); graphics.CopyFromScreen(region.Location, Point.Empty, region.Size);
        return image;
    }
    private static int Difference(Bitmap first, Bitmap next)
    {
        int changed = 0;
        for (int y = 0; y < first.Height; y++) for (int x = 0; x < first.Width; x++)
            if (first.GetPixel(x, y).ToArgb() != next.GetPixel(x, y).ToArgb()) changed++;
        return changed;
    }
    internal static void Run(string root, string mode)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var dispatcher = new Form { Opacity = 0, ShowInTaskbar = false, Size = new(1, 1) };
        Exception? error = null;
        dispatcher.Shown += async (_, _) => { try { await Observe(root, mode); } catch (Exception ex) { error = ex; } finally { dispatcher.Close(); } };
        Application.Run(dispatcher);
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
    private static async Task Observe(string root, string mode)
    {
        string area = Path.Combine(root, "artifacts/verification/v0.9.6"); Directory.CreateDirectory(area);
        Point savedCursor = Cursor.Position;
        var observations = new List<object>();
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ThemeService.Configure(dark);
                using var form = new Form { ClientSize = new(760, 430), TopMost = true, Font = Presentation.TextFont(9.5f),
                    BackColor = DashboardStyle.Ground, StartPosition = FormStartPosition.Manual, Location = new(80, 80), Text = "Isolated caption hover verification" };
                using var picker = new SearchableComboBox { Location = new(24, 24), Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
                var events = new List<string>();
                form.Resize += (_, _) => events.Add($"Owner resize {form.Bounds}");
                picker.Items.AddRange(["近 30 天", "今天", "昨天", "近 7 天", "全部历史", "自定义", "近一个月"]); picker.SelectedIndex = 4;
                form.Controls.Add(picker); form.Show(); form.Activate(); await Task.Delay(250);
                using var probe = new PaintProbe(picker);
                Cursor.Position = picker.PointToScreen(new(20, picker.Height / 2)); await Task.Delay(40);
                picker.OpenPicker(); var popup = picker.ActivePicker!; await Task.Delay(180);
                popup.Closed += (_, e) => events.Add($"Popup closed: {e.CloseReason}, cursor={Cursor.Position}");
                var list = Children(((ToolStripControlHost)popup.Items[0]).Control).OfType<ListBox>().Single();
                var firstRow = list.GetItemRectangle(0);
                Cursor.Position = list.PointToScreen(new(firstRow.Left + 24, firstRow.Top + firstRow.Height / 2)); await Task.Delay(80);
                var region = new Rectangle(picker.PointToScreen(new(8, 4)), new Size(picker.Width - 42, picker.Height - 8));
                using var baseline = Capture(region, form.Handle);
                var currentRow = list.GetItemRectangle(4);
                var currentRegion = new Rectangle(list.PointToScreen(currentRow.Location), currentRow.Size);
                using var selectedBaseline = Capture(currentRegion, popup.Handle);
                int visibleInk = 0;
                for (int y = 0; y < selectedBaseline.Height; y++) for (int x = 0; x < selectedBaseline.Width - 30; x++)
                    if (selectedBaseline.GetPixel(x, y).ToArgb() == DashboardStyle.Ink.ToArgb()) visibleInk++;
                if (visibleInk < 10) throw new InvalidOperationException("The current row must contain fully painted text before hover sampling.");
                int samples = 0, differing = 0, maxChanged = 0, selectionChanges = 0, currentRowChanges = 0;
                picker.SelectedIndexChanged += (_, _) => selectionChanges++;
                var clock = Stopwatch.StartNew();
                for (int sweep = 0; sweep < 6; sweep++) for (int row = 0; row < list.Items.Count; row++)
                {
                    var bounds = list.GetItemRectangle(sweep % 2 == 0 ? row : list.Items.Count - row - 1);
                    Cursor.Position = list.PointToScreen(new(bounds.Left + 24, bounds.Top + bounds.Height / 2));
                    for (int sample = 0; sample < 2; sample++)
                    {
                        await Task.Delay(8); using var frame = Capture(region, form.Handle);
                        int changed = Difference(baseline, frame); samples++; maxChanged = Math.Max(maxChanged, changed);
                        if (changed > 0) { differing++; frame.Save(Path.Combine(area, $"caption-{mode}-{dark}-changed.png")); }
                        try
                        {
                            using var currentFrame = Capture(currentRegion, popup.Handle);
                            if (Difference(selectedBaseline, currentFrame) > 0) currentRowChanges++;
                        }
                        catch
                        {
                            File.WriteAllText(Path.Combine(area, "hover-interruption.json"), JsonSerializer.Serialize(new { dark, sweep, row, samples, popup.Visible, popup.Bounds, formHandle = form.Handle.ToInt64(), events }));
                            throw;
                        }
                    }
                }
                Cursor.Position = list.PointToScreen(new(firstRow.Left + 24, firstRow.Top + firstRow.Height / 2)); await Task.Delay(60);
                var keyboardBounds = list.GetItemRectangle(5);
                var keyboardRegion = new Rectangle(list.PointToScreen(keyboardBounds.Location), keyboardBounds.Size);
                using var idleRow = Capture(keyboardRegion, popup.Handle);
                if (!PostMessage(list.Handle, 0x0100, (IntPtr)Keys.Down, IntPtr.Zero)) throw new InvalidOperationException("Native keyboard input was rejected.");
                await Task.Delay(60);
                using var activeRow = Capture(keyboardRegion, popup.Handle);
                bool keyboardCue = Difference(idleRow, activeRow) > 0;
                var lastRow = list.GetItemRectangle(6);
                Cursor.Position = list.PointToScreen(new(lastRow.Left + 24, lastRow.Top + lastRow.Height / 2)); await Task.Delay(60);
                using var resumedRow = Capture(keyboardRegion, popup.Handle);
                bool keyboardCleared = Difference(idleRow, resumedRow) == 0;
                Cursor.Position = form.PointToScreen(new(700, 400)); await Task.Delay(40);
                Cursor.Position = list.PointToScreen(new(firstRow.Left + 24, firstRow.Top + firstRow.Height / 2)); await Task.Delay(60);
                using (var whole = Capture(new Rectangle(form.Location, form.Size), form.Handle)) whole.Save(Path.Combine(area, $"caption-{mode}-{dark}.png"));
                observations.Add(new { dark, samples, differing, maxChanged, currentRowChanges, probe.NativeItemDraws, selectionChanges, keyboardCue, keyboardCleared, height = picker.Height, elapsedMs = clock.ElapsedMilliseconds });
                if (mode == "fixed" && (differing != 0 || currentRowChanges != 0 || selectionChanges != 0 || picker.SelectedIndex != 4 || !popup.Visible))
                    throw new InvalidOperationException($"Current value changed during hover (dark={dark}, caption={differing}, row={currentRowChanges}, changes={selectionChanges}).");
                if (mode == "fixed" && (!keyboardCue || !keyboardCleared)) throw new InvalidOperationException("Keyboard highlight must appear for navigation and clear when the pointer resumes.");
                popup.Close(); form.Close();
            }
        }
        finally { Cursor.Position = savedCursor; ThemeService.Configure(false); }
        File.WriteAllText(Path.Combine(area, $"caption-hover-{mode}.json"), JsonSerializer.Serialize(new { observations, method = "Actual Application.Run, pointer row sweeps, CopyFromScreen caption crops; no forced repaint or DrawToBitmap." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(observations));
    }
}
