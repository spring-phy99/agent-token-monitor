[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$originalLocation = Get-Location
$results = [System.Collections.Generic.List[object]]::new()
$outputDirectory = Join-Path $root 'artifacts\verification'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null

# Process.MainWindowHandle can switch to an owned, titleless tooltip after idle.
# Close the actual Form whose title was verified at startup, rather than that popup.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class VerifiedFormWindow {
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
'@

function Invoke-DotNet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed: $LASTEXITCODE" }
}

function Invoke-App {
    param([string[]]$Arguments, [int]$ExpectedExitCode)
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = 'dotnet'
    $startInfo.Arguments = '"' + $script:appDll + '" ' + ($Arguments -join ' ')
    $startInfo.WorkingDirectory = $root
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $process = [System.Diagnostics.Process]::Start($startInfo)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill()
            throw 'Application did not exit within 30 seconds.'
        }
        $output = $stdout.GetAwaiter().GetResult()
        $errorOutput = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne $ExpectedExitCode) {
            throw "Application exit code $($process.ExitCode), expected $ExpectedExitCode. $errorOutput"
        }
        return [pscustomobject]@{ stdout = $output.Trim(); stderr = $errorOutput.Trim() }
    }
    finally { $process.Dispose() }
}

function Test-NormalStartup {
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = [System.IO.Path]::ChangeExtension($script:appDll, '.exe')
    $startInfo.Arguments = '--session-monitor'
    $startInfo.WorkingDirectory = $root
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    # A real GUI lifecycle check must create its normal visible window. SW_HIDE can
    # hide the Form or make a tooltip the process's selected MainWindowHandle.
    $startInfo.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Normal
    $process = [System.Diagnostics.Process]::Start($startInfo)
    $startup = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        do {
            Start-Sleep -Milliseconds 100
            $process.Refresh()
            if ($process.HasExited) { throw 'Normal application exited before creating a window.' }
        } while ($process.MainWindowHandle -eq [IntPtr]::Zero -and $startup.Elapsed.TotalSeconds -lt 15)
        if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Normal window was not created within 15 seconds.' }
        $startup.Stop()
        if ($process.MainWindowTitle -ne 'Codex Token Monitor · 单会话用量') { throw 'Unexpected main window title.' }
        $verifiedFormHandle = $process.MainWindowHandle

        Start-Sleep -Seconds 2
        $process.Refresh()
        $cpuBefore = $process.TotalProcessorTime.TotalMilliseconds
        $sample = [System.Diagnostics.Stopwatch]::StartNew()
        Start-Sleep -Seconds 5
        $process.Refresh()
        $sample.Stop()
        $metrics = [ordered]@{
            startupMilliseconds = [Math]::Round($startup.Elapsed.TotalMilliseconds, 1)
            sampleSeconds = [Math]::Round($sample.Elapsed.TotalSeconds, 3)
            cpuMilliseconds = [Math]::Round($process.TotalProcessorTime.TotalMilliseconds - $cpuBefore, 3)
            workingSetMiB = [Math]::Round($process.WorkingSet64 / 1MB, 2)
            privateMemoryMiB = [Math]::Round($process.PrivateMemorySize64 / 1MB, 2)
            scope = 'working monitor: default local discovery and selected-session incremental polling'
            closeTarget = 'captured, title-verified application Form HWND'
            processHandleChangedDuringIdle = $process.MainWindowHandle -ne $verifiedFormHandle
        }
        [uint32]$windowProcessId = 0
        [void][VerifiedFormWindow]::GetWindowThreadProcessId($verifiedFormHandle, [ref]$windowProcessId)
        if ($windowProcessId -ne $process.Id) { throw 'Verified application Form handle is no longer owned by this test process.' }
        if (-not [VerifiedFormWindow]::PostMessage($verifiedFormHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)) { throw 'Could not post normal close to the verified application Form.' }
        if (-not $process.WaitForExit(10000)) { throw 'Normal window did not close within 10 seconds.' }
        if ($process.ExitCode -ne 0) { throw "Normal close failed: $($process.ExitCode)" }
        return $metrics
    }
    finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}

try {
    Set-Location -LiteralPath $root
    $expectedSdk = (Get-Content -LiteralPath 'global.json' -Raw | ConvertFrom-Json).sdk.version
    $actualSdk = (& dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $actualSdk -ne $expectedSdk) {
        throw "SDK mismatch: expected $expectedSdk, actual $actualSdk"
    }
    $results.Add([ordered]@{ name = 'pinned SDK'; status = 'passed'; sdk = $actualSdk })

    Invoke-DotNet -Arguments @('restore', 'CodexTokenMonitor.slnx', '--locked-mode', '--disable-parallel', '-m:1', '--packages', '.packages')
    Invoke-DotNet -Arguments @('build', 'CodexTokenMonitor.slnx', '--configuration', $Configuration, '--no-restore', '--disable-build-servers', '-m:1')
    $results.Add([ordered]@{ name = 'locked restore and build'; status = 'passed' })

    $script:appDll = Join-Path $root "src\CodexTokenMonitor\bin\$Configuration\net10.0-windows\win-x64\CodexTokenMonitor.dll"
    $version = Invoke-App -Arguments @('--version') -ExpectedExitCode 0
    [xml]$project = Get-Content -LiteralPath 'src/CodexTokenMonitor/CodexTokenMonitor.csproj' -Raw
    $expectedVersion = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    if ($version.stdout -ne "CodexTokenMonitor $expectedVersion") {
        throw "Unexpected application version output. Expected $expectedVersion and received $($version.stdout)."
    }
    $results.Add([ordered]@{ name = 'version process'; status = 'passed'; output = $version.stdout })

    $invalid = Invoke-App -Arguments @('--invalid-option') -ExpectedExitCode 2
    if ($invalid.stderr -notmatch '^Usage:') { throw 'Invalid arguments did not produce usage.' }
    $results.Add([ordered]@{ name = 'invalid arguments'; status = 'passed' })

    $extra = Invoke-App -Arguments @('--smoke-test', '--invalid-option') -ExpectedExitCode 2
    if ($extra.stderr -notmatch '^Usage:') { throw 'Extra arguments were not rejected.' }
    $results.Add([ordered]@{ name = 'extra arguments'; status = 'passed' })

    $smoke = Invoke-App -Arguments @('--smoke-test') -ExpectedExitCode 0
    $diagnostics = $smoke.stdout | ConvertFrom-Json
    if ($diagnostics.status -ne 'passed' -or -not $diagnostics.shown -or -not $diagnostics.handleCreated -or -not $diagnostics.disposed -or $diagnostics.architecture -ne 'X64') {
        throw 'Windows Forms lifecycle test failed.'
    }
    $results.Add([ordered]@{ name = 'WinForms message loop and disposal'; status = 'passed'; diagnostics = $diagnostics })

    $metrics = Test-NormalStartup
    $results.Add([ordered]@{ name = 'normal startup, idle sample and normal close'; status = 'passed'; metrics = $metrics })

    $report = [ordered]@{
        checkedAt = [DateTimeOffset]::Now.ToString('o')
        configuration = $Configuration
        status = 'passed'
        kind = 'environment and process integration smoke tests; business tests are in scripts/test.ps1'
        tests = @($results.ToArray())
    }
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $outputDirectory 'results.json') -Encoding UTF8
    Write-Output "PASS: $($results.Count) checks. Report: $outputDirectory\results.json"
}
catch {
    [ordered]@{ checkedAt = [DateTimeOffset]::Now.ToString('o'); status = 'failed'; error = $_.Exception.Message; tests = @($results.ToArray()) } |
        ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $outputDirectory 'results.json') -Encoding UTF8
    throw
}
finally { Set-Location -LiteralPath $originalLocation }



