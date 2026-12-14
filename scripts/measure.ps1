[CmdletBinding()]
param([ValidateRange(10, 120)][int]$Seconds = 60)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$synthetic = Join-Path $projectRoot 'artifacts/tests/soak.jsonl'
Copy-Item -LiteralPath (Join-Path $projectRoot 'artifacts/tests/benchmark.jsonl') -Destination $synthetic -Force
$startInfo = [System.Diagnostics.ProcessStartInfo]::new()
$startInfo.FileName = Join-Path $projectRoot 'src/CodexTokenMonitor/bin/Release/net10.0-windows/win-x64/CodexTokenMonitor.exe'
$startInfo.Arguments = '--log "' + $synthetic + '"'
$startInfo.WorkingDirectory = $projectRoot
$startInfo.UseShellExecute = $false
$startInfo.CreateNoWindow = $true
$startInfo.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
$process = [System.Diagnostics.Process]::Start($startInfo)
$watch = [System.Diagnostics.Stopwatch]::StartNew()
$samples = [System.Collections.Generic.List[object]]::new()
try {
    while ($process.MainWindowHandle -eq [IntPtr]::Zero -and $watch.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100; $process.Refresh()
        if ($process.HasExited) { throw 'Monitor exited before creating its window.' }
    }
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'No window.' }
    $startup = $watch.Elapsed.TotalMilliseconds
    Start-Sleep -Seconds 3
    $process.Refresh()
    $cpuBefore = $process.TotalProcessorTime.TotalMilliseconds
    $watch.Restart()
    $nextAppend = 0
    $nextSample = 0
    $appends = 0
    while ($watch.Elapsed.TotalSeconds -lt $Seconds) {
        if ($watch.Elapsed.TotalSeconds -ge $nextAppend) {
            $at = [DateTimeOffset]::UtcNow
            $start = @{timestamp=$at.ToString('o');type='event_msg';payload=@{type='task_started';turn_id="synthetic-$appends"}}
            $usage = @{timestamp=$at.AddSeconds(1).ToString('o');type='token_usage_record';payload=@{response_id="synthetic-$appends";usage=@{input_tokens=1000;cached_input_tokens=750;output_tokens=100;reasoning_output_tokens=30}}}
            $utf8 = [System.Text.UTF8Encoding]::new($false)
            [System.IO.File]::AppendAllText($synthetic, (($start | ConvertTo-Json -Depth 5 -Compress) + "`n" + ($usage | ConvertTo-Json -Depth 5 -Compress) + "`n"), $utf8)
            $appends++; $nextAppend += 3
        }
        $process.Refresh()
        if ($process.HasExited) { throw 'Monitor exited during resource sampling.' }
        if ($watch.Elapsed.TotalSeconds -ge $nextSample) {
            $samples.Add(@{seconds=$watch.Elapsed.TotalSeconds;workingSetMiB=$process.WorkingSet64/1MB;privateMiB=$process.PrivateMemorySize64/1MB;cpuMilliseconds=$process.TotalProcessorTime.TotalMilliseconds-$cpuBefore;handles=$process.HandleCount})
            $nextSample += 10
        }
        Start-Sleep -Milliseconds 500
    }
    $process.Refresh()
    $secondsActual = $watch.Elapsed.TotalSeconds
    $cpuMs = $process.TotalProcessorTime.TotalMilliseconds - $cpuBefore
    $result = @{status='passed';workload='WinForms virtual grid, 10000 synthetic responses, incremental append every 3 seconds';startupMilliseconds=$startup;sampleSeconds=$secondsActual;appendedResponses=$appends;cpuMilliseconds=$cpuMs;oneCoreCpuPercent=100*$cpuMs/($secondsActual*1000);workingSetMiB=$process.WorkingSet64/1MB;privateMemoryMiB=$process.PrivateMemorySize64/1MB;samples=$samples.ToArray()}
    if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw 'Normal monitor close failed.' }
    $result | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $projectRoot 'artifacts/verification/gui-resources.json') -Encoding UTF8
    [pscustomobject]$result | Select-Object status,sampleSeconds,appendedResponses,cpuMilliseconds,oneCoreCpuPercent,workingSetMiB,privateMemoryMiB | Format-List
}
finally {
    if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
