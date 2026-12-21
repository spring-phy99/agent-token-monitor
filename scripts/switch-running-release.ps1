[CmdletBinding()]
param([string]$DataDirectory, [string]$CodexHome)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
if (!$DataDirectory) { $DataDirectory = Join-Path $artifacts 'preview\data' }
$DataDirectory = [IO.Path]::GetFullPath($DataDirectory).TrimEnd('\')
$release = Get-Content -LiteralPath (Join-Path $artifacts 'current-release.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($release.version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
$target = (Resolve-Path -LiteralPath (Join-Path $artifacts "preview-$($release.version)\CodexTokenMonitor.exe")).Path
if ($target -ne [IO.Path]::GetFullPath((Join-Path $root $release.executable)) -or
    [Diagnostics.FileVersionInfo]::GetVersionInfo($target).FileVersion -ne ($release.version + '.0')) {
    throw 'The published application does not match the manifest.'
}

if (!('MonitorReleaseWindow' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class MonitorReleaseWindow {
    delegate bool Visitor(IntPtr h, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visit, IntPtr state);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder text, int count);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int command);
    [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError=true)] static extern bool PostThreadMessage(uint thread, uint message, UIntPtr w, IntPtr l);
    public static bool ExitDashboardLoop(IntPtr dashboard, uint pid) {
        uint owner;
        uint thread = GetWindowThreadProcessId(dashboard, out owner);
        // Program.Main owns the WinForms context in a using block. End its message loop
        // so the context, form and instance lock unwind normally. WM_CLOSE hides to tray.
        return thread != 0 && owner == pid && IsWindowEnabled(dashboard) &&
            PostThreadMessage(thread, 0x0012 /* WM_QUIT */, UIntPtr.Zero, IntPtr.Zero);
    }
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)] static extern IntPtr CommandLineToArgvW(string text, out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
    public static string[] Arguments(string text) {
        int n;
        var ptr = CommandLineToArgvW(text, out n);
        if (ptr == IntPtr.Zero) throw new InvalidOperationException("Cannot read process arguments.");
        try {
            var args = new string[n];
            for (int i=0; i<n; i++) args[i]=Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr, i * IntPtr.Size));
            return args;
        } finally { LocalFree(ptr); }
    }
    public static IntPtr Find(uint pid, string[] titles) {
        var found=IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr unused) {
            uint owner;
            GetWindowThreadProcessId(h, out owner);
            if (owner != pid) return true;
            var text = new StringBuilder(256);
            GetWindowText(h, text, text.Capacity);
            string current = text.ToString();
            foreach (string candidate in titles) {
                if (current == candidate) { found=h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@
}

function Read-InteractiveScope([string[]]$tokens, [string]$directory) {
    $mode = 'dashboard'
    $data = Join-Path $directory 'data'
    $logHome = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.codex' }
    for ($i = 1; $i -lt $tokens.Length; $i++) {
        $flag = $tokens[$i]
        switch -CaseSensitive ($flag) {
            '--speed-monitor' { $mode = 'speed' }
            '--session-monitor' { $mode = 'session' }
            { $_ -cin @('--data-dir', '--codex-home', '--antigravity-home', '--log') } {
                $i++
                if ($i -ge $tokens.Length -or $tokens[$i] -notmatch '^(?:[A-Za-z]:[\\/]|\\\\)') { return }
                if ($flag -eq '--data-dir') { $data = $tokens[$i] }
                if ($flag -eq '--codex-home') { $logHome = $tokens[$i] }
                if ($flag -eq '--log' -and $mode -eq 'dashboard') { $mode = 'session' }
            }
            { $_ -cin @('--wait-pid', '--initial-state') } {
                $i++
                if ($i -ge $tokens.Length) { return }
            }
            default { return } # Collection tasks, smoke tests, captures and other noninteractive launches.
        }
    }
    if ([IO.Path]::GetFullPath($data).TrimEnd('\') -ne $DataDirectory) { return }
    if ($CodexHome -and [IO.Path]::GetFullPath($logHome).TrimEnd('\') -ne [IO.Path]::GetFullPath($CodexHome).TrimEnd('\')) { return }
    return $mode
}

function Start-MonitorWindow([string]$exe, [string]$arguments, [string[]]$titles, [string]$state) {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $exe
    $start.Arguments = $arguments
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $app = [Diagnostics.Process]::Start($start)
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            if ($app.HasExited) { throw "The new window exited before it was ready ($($app.ExitCode))." }
            $handle = [MonitorReleaseWindow]::Find($app.Id, $titles)
            if ($handle -ne [IntPtr]::Zero -and [MonitorReleaseWindow]::IsWindowVisible($handle)) { break }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($handle -eq [IntPtr]::Zero -or ![MonitorReleaseWindow]::IsWindowVisible($handle)) { throw 'The new window did not become ready.' }
        if ($state -eq 'tray') {
            # The dashboard handles the title-bar close action by hiding in the tray.
            if (![MonitorReleaseWindow]::PostMessage($handle, 0x0112, [IntPtr]0xF060, [IntPtr]::Zero)) { throw 'Unable to restore tray mode.' }
            $deadline = [DateTime]::UtcNow.AddSeconds(5)
            while ([MonitorReleaseWindow]::IsWindowVisible($handle) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ($app.HasExited -or [MonitorReleaseWindow]::IsWindowVisible($handle)) { throw 'Tray mode was not restored.' }
        } elseif ($state -eq 'minimized') { [void][MonitorReleaseWindow]::ShowWindowAsync($handle, 6) }
        elseif ($state -eq 'maximized') { [void][MonitorReleaseWindow]::ShowWindowAsync($handle, 3) }
        return $app.Id
    } finally { $app.Dispose() }
}

$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
$folderPattern = '^' + [regex]::Escape($artifacts) + '\\preview-(\d+\.\d+\.\d+)\\CodexTokenMonitor\.exe$'
$windows = Get-CimInstance Win32_Process -Filter "Name='CodexTokenMonitor.exe' AND SessionId=$session" -ErrorAction Stop
$titles = @{
    dashboard = @('Agent Token Monitor · 每日用量', 'Codex Token Monitor · 每日用量')
    session   = @('Agent Token Monitor · 单会话用量', 'Codex Token Monitor · 单会话用量')
    speed     = @('Codex / AG 速度')
}
$switched = 0
foreach ($entry in $windows) {
    if (!$entry.CommandLine -or $entry.ExecutablePath -notmatch $folderPattern) { continue }
    $oldVersion = $Matches[1]
    if ([version]$oldVersion -ge [version]$release.version -or $oldVersion -eq '0.6.6') { continue }
    $tokens = [MonitorReleaseWindow]::Arguments($entry.CommandLine)
    $mode = Read-InteractiveScope $tokens (Split-Path -Parent $entry.ExecutablePath)
    if (!$mode) { continue }
    $title = $titles[$mode]
    $old = Get-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue
    if (!$old) { continue }
    try {
        if ($old.Path -ne $entry.ExecutablePath -or $old.HasExited) { continue }
        $handle = [MonitorReleaseWindow]::Find($old.Id, $title)
        if ($handle -eq [IntPtr]::Zero) {
            if ($mode -eq 'dashboard') {
                # When invoked from a non-interactive/isolated desktop, v0.16.6+ dashboards self-restart on manifest update.
                $autoDeadline = [DateTime]::UtcNow.AddSeconds(10)
                while (!$old.HasExited -and [DateTime]::UtcNow -lt $autoDeadline) { Start-Sleep -Milliseconds 200 }
                if ($old.HasExited) {
                    $spawnDeadline = [DateTime]::UtcNow.AddSeconds(10)
                    $newProc = $null
                    while (!$newProc -and [DateTime]::UtcNow -lt $spawnDeadline) {
                        $newProc = Get-CimInstance Win32_Process -Filter "Name='CodexTokenMonitor.exe' AND SessionId=$session" |
                            Where-Object { $_.ExecutablePath -eq $target -and $_.CommandLine -and
                                (Read-InteractiveScope ([MonitorReleaseWindow]::Arguments($_.CommandLine)) (Split-Path -Parent $_.ExecutablePath)) -eq 'dashboard' } |
                            Select-Object -First 1
                        if (!$newProc) { Start-Sleep -Milliseconds 200 }
                    }
                    if ($newProc) {
                        $switched++
                        Write-Output "$mode $oldVersion (PID $($old.Id)) -> $($release.version) (PID $($newProc.ProcessId)), auto-restart"
                        continue
                    }
                }
            }
            throw "Cannot identify the old $mode window (PID $($old.Id))."
        }
        if (![MonitorReleaseWindow]::IsWindowEnabled($handle)) { throw "The old $mode window has an open dialog. Its process was left running." }
        $state = if ($mode -eq 'dashboard' -and ![MonitorReleaseWindow]::IsWindowVisible($handle)) { 'tray' }
            elseif ([MonitorReleaseWindow]::IsIconic($handle)) { 'minimized' }
            elseif ([MonitorReleaseWindow]::IsZoomed($handle)) { 'maximized' } else { 'visible' }
        # Keep the original Windows quoting for all log/profile arguments while stripping one-shot restart flags.
        $arguments = ($entry.CommandLine -replace '^\s*(?:"[^"]+"|\S+)\s*', '') -replace '(?:^|\s)--(?:wait-pid|initial-state)\s+\S+', ''
        $arguments = $arguments.Trim()
        $requested = if ($mode -eq 'dashboard') { [MonitorReleaseWindow]::ExitDashboardLoop($handle, $old.Id) }
            else { [MonitorReleaseWindow]::PostMessage($handle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
        if (!$requested -or !$old.WaitForExit(20000)) {
            throw "The old $mode window did not exit normally (PID $($old.Id))."
        }
        try {
            $newId = Start-MonitorWindow $target $arguments $title $state
        } catch {
            $launchError = $_
            # A slow new window may still be starting. Only restore the old UI if the replacement is gone.
            $replacement = Get-CimInstance Win32_Process -Filter "Name='CodexTokenMonitor.exe' AND SessionId=$session" |
                Where-Object { $_.ExecutablePath -eq $target -and $_.CommandLine -and
                    (($_.CommandLine -replace '^\s*(?:"[^"]+"|\S+)\s*', '') -ceq $arguments) }
            if (!$replacement) {
                $restored = Start-MonitorWindow $entry.ExecutablePath $arguments $title $state
                Write-Warning "Restored the previous $mode window, PID $restored."
            }
            throw $launchError
        }
        $switched++
        Write-Output "$mode $oldVersion (PID $($old.Id)) -> $($release.version) (PID $newId), $state"
    } finally { $old.Dispose() }
}
if (!$switched) { Write-Output 'No older interactive instance in this data directory.' }
