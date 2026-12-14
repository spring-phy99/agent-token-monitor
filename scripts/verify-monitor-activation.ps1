[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][int]$MonitorId,
    [Parameter(Mandatory=$true)][string]$AppUserModelId
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$app=Get-Process -Id $MonitorId
if($app.Path -ne (Join-Path $root 'artifacts\preview-0.6.10\CodexTokenMonitor.exe')){throw 'Only the verified current monitor may be tested.'}
Add-Type -TypeDefinition @'
using System;using System.Runtime.InteropServices;using System.Text;
public static class UserCloseActivation{
 public delegate bool Proc(IntPtr h,IntPtr p);
 [DllImport("user32.dll")]static extern bool EnumWindows(Proc f,IntPtr p);
 [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr h,StringBuilder s,int n);
 [DllImport("user32.dll")]public static extern bool PostMessage(IntPtr h,uint m,UIntPtr w,IntPtr l);
 [DllImport("user32.dll")]public static extern bool IsWindowVisible(IntPtr h);
 public static IntPtr Find(uint id){IntPtr v=IntPtr.Zero;EnumWindows((h,x)=>{uint p;GetWindowThreadProcessId(h,out p);if(p==id){var s=new StringBuilder(512);GetWindowText(h,s,512);if(s.ToString()=="Codex Token Monitor · 每日用量"){v=h;return false;}}return true;},IntPtr.Zero);return v;}
}
'@
function Read-ReportHash {
    $db=Join-Path $root 'artifacts\preview\data\usage.sqlite'
    $value=& python -I -c "import sqlite3,sys,hashlib;c=sqlite3.connect('file:'+sys.argv[1].replace(chr(92),'/')+'?mode=ro',uri=True);print(hashlib.sha256(c.execute('select value from metadata where key=?',('report',)).fetchone()[0].encode()).hexdigest())" $db
    if($LASTEXITCODE -ne 0){throw 'Cannot read scan report.'};return ($value|Out-String).Trim()
}
$before=Read-ReportHash
$handle=[UserCloseActivation]::Find($MonitorId)
# SC_CLOSE is the real title-bar X/Alt+F4 path. Raw WM_CLOSE can mean system/task-manager exit.
if(-not [UserCloseActivation]::PostMessage($handle,0x0112,[UIntPtr]0xF060,[IntPtr]::Zero)){throw 'Cannot send title-bar Close.'}
$deadline=[DateTime]::UtcNow.AddSeconds(3)
while([UserCloseActivation]::IsWindowVisible($handle) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 50}
$app.Refresh()
if($app.HasExited -or [UserCloseActivation]::IsWindowVisible($handle)){throw 'User Close did not leave the monitor alive in tray.'}
Start-Process -FilePath ('shell:AppsFolder\' + $AppUserModelId)
$restored=$false;$deadline=[DateTime]::UtcNow.AddSeconds(5)
while([DateTime]::UtcNow -lt $deadline){$current=[UserCloseActivation]::Find($MonitorId);if($current -ne [IntPtr]::Zero -and [UserCloseActivation]::IsWindowVisible($current)){$restored=$true;break};Start-Sleep -Milliseconds 100}
if(-not $restored){throw 'Windows entry did not restore the same monitor.'}
$after=Read-ReportHash
if($before -ne $after){throw 'Existing-instance restoration unnecessarily scanned history.'}
$dashboards=@(Get-Process -Name CodexTokenMonitor | Where-Object {$_.MainWindowTitle -eq 'Codex Token Monitor · 每日用量'})
if($dashboards.Count -ne 1 -or $dashboards[0].Id -ne $MonitorId){throw 'A duplicate dashboard was created.'}
$result=[ordered]@{status='passed';pid=$MonitorId;titleBarCloseMessage='WM_SYSCOMMAND/SC_CLOSE';restoredSameProcess=$true;historyRescanned=$false;reportSha256=$after;duplicateDashboard=$false}
$result|ConvertTo-Json|Tee-Object -FilePath (Join-Path $root 'artifacts\verification\startup-fix\activation.json')
