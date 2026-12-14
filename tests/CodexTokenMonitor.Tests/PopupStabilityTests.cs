using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CodexTokenMonitor;

// Actual interactive-desktop observation: no DrawToBitmap or forced repaint after closing.
internal static class PopupStabilityTests
{
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeInput { public uint Type; public MouseInput Mouse; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, NativeInput[] input, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern UIntPtr GetClassLongPtr(IntPtr window, int index);
    private sealed class BackgroundGrid : Control
    {
        public BackgroundGrid() { DoubleBuffered = true; Dock = DockStyle.Fill; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.FromArgb(244, 246, 249));
            using var fill = new SolidBrush(Color.FromArgb(220, 229, 240));
            for (int y = 0; y < Height; y += 24) for (int x = 0; x < Width; x += 24)
                if ((x / 24 + y / 24) % 2 == 0) e.Graphics.FillRectangle(fill, x, y, 24, 24);
        }
    }
    private static IEnumerable<Control> Descendants(Control owner)
    { foreach (Control child in owner.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private static Bitmap Capture(Rectangle rectangle)
    { var image = new Bitmap(rectangle.Width, rectangle.Height); using var g = Graphics.FromImage(image); g.CopyFromScreen(rectangle.Location, Point.Empty, rectangle.Size); return image; }
    private static int Difference(Bitmap first, Bitmap second)
    {
        int changed = 0;
        for (int y = 0; y < first.Height; y++) for (int x = 0; x < first.Width; x++)
        { if (first.GetPixel(x, y).ToArgb() != second.GetPixel(x, y).ToArgb()) changed++; }
        return changed;
    }
    private static bool GridReady(Bitmap image)
    {
        int light = 0, dark = 0;
        var pixels = image.LockBits(new Rectangle(Point.Empty, image.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            byte[] data = new byte[pixels.Stride * image.Height]; Marshal.Copy(pixels.Scan0, data, 0, data.Length);
            for (int y = 0; y < image.Height; y++) for (int x = 0; x < image.Width; x++)
            {
                int i = y * pixels.Stride + x * 4;
                if (data[i] == 249 && data[i + 1] == 246 && data[i + 2] == 244) light++;
                else if (data[i] == 240 && data[i + 1] == 229 && data[i + 2] == 220) dark++;
                else return false;
            }
        }
        finally { image.UnlockBits(pixels); }
        return light > 20 && dark > 20;
    }
    public static void Run(string root, string mode)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var dispatcher = new Form { Size = new Size(1, 1), Opacity = 0, ShowInTaskbar = false };
        Exception? failure = null;
        dispatcher.Shown += async (_, _) => { try { await Observe(root, mode); } catch (Exception e) { failure = e; } finally { dispatcher.Close(); } };
        Application.Run(dispatcher);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    private static async Task Observe(string root, string mode)
    {
        bool final = mode != "before"; int checks = 0;
        void Check(bool value, string reason) { checks++; if (!value) throw new InvalidOperationException("Popup stability: " + reason); }
        bool? savedPolicy = UiMotion.TestEnabled; bool savedKeyboard = UiMotion.InputIsKeyboard; Point savedCursor = Cursor.Position;
        UiMotion.TestEnabled = true; UiMotion.InputIsKeyboard = false;
        string folder = Path.Combine(root, mode == "details" ? "artifacts/verification/v0.9.6" : "artifacts/verification/v0.9.2"); Directory.CreateDirectory(folder);
        try
        {
            using var form = new Form { ClientSize = new Size(820, 480), StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.None,
                Font = Presentation.TextFont(9.5f), TopMost = true, Text = "Isolated popup desktop verification" };
            var work = Screen.PrimaryScreen!.WorkingArea; form.Location = new Point(work.Left + 40, work.Top + 40);
            form.Controls.Add(new BackgroundGrid());
            using var picker = new SearchableComboBox { Width = 220, Location = new Point(28, 28), DropDownWidth = 900, DropDownStyle = ComboBoxStyle.DropDownList };
            picker.Items.AddRange(Enumerable.Range(0, 76).Select(i => (object)(i == 0 ? "全部项目" : $"项目 {i:00} · 很长的实验与会话工作目录 D:\\synthetic\\project-{i:00}")).ToArray()); picker.SelectedIndex = 0;
            form.Controls.Add(picker); picker.BringToFront(); form.Show(); form.Activate(); await Task.Delay(180);
            Cursor.Position = form.PointToScreen(new Point(790, 440));
            var crop = new Rectangle(form.PointToScreen(new Point(20, 64)), new Size(730, 340));
            var readyClock = Stopwatch.StartNew(); bool ready;
            do { using var frame = Capture(crop); ready = GridReady(frame); if (!ready) await Task.Delay(30); } while (!ready && readyClock.ElapsedMilliseconds < 2000);
            Check(ready, "Desktop baseline is the fully painted opaque synthetic grid, not an OS show-animation blend or another app");
            using var background = Capture(crop); background.Save(Path.Combine(folder, $"popup-{mode}-background.png"));
            picker.OpenPicker(); var popup = picker.ActivePicker!;
            int opens = 1, closes = 0, closeGeometryChanges = 0, openedBoundsChanges = 0;
            popup.Opened += (_, _) => opens++;
            popup.Closed += (_, _) => closes++;
            bool closingObservation = false;
            popup.Closing += (_, _) => closingObservation = true;
            popup.VisibleChanged += (_, _) => { if (popup.Visible) closingObservation = false; };
            popup.LocationChanged += (_, _) => { if (closingObservation) closeGeometryChanges++; else if (popup.Visible) openedBoundsChanges++; };
            popup.SizeChanged += (_, _) => { if (closingObservation) closeGeometryChanges++; else if (popup.Visible) openedBoundsChanges++; };
            var first = new { popup.Width, popup.Height, popup.Opacity, popup.AllowTransparency, popup.DropShadowEnabled,
                layered = (GetWindowLongPtr(popup.Handle, -20).ToInt64() & 0x80000) != 0, shadowClass = (GetClassLongPtr(popup.Handle, -26).ToUInt64() & 0x20000) != 0 };
            await Task.Delay(35); using (var opening = Capture(crop)) opening.Save(Path.Combine(folder, $"popup-{mode}-opening.png"));
            popup.Close(); await Task.Delay(100);
            using var closed = Capture(crop); closed.Save(Path.Combine(folder, $"popup-{mode}-closed.png")); int firstResidual = Difference(background, closed);
            form.Activate(); picker.Focus(); await Task.Delay(30);
            if (GetForegroundWindow() != form.Handle)
            {
                Point activation = form.PointToScreen(new Point(790, 440));
                Check(GetAncestor(WindowFromPoint(activation), 2) == form.Handle, "The activation click belongs to the isolated empty background");
                var desktop = SystemInformation.VirtualScreen;
                int x = (int)((activation.X - desktop.Left) * 65535d / (desktop.Width - 1));
                int y = (int)((activation.Y - desktop.Top) * 65535d / (desktop.Height - 1));
                NativeInput[] input = [new() { Mouse = new() { X = x, Y = y, Flags = 0xC003 } }, new() { Mouse = new() { X = x, Y = y, Flags = 0xC005 } }];
                Check(SendInput(2, input, Marshal.SizeOf<NativeInput>()) == 2, "One atomic input batch activates only the isolated owner background");
                await Task.Delay(30);
            }
            Check(GetForegroundWindow() == form.Handle, "The rapid-click sequence begins with its test owner in the foreground");
            // Queued mouse messages exercise ToolStrip's menu filter, unlike SendMessage.
            // Target this HWND directly so an external pointer move cannot click another app.
            Point anchorPoint = picker.PointToScreen(new Point(picker.Width / 2, picker.Height / 2));
            int beforeClicksOpen = opens, beforeClicksClose = closes;
            for (int i = 0; i < 24; i++)
            {
                Check(GetAncestor(WindowFromPoint(anchorPoint), 2) == form.Handle, "Rapid input remains scoped to the isolated owner");
                Cursor.Position = anchorPoint;
                IntPtr point = (IntPtr)((picker.Height / 2 << 16) | picker.Width / 2);
                Check(PostMessage(picker.Handle, 0x0201, (IntPtr)1, point) && PostMessage(picker.Handle, 0x0202, IntPtr.Zero, point), "Native mouse messages target only the test selector HWND");
                await Task.Delay(12);
            }
            bool visibleAfterEvenClicks = popup.Visible;
            if (popup.Visible) popup.Close(); await Task.Delay(100);
            using var rapidClosed = Capture(crop); rapidClosed.Save(Path.Combine(folder, $"popup-{mode}-rapid-closed.png")); int rapidResidual = Difference(background, rapidClosed);
            Check(ReferenceEquals(popup, picker.ActivePicker) && !popup.IsDisposed && !picker.DroppedDown, "Rapid real input retains one custom popup without a native-list escape");
            Check(!IsWindowVisible(popup.Handle) && UiMotion.ActiveTransitions == 0, "Closing leaves no visible popup or active reveal timer");
            var observation = new { mode, triggerWidth = picker.Width, dpi = picker.DeviceDpi, first, firstResidualSamples = firstResidual, rapidResidualSamples = rapidResidual,
                closeGeometryChanges, openedBoundsChanges, comparedPixels = crop.Width * crop.Height, pixelStride = 1, exactRgbaComparison = true,
                queuedAnchorClicks = 24, opensDuringClicks = opens - beforeClicksOpen, closesDuringClicks = closes - beforeClicksClose, visibleAfterEvenClicks,
                methodology = "Real Application.Run and HWND-scoped queued mouse messages passing the native menu filter on an interactive desktop. Screen crops compare a fully painted static checkerboard before/after popup; no Refresh, DrawToBitmap, DwmFlush or forced parent paint is used after close." };
            string record = JsonSerializer.Serialize(observation, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(folder, $"popup-{mode}.json"), record);
            File.WriteAllText(Path.Combine(folder, $"popup-{mode}-{DateTime.Now:HHmmssfff}.json"), record);
            if (final)
            {
                Check(first.Width == picker.Width, "Popup width follows actual trigger pixels rather than DropDownWidth or DPI inflation");
                Check(!first.DropShadowEnabled && !first.shadowClass && !first.AllowTransparency && !first.layered && first.Opacity == 1, "Popup uses a fixed opaque native window without a separate shadow/layered surface");
                Check(closeGeometryChanges == 0 && openedBoundsChanges == 0, "Opening/closing never animates or mutates HWND geometry while menu messages unwind");
                Check(!visibleAfterEvenClicks && opens - beforeClicksOpen == 12, "Twenty-four rapid clicks toggle exactly twelve openings and closings");
                Check(firstResidual == 0 && rapidResidual == 0, $"Actual desktop pixels restore without border/shadow residue ({firstResidual}/{rapidResidual} changed samples)");
                picker.OpenPicker(); await Task.Delay(40);
                using (var shown = Capture(new Rectangle(form.Location, form.Size))) shown.Save(Path.Combine(folder, "popup-final-desktop.png"));
                var panel = ((ToolStripControlHost)popup.Items[0]).Control; var input = Descendants(panel).OfType<TextBox>().Single(); var list = Descendants(panel).OfType<ListBox>().Single();
                Check(input.PlaceholderText == "搜索" && !list.HorizontalScrollbar && list.ItemHeight <= 28 * picker.DeviceDpi / 96f, "Compact search/list avoids a permanent instructions row and horizontal whitespace");
                Check(!Descendants(panel).OfType<Label>().Any(l => l.Visible && (l.Text.Contains("Enter") || l.Text.Contains("Esc"))), "Routine keyboard instructions do not occupy popup space");
                input.Text = "no matching project";
                Check(list.Items.Count == 0 && Descendants(panel).OfType<Label>().Any(l => l.Visible && l.Text.Contains("没有匹配")), "No-result search keeps a short visible recovery message");
                picker.Dispose(); Check(popup.IsDisposed && UiMotion.ActiveTransitions == 0, "Disposing an open owner releases the popup and all timers");
            }
            form.Close();
        }
        finally { Cursor.Position = savedCursor; UiMotion.TestEnabled = savedPolicy; UiMotion.InputIsKeyboard = savedKeyboard; }
        Console.WriteLine($"PASS: {checks} popup stability assertions; popup-{mode}.json and actual desktop captures written.");
    }
}
