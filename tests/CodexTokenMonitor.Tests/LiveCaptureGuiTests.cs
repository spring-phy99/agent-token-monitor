using System.Net;
using System.Net.Sockets;
using CodexTokenMonitor;
using CodexTokenMonitor.History;
using CodexTokenMonitor.Telemetry;

internal static class LiveCaptureGuiTests
{
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    public static void Run(string root)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        int checks = 0;
        void Check(bool yes, string why) { checks++; if (!yes) throw new InvalidOperationException("Live GUI: " + why); }
        string data = Path.Combine(root, "artifacts/tests/live-gui-" + Guid.NewGuid().ToString("N"));
        using (var store = new UsageStore(data)) store.AppendRealtime(OtelUsageParser.Parse(LiveCaptureTests.Packet(LiveCaptureTests.Record())));
        var temporary = new TcpListener(IPAddress.Loopback, 0); temporary.Start(); int port = ((IPEndPoint)temporary.LocalEndpoint).Port; temporary.Stop();
        using var window = new LiveCaptureDialog(data, new() { LiveCapturePort = port }); window.Show();
        var controls = Descendants(window).ToArray(); var grid = controls.OfType<DataGridView>().Single();
        Check(grid.Rows.Count == 1 && Convert.ToDecimal(grid.Rows[0].Cells[3].Value) == 1100, "Captured side conversation remains visible after it has no source log");
        Check(Convert.ToString(grid.Rows[0].Cells[4].Value) == "" && !grid.Columns[4].ReadOnly, "Unknown project stays empty and is explicitly assignable");
        grid.Rows[0].Cells[4].Value = @"D:\assigned-project"; controls.OfType<Button>().Single(b => b.Text == "保存项目归属").PerformClick();
        using (var store = new UsageStore(data)) Check(store.ReadAll().Single().Project == @"D:\assigned-project", "Native save action persists only project metadata");
        string captures = Path.Combine(root, "artifacts/verification/v0.6.8"); Directory.CreateDirectory(captures);
        foreach (var size in new[] { new Size(780, 480), new Size(940, 620) })
        {
            window.ClientSize = size; Application.DoEvents(); window.Refresh();
            foreach (var button in controls.OfType<Button>()) Check(window.RectangleToClient(button.RectangleToScreen(button.ClientRectangle)).Bottom <= window.ClientSize.Height, "Capture actions fit at " + size.Width);
            using var bitmap = new Bitmap(window.Width, window.Height); window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size)); bitmap.Save(Path.Combine(captures, "live-capture-" + size.Width + ".png"));
        }
        window.Close(); Application.DoEvents();
        Console.WriteLine($"PASS: {checks} live-capture GUI assertions (retained side sessions, honest unknown projects, assignment and compact/wide layouts).");
    }
}
