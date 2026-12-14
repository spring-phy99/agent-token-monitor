[CmdletBinding()]
param([switch]$PinToStart)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$launcherText = Get-Content -LiteralPath (Join-Path $projectRoot '打开每日统计.cmd') -Raw
$executableMatch = [regex]::Match($launcherText, '%~dp0(?<path>[^"\r\n]*CodexTokenMonitor\.exe)')
$dataMatch = [regex]::Match($launcherText, '--data-dir\s+"%~dp0(?<path>[^"\r\n]+)"')
if (-not $executableMatch.Success -or -not $dataMatch.Success) { throw 'Cannot resolve the existing dashboard launcher.' }
$executable = [IO.Path]::GetFullPath((Join-Path $projectRoot $executableMatch.Groups['path'].Value))
$dataDirectory = [IO.Path]::GetFullPath((Join-Path $projectRoot $dataMatch.Groups['path'].Value))
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw "Application not found: $executable" }

$name = 'Codex Token Monitor'
$programs = [Environment]::GetFolderPath('Programs')
if (-not $programs) { throw 'The current user Start Menu Programs folder is unavailable.' }
$menuLink = Join-Path $programs ($name + '.lnk')
$projectLink = Join-Path $projectRoot ($name + '.lnk')
$iconFile = Join-Path $projectRoot 'artifacts\branding\codex-token-monitor.ico'
if(Test-Path -LiteralPath $iconFile -PathType Leaf){
    # Start can retain a bitmap even after the icon contents at the old path change.
    # Give a changed image a new resource path without touching the system icon cache.
    $iconHash = (Get-FileHash -LiteralPath $iconFile -Algorithm SHA256).Hash.Substring(0,12).ToLowerInvariant()
    $versionedIcon = Join-Path (Split-Path -Parent $iconFile) ('codex-token-monitor-'+$iconHash+'.ico')
    if(-not(Test-Path -LiteralPath $versionedIcon -PathType Leaf)){Copy-Item -LiteralPath $iconFile -Destination $versionedIcon}
    $iconFile = $versionedIcon
}
$iconLocation = if(Test-Path -LiteralPath $iconFile -PathType Leaf){$iconFile+',0'}else{$executable+',0'}
$linkPaths = [Collections.Generic.List[string]]::new()
$linkPaths.Add($projectLink);$linkPaths.Add($menuLink)
foreach($desktop in @([Environment]::GetFolderPath('DesktopDirectory'),[Environment]::GetFolderPath('CommonDesktopDirectory'))){
    if($desktop){$existingDesktopLink=Join-Path $desktop ($name+'.lnk');if(Test-Path -LiteralPath $existingDesktopLink -PathType Leaf){$linkPaths.Add($existingDesktopLink)}}
}
$wscript = New-Object -ComObject WScript.Shell
if(-not('MonitorShortcutRefresh' -as [type])){
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MonitorShortcutRefresh {
 [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
 public static extern void SHChangeNotify(uint action,uint flags,string path,IntPtr other);
}
'@
}
foreach ($linkPath in $linkPaths) {
    $shortcut = $wscript.CreateShortcut($linkPath)
    if ((Test-Path -LiteralPath $linkPath) -and $shortcut.TargetPath -and
        -not $shortcut.TargetPath.StartsWith($projectRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "The existing shortcut belongs to another application: $linkPath"
    }
    $arguments = '--data-dir "' + $dataDirectory + '"'
    if ($shortcut.TargetPath -eq $executable -and $shortcut.Arguments -eq $arguments -and
        $shortcut.WorkingDirectory -eq $projectRoot -and $shortcut.IconLocation -eq $iconLocation) { continue }
    # Edit the existing shortcut in place to retain its Shell metadata.
    $shortcut.TargetPath = $executable
    $shortcut.Arguments = $arguments
    $shortcut.WorkingDirectory = $projectRoot
    $shortcut.Description = 'Codex Token Monitor · 每日用量'
    $shortcut.IconLocation = $iconLocation
    $shortcut.WindowStyle = 1
    $shortcut.Save()
    $readback = $wscript.CreateShortcut($linkPath)
    if ($readback.TargetPath -ne $executable -or $readback.Arguments -ne $shortcut.Arguments -or $readback.IconLocation -ne $iconLocation) {
        throw "Shortcut verification failed: $linkPath"
    }
    # Notify only the changed shortcut; do not delete the global icon cache or restart Explorer.
    [MonitorShortcutRefresh]::SHChangeNotify(0x2000,0x0005,$linkPath,[IntPtr]::Zero)
}
foreach($changedFile in @($iconFile,$executable,(Join-Path $projectRoot 'artifacts\preview-0.6.6\CodexTokenMonitor.exe'))){
    if(Test-Path -LiteralPath $changedFile -PathType Leaf){[MonitorShortcutRefresh]::SHChangeNotify(0x2000,0x0005,$changedFile,[IntPtr]::Zero)}
}

$pinned = $null
$pinRequested = $false
$pinRequiresInteractiveMenu = $false
if ($PinToStart) {
    $shell = New-Object -ComObject Shell.Application
    function Get-LinkVerbs {
        $item = $shell.Namespace($programs).ParseName($name + '.lnk')
        if (-not $item) { throw 'The Start Menu shortcut is not visible to Windows Shell.' }
        @($item.Verbs())
    }
    function Is-StartUnpinVerb($verb) {
        $label = $verb.Name -replace '&', ''
        $label -match '(?i)Unpin from Start|取消.*开始.*固定|从.*开始.*取消固定'
    }
    $verbs = @(Get-LinkVerbs)
    $pinned = @($verbs | Where-Object { Is-StartUnpinVerb $_ }).Count -gt 0
    if (-not $pinned) {
        $pin = $verbs | Where-Object { ($_.Name -replace '&', '') -match '(?i)^Pin to Start|^固定到.*开始' } | Select-Object -First 1
        if (-not $pin) { throw 'Windows Shell does not expose Pin to Start for this shortcut.' }
        try {
            $pin.DoIt()
            $pinRequested = $true
            for ($attempt = 0; $attempt -lt 20; $attempt++) {
                Start-Sleep -Milliseconds 250
                if (@(Get-LinkVerbs | Where-Object { Is-StartUnpinVerb $_ }).Count -gt 0) { $pinned = $true; break }
            }
        }
        catch [System.UnauthorizedAccessException] {
            # Some Windows versions permit pinning only through the visible Explorer menu.
            # Keep the verified shortcuts; never report an unconfirmed pin as successful.
            $pinRequiresInteractiveMenu = $true
        }
    }
}

[ordered]@{
    name = $name
    projectShortcut = $projectLink
    startMenuShortcut = $menuLink
    updatedShortcuts = @($linkPaths)
    target = $executable
    iconLocation = $iconLocation
    arguments = '--data-dir "' + $dataDirectory + '"'
    pinRequested = $pinRequested
    pinnedConfirmedByShell = $pinned
    pinRequiresInteractiveMenu = $pinRequiresInteractiveMenu
} | ConvertTo-Json
