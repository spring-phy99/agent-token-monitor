using System.Diagnostics;
using System.Text.Json;

namespace CodexTokenMonitor;

internal readonly record struct ReleaseCandidate(Version Version, string ExecutablePath, string RootDirectory);

internal static class ReleaseHandoff
{
    internal const string WaitPidArg = "--wait-pid";
    internal const string InitialStateArg = "--initial-state";

    internal static bool TryLocateFormalReleaseContext(
        string? processPath,
        string dataDirectory,
        out string rootDirectory,
        out string manifestPath,
        out Version currentVersion)
    {
        rootDirectory = "";
        manifestPath = "";
        currentVersion = new Version(0, 0, 0);

        if (string.IsNullOrWhiteSpace(processPath)) return false;
        string fullExe;
        try { fullExe = Path.GetFullPath(processPath); }
        catch (Exception) { return false; }

        if (!Path.GetFileName(fullExe).Equals("CodexTokenMonitor.exe", StringComparison.OrdinalIgnoreCase))
            return false;

        string? releaseDir = Path.GetDirectoryName(fullExe);
        string? artifactsDir = releaseDir is null ? null : Path.GetDirectoryName(releaseDir);
        string? rootDir = artifactsDir is null ? null : Path.GetDirectoryName(artifactsDir);
        if (releaseDir is null || artifactsDir is null || rootDir is null) return false;
        if (!Path.GetFileName(artifactsDir).Equals("artifacts", StringComparison.OrdinalIgnoreCase)) return false;

        string folderName = Path.GetFileName(releaseDir);
        if (!folderName.StartsWith("preview-", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Version.TryParse(folderName["preview-".Length..], out Version? folderVer)) return false;

        string candidateManifest = Path.Combine(artifactsDir, "current-release.json");
        if (!File.Exists(candidateManifest)) return false;

        // Only auto-handoff the user's real formal data directory so isolated test fixtures remain deterministic.
        string formalData = Path.GetFullPath(Path.Combine(artifactsDir, "preview", "data")).TrimEnd(Path.DirectorySeparatorChar);
        string activeData;
        try { activeData = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar); }
        catch (Exception) { return false; }
        if (!activeData.Equals(formalData, StringComparison.OrdinalIgnoreCase)) return false;

        var asmVer = typeof(ReleaseHandoff).Assembly.GetName().Version;
        currentVersion = asmVer is not null ? new Version(asmVer.Major, asmVer.Minor, Math.Max(0, asmVer.Build)) : folderVer;
        rootDirectory = rootDir;
        manifestPath = candidateManifest;
        return true;
    }

    internal static bool TryResolveNewerRelease(
        string rootDirectory,
        string manifestPath,
        Version currentVersion,
        string? currentExecutablePath,
        out ReleaseCandidate candidate)
    {
        candidate = default;
        if (!File.Exists(manifestPath)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            var root = doc.RootElement;
            if (!root.TryGetProperty("version", out var versionProp) || !root.TryGetProperty("executable", out var exeProp))
                return false;
            string? versionText = versionProp.GetString();
            string? relative = exeProp.GetString();
            if (string.IsNullOrWhiteSpace(versionText) || string.IsNullOrWhiteSpace(relative)) return false;
            if (!Version.TryParse(versionText, out Version? targetVersion) || targetVersion <= currentVersion) return false;
            if (Path.IsPathRooted(relative)) return false;

            string artifactsDir = Path.GetFullPath(Path.Combine(rootDirectory, "artifacts")) + Path.DirectorySeparatorChar;
            string executable = Path.GetFullPath(Path.Combine(rootDirectory, relative));
            if (!executable.StartsWith(artifactsDir, StringComparison.OrdinalIgnoreCase)) return false;
            if (!Path.GetFileName(executable).Equals("CodexTokenMonitor.exe", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrWhiteSpace(currentExecutablePath)
                && executable.Equals(Path.GetFullPath(currentExecutablePath), StringComparison.OrdinalIgnoreCase))
                return false;
            if (!File.Exists(executable) || !File.Exists(Path.ChangeExtension(executable, ".dll"))) return false;

            string? fileVersion = FileVersionInfo.GetVersionInfo(executable).FileVersion;
            if (!string.Equals(fileVersion, targetVersion.ToString(3) + ".0", StringComparison.Ordinal)) return false;

            candidate = new ReleaseCandidate(targetVersion, executable, rootDirectory);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    internal static string[] BuildHandoffArguments(IEnumerable<string> existingArgs, int currentPid, string initialState)
    {
        var result = new List<string>();
        using var enumerator = existingArgs.GetEnumerator();
        while (enumerator.MoveNext())
        {
            string arg = enumerator.Current;
            if (arg is WaitPidArg or InitialStateArg)
            {
                enumerator.MoveNext();
                continue;
            }
            result.Add(arg);
        }
        result.Add(WaitPidArg);
        result.Add(currentPid.ToString());
        result.Add(InitialStateArg);
        result.Add(initialState);
        return result.ToArray();
    }

    internal static string CaptureWindowState(Form window)
    {
        if (!window.Visible) return "tray";
        if (window.WindowState == FormWindowState.Minimized) return "minimized";
        if (window.WindowState == FormWindowState.Maximized) return "maximized";
        return "visible";
    }

    internal static void WaitForPreviousProcess(int? waitPid)
    {
        if (waitPid is not > 0 || waitPid.Value == Environment.ProcessId) return;
        try
        {
            using var previous = Process.GetProcessById(waitPid.Value);
            previous.WaitForExit(15_000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already exited or inaccessible.
        }
    }
}

internal sealed class ReleaseManifestWatcher : IDisposable
{
    private readonly string rootDirectory;
    private readonly string manifestPath;
    private readonly Version currentVersion;
    private readonly string? currentExecutablePath;
    private readonly Func<ReleaseCandidate, bool> onNewerRelease;
    private readonly System.Windows.Forms.Timer pollTimer;
    private DateTime lastWriteUtc = DateTime.MinValue;
    private bool pendingRetry;
    private bool disposed;
    private bool triggered;

    public ReleaseManifestWatcher(
        string rootDirectory,
        string manifestPath,
        Version currentVersion,
        string? currentExecutablePath,
        Func<ReleaseCandidate, bool> onNewerRelease)
    {
        this.rootDirectory = rootDirectory;
        this.manifestPath = manifestPath;
        this.currentVersion = currentVersion;
        this.currentExecutablePath = currentExecutablePath;
        this.onNewerRelease = onNewerRelease;

        pollTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        pollTimer.Tick += (_, _) => CheckNow();
        pollTimer.Start();
    }

    internal void CheckNow()
    {
        if (disposed || triggered) return;
        DateTime writeUtc;
        try
        {
            if (!File.Exists(manifestPath)) return;
            writeUtc = File.GetLastWriteTimeUtc(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (!pendingRetry && writeUtc == lastWriteUtc) return;
        lastWriteUtc = writeUtc;

        if (!ReleaseHandoff.TryResolveNewerRelease(rootDirectory, manifestPath, currentVersion, currentExecutablePath, out var candidate))
        {
            pendingRetry = false;
            return;
        }
        if (onNewerRelease(candidate))
        {
            triggered = true;
            pendingRetry = false;
            pollTimer.Stop();
        }
        else
        {
            // Deferred (e.g., modal dialog currently open): retry cleanly on next tick.
            pendingRetry = true;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pollTimer.Stop();
        pollTimer.Dispose();
    }
}
