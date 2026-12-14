[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$CodexHome,
    [Parameter(Mandatory=$true)][string]$DataDirectory,
    [ValidateRange(1024,65535)][int]$Port = 49675,
    [switch]$ConfigureOnly
)
$ErrorActionPreference = 'Stop'
$exe = [IO.Path]::GetFullPath($Executable)
# Installed copies follow the same fixed entry as the dashboard and daily task.
# Standalone portable copies continue to use their explicitly supplied executable.
for ($candidate = [IO.DirectoryInfo](Split-Path -Parent $exe); $null -ne $candidate; $candidate = $candidate.Parent) {
    $stable = Join-Path $candidate.FullName 'artifacts\launcher\CodexTokenMonitor.exe'
    if ((Test-Path -LiteralPath (Join-Path $candidate.FullName 'CodexTokenMonitor.slnx') -PathType Leaf) -and
        (Test-Path -LiteralPath $stable -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $candidate.FullName 'artifacts\current-release.json') -PathType Leaf)) { $exe = $stable; break }
}
$homeDirectory = [IO.Path]::GetFullPath($CodexHome)
$data = [IO.Path]::GetFullPath($DataDirectory)
foreach ($path in @($exe,$homeDirectory,$data)) {
    if ($path.Contains('"') -or $path.Contains("`r") -or $path.Contains("`n")) { throw 'Unsupported path characters.' }
}
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Collector executable not found.' }
[IO.Directory]::CreateDirectory($data) | Out-Null
[IO.Directory]::CreateDirectory($homeDirectory) | Out-Null
$config = Join-Path $homeDirectory 'config.toml'
$original = if (Test-Path -LiteralPath $config) { [IO.File]::ReadAllText($config) } else { '' }
$begin = '# BEGIN CODEX_TOKEN_MONITOR_LOCAL_USAGE'
$end = '# END CODEX_TOKEN_MONITOR_LOCAL_USAGE'
$pattern = '(?ms)^' + [regex]::Escape($begin) + '\r?\n.*?^' + [regex]::Escape($end) + '\r?\n?'
$withoutManaged = [regex]::Replace($original,$pattern,'')
if ($withoutManaged -match '(?m)^\s*\[otel(?:\.|\])' -or $withoutManaged -match '(?m)^\s*otel(?:\.[^=]+)?\s*=') {
    throw 'An existing OpenTelemetry configuration is present. It was not overwritten.'
}
$keyFile = Join-Path $data 'live-collector.key'
if (-not (Test-Path -LiteralPath $keyFile)) {
    $bytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    [IO.File]::WriteAllText($keyFile,([BitConverter]::ToString($bytes)).Replace('-',''),(New-Object Text.UTF8Encoding($false)))
}
$key = [IO.File]::ReadAllText($keyFile).Trim()
if ($key -notmatch '^[0-9A-Fa-f]{64}$') { throw 'Invalid local collector key.' }
$endpoint = "http://127.0.0.1:$Port/v1/logs"
$newline = if ($original.Contains("`r`n")) { "`r`n" } else { "`n" }
$block = @(
    $begin,
    '[otel]',
    ('exporter = { otlp-http = { endpoint = "' + $endpoint + '", protocol = "json", headers = { "X-Codex-Token-Monitor" = "' + $key + '" } } }'),
    'log_user_prompt = false',
    $end,
    ''
) -join $newline
$stamp = [DateTimeOffset]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
$backup = $null
if (Test-Path -LiteralPath $config) { $backup = $config + '.before-token-monitor-' + $stamp + '.bak'; [IO.File]::Copy($config,$backup,$false) }
[IO.File]::WriteAllText($config,($withoutManaged.TrimEnd("`r","`n") + $newline + $newline + $block),(New-Object Text.UTF8Encoding($false)))
$settingsPath = Join-Path $data 'settings.json'
$settings = if (Test-Path -LiteralPath $settingsPath) { Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json } else { [pscustomobject]@{} }
$settings | Add-Member -NotePropertyName LiveCaptureEnabled -NotePropertyValue $true -Force
$settings | Add-Member -NotePropertyName LiveCapturePort -NotePropertyValue $Port -Force
[IO.File]::WriteAllText($settingsPath,($settings | ConvertTo-Json -Depth 30),(New-Object Text.UTF8Encoding($false)))
$hashBytes = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($data.ToUpperInvariant()))
$suffix = ([BitConverter]::ToString($hashBytes)).Replace('-','').Substring(0,10)
$taskName = 'CodexTokenMonitor-Live-' + $suffix
if (-not $ConfigureOnly) {
    $arguments = '--live-collector --data-dir "{0}" --port {1}' -f $data,$Port
    $action = New-ScheduledTaskAction -Execute $exe -Argument $arguments -WorkingDirectory (Split-Path -Parent $exe)
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User ([Security.Principal.WindowsIdentity]::GetCurrent().Name)
    $taskSettings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    $principal = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $taskSettings -Principal $principal -Description 'Local-only Codex usage receiver; no model requests or transcript storage.' -Force | Out-Null
    Start-ScheduledTask -TaskName $taskName
}
$report = [ordered]@{configuredAtUtc=[DateTimeOffset]::UtcNow.ToString('o');endpoint=$endpoint;config=$config;backup=$backup;task=$taskName;taskInstalled=(-not $ConfigureOnly);requiresCodexRestart=$true;promptExport=$false}
$report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data 'live-capture-configured.json') -Encoding UTF8
$report | ConvertTo-Json
