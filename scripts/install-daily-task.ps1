[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$CodexHome,
    [Parameter(Mandatory=$true)][string]$DataDirectory,
    [string]$At,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
$taskExe = [IO.Path]::GetFullPath($Executable)
# Prefer the fixed entry when installed in this project; portable standalone copies
# keep their explicit executable. Future updates then need no daily-action rewrite.
for($candidate = [IO.DirectoryInfo](Split-Path -Parent $taskExe); $null -ne $candidate; $candidate = $candidate.Parent) {
    $stable = Join-Path $candidate.FullName 'artifacts\launcher\CodexTokenMonitor.exe'
    if ((Test-Path -LiteralPath (Join-Path $candidate.FullName 'CodexTokenMonitor.slnx') -PathType Leaf) -and (Test-Path -LiteralPath $stable -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $candidate.FullName 'artifacts\current-release.json') -PathType Leaf)) { $taskExe = $stable; break }
}
$taskData = [IO.Path]::GetFullPath($DataDirectory)
$hashBytes = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($taskData.ToUpperInvariant()))
$suffix = ([BitConverter]::ToString($hashBytes)).Replace('-', '').Substring(0, 10)
$taskName = "CodexTokenMonitor-Daily-$suffix"
if ($Remove) {
    $existing = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if ($existing) { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false }
    Write-Output "Disabled $taskName"
    exit 0
}
if (!(Test-Path -LiteralPath $taskExe -PathType Leaf)) { throw 'Monitor executable does not exist.' }
if ($At -notmatch '^([01]\d|2[0-3]):[0-5]\d$') { throw 'Time must use HH:mm.' }
foreach ($value in @($taskData, $CodexHome)) { if ($value.Contains('"') -or $value.Contains("`r") -or $value.Contains("`n")) { throw 'Unsupported characters in path.' } }
$arguments = '--collect --codex-home "{0}" --data-dir "{1}"' -f $CodexHome, $taskData
$action = New-ScheduledTaskAction -Execute $taskExe -Argument $arguments -WorkingDirectory (Split-Path -Parent $taskExe)
$trigger = New-ScheduledTaskTrigger -Daily -At ([datetime]::ParseExact($At, 'HH:mm', [Globalization.CultureInfo]::InvariantCulture))
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Description 'Local Codex usage indexing; no API or model calls.' -Force | Out-Null
Write-Output "Enabled $taskName at $At local time."
