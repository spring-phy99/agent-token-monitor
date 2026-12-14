[CmdletBinding()]
param(
    [string]$PythonExecutable = 'python',
    [switch]$ReadRealLogs,
    [switch]$Benchmark,
    [ValidateSet('Core', 'Desktop', 'Full')][string]$Mode = 'Full',
    [string]$TestAssembly,
    [string]$ReportPath
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$previous = Get-Location
if ($TestAssembly) { $TestAssembly = (Resolve-Path -LiteralPath $TestAssembly).Path }
if (!$ReportPath) { $ReportPath = Join-Path $projectRoot 'artifacts/verification/business-tests.json' }
$ReportPath = [IO.Path]::GetFullPath($ReportPath)
$scratchRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts/tests'))
$scratch = Join-Path $scratchRoot ('verification-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch -Force | Out-Null
$results = [System.Collections.Generic.List[object]]::new()
function Run-Checked {
    param([string]$Name, [string]$Executable, [string[]]$Arguments)
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
    $results.Add(@{name=$Name;status='passed';seconds=$watch.Elapsed.TotalSeconds})
}
try {
    Set-Location -LiteralPath $projectRoot
    New-Item -ItemType Directory -Path "$scratch/tests","$scratch/scripts","$scratch/artifacts/tests","$scratch/artifacts/verification" -Force | Out-Null
    Copy-Item global.json -Destination $scratch
    Copy-Item tests/fixtures,tests/reference -Destination "$scratch/tests" -Recurse
    Copy-Item scripts/parity.py,scripts/verify-live-producer.py -Destination "$scratch/scripts"
    Run-Checked 'original Python baseline and independent expectations' $PythonExecutable @('-B','-I',"$scratch/scripts/parity.py")
    if (!$TestAssembly) {
        Run-Checked 'locked restore' 'dotnet' @('restore','CodexTokenMonitor.slnx','--locked-mode','--disable-parallel','-m:1')
        Run-Checked 'Release build' 'dotnet' @('build','CodexTokenMonitor.slnx','-c','Release','--no-restore','--disable-build-servers','-m:1')
        $TestAssembly = Join-Path $projectRoot 'tests/CodexTokenMonitor.Tests/bin/Release/net10.0-windows/win-x64/CodexTokenMonitor.Tests.dll'
    }
    if (!(Test-Path -LiteralPath $TestAssembly -PathType Leaf)) { throw 'Test assembly is missing.' }
    $testOutput = Join-Path $scratch 'tests/CodexTokenMonitor.Tests/bin/Release/net10.0-windows/win-x64'
    $appOutput = Join-Path $scratch 'src/CodexTokenMonitor/bin/Release/net10.0-windows/win-x64'
    New-Item -ItemType Directory -Path $testOutput -Force | Out-Null
    $buildOutput = Split-Path -Parent $TestAssembly
    Get-ChildItem -LiteralPath $buildOutput | Copy-Item -Destination $testOutput -Recurse
    if ($Mode -eq 'Full') {
        New-Item -ItemType Directory -Path $appOutput -Force | Out-Null
        Get-ChildItem -LiteralPath $buildOutput | Copy-Item -Destination $appOutput -Recurse
    }
    $testDll = Join-Path $testOutput 'CodexTokenMonitor.Tests.dll'
    Set-Location -LiteralPath $scratch
    Run-Checked 'C# independent assertions' 'dotnet' @($testDll)
    Run-Checked 'Python / C# parity including documented corrections' $PythonExecutable @('-B','-I','scripts/parity.py','--csharp')
    $core = @('--history','--history-incremental','--pricing','--speed-tier','--accounting','--history-query','--historical-merge',
        '--timeline','--core-optimization','--store-optimization','--policy-optimization','--live-capture-data')
    foreach ($scenario in $core) { Run-Checked $scenario 'dotnet' @($testDll,$scenario) }

    if ($Mode -in 'Desktop','Full') {
        $desktop = @('--gui','--live-capture-gui','--accounting-gui','--model-charts','--dashboard-gui','--presentation',
            '--dashboard-refinements','--polish-performance','--enhancements','--sources','--dashboard-optimization','--motion-recovery')
        foreach ($scenario in $desktop) { Run-Checked $scenario 'dotnet' @($testDll,$scenario) }
    } else { $results.Add(@{name='native desktop checks';status='not-run'}) }

    if ($Mode -eq 'Full') {
        Run-Checked '--live-capture HTTP' 'dotnet' @($testDll,'--live-capture')
        Run-Checked 'Codex ephemeral fork through loopback fixture' $PythonExecutable @('-B','-I','scripts/verify-live-producer.py','--app-dir',$appOutput)
        Run-Checked '--tray Windows Shell' 'dotnet' @($testDll,'--tray')
    } else { $results.Add(@{name='Windows Shell and loopback checks';status='not-run'}) }

    if ($ReadRealLogs) { Run-Checked 'local read-only numeric validation' 'dotnet' @($testDll,'--real-readonly') }
    if ($Benchmark) { Run-Checked '10000 response incremental benchmark' 'dotnet' @($testDll,'--benchmark') }
    $report = @{status='passed';mode=$Mode;checkedAt=[DateTimeOffset]::Now.ToString('o');tests=$results.ToArray()}
    Write-Output "PASS: $Mode verification."
}
catch {
    $report = @{status='failed';mode=$Mode;error=$_.Exception.Message;tests=$results.ToArray()}
    throw
}
finally {
    Set-Location -LiteralPath $previous
    $resolved = Get-Item -LiteralPath $scratch
    if ($resolved.FullName -eq $scratch -and -not ($resolved.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        !(Get-ChildItem -LiteralPath $scratch -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1)) {
        Remove-Item -LiteralPath $resolved.FullName -Recurse -Force
    }
    New-Item -ItemType Directory -Path (Split-Path -Parent $ReportPath) -Force | Out-Null
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $ReportPath -Encoding UTF8
}
