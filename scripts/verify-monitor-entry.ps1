[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Entry,
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-z0-9-]+$')][string]$Name,
    [string]$Version = '0.8.1',
    [switch]$CloseAfter
)
$ErrorActionPreference = 'Stop'
$root=Split-Path -Parent $PSScriptRoot
$expected=[IO.Path]::GetFullPath((Join-Path $root "artifacts\preview-$Version\CodexTokenMonitor.exe"))
$existing=@(Get-Process -Name CodexTokenMonitor -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowTitle -eq 'Codex Token Monitor · 每日用量'})
if($existing.Count -ne 0){throw 'A cold-start check requires the existing dashboard to have exited.'}
Add-Type -AssemblyName UIAutomationClient
$watch=[Diagnostics.Stopwatch]::StartNew()
$started=[DateTimeOffset]::UtcNow
Start-Process -FilePath $Entry
$app=$null;$ready=$false;$deadline=[DateTime]::UtcNow.AddSeconds(45)
while([DateTime]::UtcNow -lt $deadline){
    $app=Get-Process -Name CodexTokenMonitor -ErrorAction SilentlyContinue | Where-Object {$_.Path -eq $expected -and $_.MainWindowTitle -eq 'Codex Token Monitor · 每日用量'} | Select-Object -First 1
    if($app){
        try {
            $window=[System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
            $all=$window.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
            $refresh=@($all | Where-Object {$_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -and $_.Current.Name -eq '更新统计'})[0]
            $versionLabel=@($all | Where-Object {$_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Text -and $_.Current.Name -like "*v$Version*"})
            if($refresh -and $refresh.Current.IsEnabled -and $versionLabel.Count -gt 0){$ready=$true;break}
        } catch [System.Windows.Automation.ElementNotAvailableException] { }
    }
    Start-Sleep -Milliseconds 100
}
if(-not $ready){throw 'The actual dashboard did not finish a cold-start refresh in 45 seconds.'}
$elapsed=$watch.Elapsed.TotalSeconds
if($app.FileVersion -ne "$Version.0"){throw 'The entry launched a different application version.'}
$db=Join-Path $root 'artifacts\preview\data\usage.sqlite'
$reportJson=& python -I -c "import sqlite3,sys; c=sqlite3.connect('file:'+sys.argv[1].replace(chr(92),'/')+'?mode=ro',uri=True); print(c.execute('select value from metadata where key=?',('report',)).fetchone()[0])" $db
if($LASTEXITCODE -ne 0){throw 'Could not read the actual application scan report.'}
$scan=$reportJson | ConvertFrom-Json
if([DateTimeOffset]::Parse($scan.CheckedAt) -lt $started){throw 'The report was not produced by this cold start.'}
$entryPaths=@((Join-Path $root 'artifacts\launcher\CodexTokenMonitor.exe'),(Join-Path $root 'artifacts\preview-0.6.6\CodexTokenMonitor.exe'))
$resident=@(Get-Process -Name CodexTokenMonitor -ErrorAction SilentlyContinue | Where-Object {$_.Path -in $entryPaths}).Count -gt 0
if($resident){throw 'An interactive forwarding launcher unexpectedly remained running.'}
$result=[ordered]@{status='passed';entry=$Entry;pid=$app.Id;actualExecutable=$app.Path;actualVersion=$app.FileVersion;endToEndSeconds=$elapsed;scan=$scan;versionVisible=$true;launcherResident=$resident}
$output=Join-Path $root ("artifacts\verification\startup-fix\$Name.json")
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $output -Encoding UTF8
[pscustomobject]@{status='passed';entry=$Entry;actualVersion=$app.FileVersion;endToEndSeconds=$elapsed;scanSeconds=$scan.Seconds;checked=$scan.Files;new=$scan.NewFiles;changed=$scan.ChangedFiles;skipped=$scan.Unchanged;incremental=$scan.IncrementalFiles;full=$scan.FullFiles;sourceBytes=$scan.SourceBytesRead} | ConvertTo-Json
if($CloseAfter){
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MonitorEntryExit {
 [DllImport("user32.dll")]public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll")]public static extern bool PostThreadMessage(uint t,uint m,UIntPtr w,IntPtr l);
}
'@
    [uint32]$owner=0;$thread=[MonitorEntryExit]::GetWindowThreadProcessId($app.MainWindowHandle,[ref]$owner)
    if($owner -ne $app.Id -or $thread -eq 0){throw 'Verified dashboard ownership changed.'}
    if(-not [MonitorEntryExit]::PostThreadMessage($thread,0x0012,[UIntPtr]::Zero,[IntPtr]::Zero)){throw 'Could not request normal dashboard exit.'}
    if(-not $app.WaitForExit(10000)){throw 'The test dashboard did not exit normally.'}
}
