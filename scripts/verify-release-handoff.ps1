[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$manifest = Get-Content -LiteralPath (Join-Path $artifacts 'current-release.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$currentVersion = [version]$manifest.version
$currentExe = (Resolve-Path -LiteralPath (Join-Path $root $manifest.executable)).Path
$previous = Get-ChildItem -LiteralPath $artifacts -Directory | Where-Object {
    $_.Name -match '^preview-(\d+\.\d+\.\d+)$' -and [version]$Matches[1] -lt $currentVersion -and
        $_.Name -ne 'preview-0.6.6' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'CodexTokenMonitor.exe'))
} | Sort-Object { [version]$_.Name.Substring(8) } -Descending | Select-Object -First 1
if (!$previous) { throw 'No previous application release available for this test.' }
$oldExe = Join-Path $previous.FullName 'CodexTokenMonitor.exe'
$handoff = Join-Path $PSScriptRoot 'switch-running-release.ps1'
$testRoot = (Resolve-Path -LiteralPath (Join-Path $artifacts 'tests')).Path
$area = Join-Path $testRoot ('handoff-' + [Guid]::NewGuid().ToString('N'))
$scope = @{ DataDirectory = (Join-Path $area 'data fixture'); CodexHome = (Join-Path $area 'home fixture') }
$agHome = Join-Path $area 'ag fixture'
$session = (Get-Process -Id $PID).SessionId

if (-not ('MonitorHandoffFixtureWindow' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class MonitorHandoffFixtureWindow {
    private delegate bool Visit(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int length);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint message, UIntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    public static IntPtr Dashboard(int pid) {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr state) {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner != pid) return true;
            var title = new StringBuilder(128);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString() != "Codex Token Monitor \u00b7 \u6bcf\u65e5\u7528\u91cf") return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
'@
}
function Get-FixtureProcess {
    Get-CimInstance Win32_Process -Filter "Name='CodexTokenMonitor.exe' AND SessionId=$session" | Where-Object {
        ($_.ExecutablePath -eq $oldExe -or $_.ExecutablePath -eq $currentExe) -and
        $_.CommandLine -and $_.CommandLine.Contains($area + '\')
    }
}
function Wait-For([scriptblock]$condition, [string]$failure) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $condition)) {
        if ($clock.Elapsed.TotalSeconds -ge 15) { throw $failure }
        Start-Sleep -Milliseconds 150
    }
}

try {
    [IO.Directory]::CreateDirectory((Join-Path $scope.CodexHome 'sessions')) | Out-Null
    [IO.Directory]::CreateDirectory($scope.DataDirectory) | Out-Null
    [IO.Directory]::CreateDirectory($agHome) | Out-Null
    & $handoff @scope
    if (@(Get-FixtureProcess).Count -ne 0) { throw 'A closed dashboard was started.' }

    $arguments = '--data-dir "{0}" --codex-home "{1}" --antigravity-home "{2}"' -f $scope.DataDirectory, $scope.CodexHome, $agHome
    $old = Start-Process -FilePath $oldExe -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru
    Wait-For { [MonitorHandoffFixtureWindow]::Dashboard($old.Id) -ne [IntPtr]::Zero } 'Previous fixture dashboard never opened.'
    $hwnd = [MonitorHandoffFixtureWindow]::Dashboard($old.Id)
    if ([MonitorHandoffFixtureWindow]::IsWindowVisible($hwnd)) {
        if (-not [MonitorHandoffFixtureWindow]::PostMessage($hwnd, 0x0112, [UIntPtr]0xf060, [IntPtr]::Zero)) { throw 'Could not send title-bar Close to the fixture.' }
    }
    Wait-For { -not [MonitorHandoffFixtureWindow]::IsWindowVisible($hwnd) } 'Previous dashboard did not hide in the tray.'
    if ($old.HasExited) { throw 'Previous dashboard exited instead of staying in the tray.' }

    & $handoff @scope
    Wait-For {
        $candidates = @(Get-FixtureProcess)
        $old.HasExited -and $candidates.Count -eq 1 -and $candidates[0].ExecutablePath -eq $currentExe -and
            [MonitorHandoffFixtureWindow]::Dashboard($candidates[0].ProcessId) -ne [IntPtr]::Zero
    } 'Previous dashboard was not replaced with one current fixture dashboard.'
    if ($old.ExitCode -ne 0) { throw "Previous fixture dashboard did not exit cleanly (exit code $($old.ExitCode))." }
    $replacement = @(Get-FixtureProcess)[0]
    $replacementWindow = [MonitorHandoffFixtureWindow]::Dashboard($replacement.ProcessId)
    if ([MonitorHandoffFixtureWindow]::IsWindowVisible($replacementWindow)) { throw 'Replacement did not preserve tray state.' }
    foreach ($option in @(@('--data-dir',$scope.DataDirectory), @('--codex-home',$scope.CodexHome), @('--antigravity-home',$agHome))) {
        $value = [Regex]::Escape($option[1])
        if ($replacement.CommandLine -notmatch ('(?:^|\s)"?' + $option[0] + '"?\s+"' + $value + '"(?:\s|$)')) {
            throw "Replacement did not retain $($option[0])."
        }
    }
    & $handoff @scope
    $unchanged = @(Get-FixtureProcess)
    if ($unchanged.Count -ne 1 -or $unchanged[0].ProcessId -ne $replacement.ProcessId) { throw 'An up-to-date dashboard was restarted.' }
    Write-Output 'PASS: closed stays closed; tray dashboard changes release with its original directories; repeated handoff keeps the same process.'
}
finally {
    foreach ($item in @(Get-FixtureProcess)) {
        $process = Get-Process -Id $item.ProcessId -ErrorAction SilentlyContinue
        if (!$process) { continue }
        try {
            # Pin the process handle and recheck the unique fixture arguments before cleanup.
            $null = $process.Handle
            if (!(Get-FixtureProcess | Where-Object ProcessId -eq $process.Id)) { continue }
            $handle = [MonitorHandoffFixtureWindow]::Dashboard($process.Id)
            if ($handle -ne [IntPtr]::Zero) { $null = [MonitorHandoffFixtureWindow]::PostMessage($handle, 0x0010, [UIntPtr]::Zero, [IntPtr]::Zero) }
            if (!$process.WaitForExit(3000)) { $process.Kill(); $process.WaitForExit() }
        } finally { $process.Dispose() }
    }
    if (Test-Path -LiteralPath $area) {
        $resolved = (Resolve-Path -LiteralPath $area).Path
        if ($resolved -ne $area -or (Split-Path -Parent $resolved) -ne $testRoot -or
            (Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected fixture directory.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
