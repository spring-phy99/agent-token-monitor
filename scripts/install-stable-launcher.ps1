[CmdletBinding()]
param([Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$application = Join-Path $artifacts ("preview-$Version\CodexTokenMonitor.exe")
$payload = Join-Path $artifacts 'launcher-build'
if (-not (Test-Path -LiteralPath $application -PathType Leaf)) { throw 'Publish the application before installing the launcher.' }
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($application).FileVersion -ne ($Version+'.0')) { throw 'The published executable does not match the requested version.' }
$source = Join-Path $payload 'CodexTokenMonitor.Launcher.exe'
if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Publish the launcher before installation.' }
$destination = Join-Path $artifacts 'launcher'
[IO.Directory]::CreateDirectory($destination) | Out-Null
$brandIcon = Join-Path $root 'assets\app-icon.ico'
$iconDestination = Join-Path $artifacts 'branding\codex-token-monitor.ico'
if(Test-Path -LiteralPath $brandIcon -PathType Leaf){
    [IO.Directory]::CreateDirectory((Split-Path -Parent $iconDestination)) | Out-Null
    Copy-Item -LiteralPath $brandIcon -Destination $iconDestination -Force
}
function Copy-LauncherPayload([string]$target) {
    foreach($suffix in @('.dll','.deps.json','.runtimeconfig.json')) {
        Copy-Item -LiteralPath (Join-Path $payload ('CodexTokenMonitor.Launcher'+$suffix)) -Destination (Join-Path $target ('CodexTokenMonitor.Launcher'+$suffix)) -Force
    }
    Copy-Item -LiteralPath $source -Destination (Join-Path $target 'CodexTokenMonitor.exe') -Force
}
Copy-LauncherPayload $destination
$manifestPath = Join-Path $artifacts 'current-release.json'
$manifest = [ordered]@{version=$Version;executable="artifacts/preview-$Version/CodexTokenMonitor.exe";updatedAtUtc=[DateTimeOffset]::UtcNow.ToString('o')}
[IO.File]::WriteAllText($manifestPath+'.tmp',($manifest | ConvertTo-Json),(New-Object Text.UTF8Encoding($false)))
Move-Item -LiteralPath ($manifestPath+'.tmp') -Destination $manifestPath -Force
# Windows still resolves the cached Start entry to this exact legacy path.
# Leave its old DLLs intact; back up its original entry and replace only the apphost.
$legacyFolder = Join-Path $artifacts 'preview-0.6.6'
$legacy = Join-Path $legacyFolder 'CodexTokenMonitor.exe'
$backup = $null
$previousEntryBackup = $null
$priorReport = Join-Path $artifacts 'verification\startup-fix\entry-installation.json'
if(Test-Path -LiteralPath $priorReport){$backup=(Get-Content -LiteralPath $priorReport -Raw -Encoding UTF8 | ConvertFrom-Json).legacyOriginalBackup}
if (Test-Path -LiteralPath $legacy -PathType Leaf) {
    if ((Get-Item -LiteralPath $legacyFolder).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing to modify a redirected legacy directory.' }
    $legacyHash = (Get-FileHash -LiteralPath $legacy -Algorithm SHA256).Hash
    $relayHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    if ($legacyHash -ne $relayHash) {
        $backupFolder = Join-Path $artifacts ('backups\legacy-entry-'+[DateTimeOffset]::UtcNow.ToString('yyyyMMddTHHmmssfffZ'))
        [IO.Directory]::CreateDirectory($backupFolder) | Out-Null
        $previousEntryBackup = Join-Path $backupFolder 'CodexTokenMonitor-before-update.exe'
        Copy-Item -LiteralPath $legacy -Destination $previousEntryBackup
        if((Get-FileHash -LiteralPath $previousEntryBackup -Algorithm SHA256).Hash -ne $legacyHash){throw 'Legacy entry backup verification failed.'}
        if(-not $backup -or -not(Test-Path -LiteralPath $backup -PathType Leaf)){$backup=$previousEntryBackup}
    }
    Copy-LauncherPayload $legacyFolder
    if((Get-FileHash -LiteralPath $legacy -Algorithm SHA256).Hash -ne $relayHash){throw 'Legacy forwarding entry verification failed.'}
}
$report = [ordered]@{version=$Version;stableEntry=(Join-Path $destination 'CodexTokenMonitor.exe');manifest=$manifestPath;legacyRelay=$legacy;legacyOriginalBackup=$backup;legacyPreviousEntryBackup=$previousEntryBackup;icon=$iconDestination;originalLogsModified=$false}
$verification = Join-Path $artifacts 'verification\startup-fix'
[IO.Directory]::CreateDirectory($verification) | Out-Null
$report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $verification 'entry-installation.json') -Encoding UTF8
& (Join-Path $PSScriptRoot 'switch-running-release.ps1') | Out-Host
$report | ConvertTo-Json
