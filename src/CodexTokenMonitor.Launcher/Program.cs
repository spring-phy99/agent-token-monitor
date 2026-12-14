using System.Diagnostics;
using System.Text.Json;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            string root = Root();
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "artifacts", "current-release.json")));
            string relative = manifest.RootElement.GetProperty("executable").GetString() ?? throw new InvalidDataException("Missing release executable.");
            if (Path.IsPathRooted(relative)) throw new InvalidDataException("The release path must be relative.");
            string executable = Path.GetFullPath(Path.Combine(root, relative));
            string artifacts = Path.GetFullPath(Path.Combine(root, "artifacts")) + Path.DirectorySeparatorChar;
            if (!executable.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(executable).Equals("CodexTokenMonitor.exe", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(executable) || !File.Exists(Path.ChangeExtension(executable, ".dll"))
                || executable.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The current release target is invalid.");
            if (args is ["--launcher-info"])
            {
                Console.WriteLine(JsonSerializer.Serialize(new { executable, data = Path.Combine(root, "artifacts", "preview", "data") }));
                return 0;
            }
            bool interactive = Interactive(args);
            var start = new ProcessStartInfo(executable) { UseShellExecute = interactive, CreateNoWindow = !interactive, WorkingDirectory = root,
                RedirectStandardOutput = !interactive, RedirectStandardError = !interactive };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            if (interactive && !args.Contains("--data-dir", StringComparer.Ordinal))
            { start.ArgumentList.Add("--data-dir"); start.ArgumentList.Add(Path.Combine(root, "artifacts", "preview", "data")); }
            using var process = Process.Start(start) ?? throw new IOException("Could not start the monitor.");
            if (interactive) return 0; // No resident launcher or extra UI loop.
            Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput()),
                process.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError())).GetAwaiter().GetResult();
            process.WaitForExit(); return process.ExitCode;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception or ArgumentException)
        { Console.Error.WriteLine("Codex Token Monitor launcher: " + ex.Message); return 1; }
    }
    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "CodexTokenMonitor.slnx")) && Directory.Exists(Path.Combine(folder.FullName, "artifacts"))) return folder.FullName;
        throw new DirectoryNotFoundException("Monitor project root not found.");
    }
    private static bool Interactive(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--session-monitor" or "--speed-monitor") continue;
            if (args[i] is "--data-dir" or "--codex-home" or "--antigravity-home" or "--log") { if (++i >= args.Length) return false; continue; }
            return false;
        }
        return true;
    }
}
