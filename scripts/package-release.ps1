[CmdletBinding()]
param(
    [string]$Version,
    [string]$OutputDirectory,
    [switch]$PublishGitHubRelease,
    [string]$NotesFile
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $root 'src\CodexTokenMonitor\CodexTokenMonitor.csproj'
[xml]$csproj = Get-Content -LiteralPath $csprojPath -Encoding UTF8
$projectVersion = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $Version) { $Version = $projectVersion }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version: $Version" }
if ($Version -ne $projectVersion) {
    throw "Requested version ($Version) does not match CodexTokenMonitor.csproj ($projectVersion)."
}

if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $root ("artifacts\release-packages\v$Version")
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$payloadDir = Join-Path $OutputDirectory 'payload'
if (Test-Path -LiteralPath $payloadDir) { Remove-Item -LiteralPath $payloadDir -Recurse -Force }
New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null

$zipName = "AgentTokenMonitor-v$Version-win-x64.zip"
$zipPath = Join-Path $OutputDirectory $zipName
$checksumPath = Join-Path $OutputDirectory 'SHA256SUMS.txt'

try {
    dotnet publish $csprojPath -c Release -r win-x64 --self-contained false --no-restore --disable-build-servers -m:1 -o $payloadDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    $exe = Join-Path $payloadDir 'CodexTokenMonitor.exe'
    $fileVer = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion
    if ($fileVer -ne "$Version.0") { throw "Published executable version mismatch: $fileVer != $Version.0" }

    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Compress-Archive -Path (Join-Path $payloadDir '*') -DestinationPath $zipPath -CompressionLevel Optimal

    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($checksumPath, "$hash  $zipName`n", (New-Object Text.UTF8Encoding($false)))

    Write-Output "Package : $zipPath"
    Write-Output "SHA-256 : $hash"
    Write-Output "Checksum: $checksumPath"

    if ($PublishGitHubRelease) {
        $ghArgs = @('release', 'create', "v$Version", $zipPath, $checksumPath, '--repo', 'spring-phy99/agent-token-monitor', '--title', "v$Version")
        if ($NotesFile) {
            $ghArgs += @('--notes-file', $NotesFile)
        } else {
            $ghArgs += '--generate-notes'
        }
        & gh @ghArgs
        if ($LASTEXITCODE -ne 0) { throw "gh release create failed with exit code $LASTEXITCODE" }
    }
} finally {
    if (Test-Path -LiteralPath $payloadDir) {
        Remove-Item -LiteralPath $payloadDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
