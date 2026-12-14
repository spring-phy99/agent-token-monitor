param([Parameter(Mandatory=$true)][int]$TargetPid)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class DenseCaptureNative {
 private delegate bool WindowCallback(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr l);
 [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int count);
 public static IntPtr FindPreview(int id) {
  IntPtr found = IntPtr.Zero;
  EnumWindows((h,l) => { uint owner; GetWindowThreadProcessId(h, out owner);
   if (owner != id || !IsWindowVisible(h)) return true;
   var title = new StringBuilder(256); GetWindowText(h,title,256);
   if (title.ToString().Contains("每日用量")) { found=h; return false; } return true;
  },IntPtr.Zero); return found;
 }
 [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint id);
 [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool repaint);
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
 [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
 [DllImport("user32.dll")] public static extern int GetScrollPos(IntPtr h,int bar);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
}
'@
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskExpected = Join-Path $taskRoot 'artifacts\preview-0.9.4\CodexTokenMonitor.exe'
$taskProcess = Get-Process -Id $TargetPid
if ($taskProcess.Path -ne $taskExpected) { throw 'Capture is restricted to the verified classic 0.9.3.' }
for ($i = 0; $i -lt 40 -and $taskProcess.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 250; $taskProcess.Refresh() }
$taskWindow = [DenseCaptureNative]::FindPreview($TargetPid)
if ($taskWindow -eq [IntPtr]::Zero) { throw 'Classic window is unavailable.' }
$taskOutput = Join-Path $taskRoot 'artifacts\verification\v0.9.4'
$taskPreviousDpi = [DenseCaptureNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
try {
 [void][DenseCaptureNative]::MoveWindow($taskWindow, 100, 36, 1480, 980, $true)
 [void][DenseCaptureNative]::SetForegroundWindow($taskWindow)
 Start-Sleep -Milliseconds 500
 $taskUi = [System.Windows.Automation.AutomationElement]::FromHandle($taskWindow)
 function Find-Control([string]$Name) {
  $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
  $matches = $taskUi.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
  $found = $null
  foreach ($candidate in $matches) {
   if ($candidate.Current.ControlType -ne [System.Windows.Automation.ControlType]::Text) { $found = $candidate; break }
  }
  if ($null -eq $found) { throw "Missing preview control: $Name" }; return $found
 }
 function Capture-Preview([string]$Name) {
  [uint32]$taskForegroundPid = 0
  [void][DenseCaptureNative]::GetWindowThreadProcessId([DenseCaptureNative]::GetForegroundWindow(), [ref]$taskForegroundPid)
  if ($taskForegroundPid -ne $TargetPid) { throw 'Preview is not foreground; refusing to capture unrelated desktop contents.' }
  $bounds = New-Object DenseCaptureNative+Rect
  [void][DenseCaptureNative]::GetWindowRect($taskWindow, [ref]$bounds)
  $bitmap = New-Object System.Drawing.Bitmap(($bounds.Right-$bounds.Left), ($bounds.Bottom-$bounds.Top))
  $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
  try { $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size); $bitmap.Save((Join-Path $taskOutput $Name)) }
  finally { $graphics.Dispose(); $bitmap.Dispose() }
 }
 function Invoke-Preview([string]$Name) { (Find-Control $Name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 350 }
 function Select-Index([string]$Name,[int]$Index) {
  $control=Find-Control $Name; $handle=[IntPtr]$control.Current.NativeWindowHandle
  foreach($key in (@(0x24)+(@(0x28)*$Index))){[void][DenseCaptureNative]::PostMessage($handle,0x0100,[IntPtr]$key,[IntPtr]::Zero)}
  Start-Sleep -Milliseconds 350
 }
 Select-Index '统计日期' 4
 Select-Index '时间粒度' 2
 foreach ($name in @('显示累计Token','显示累计API估算')) {
  $toggle=(Find-Control $name).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
  if($toggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off){$toggle.Toggle()}
 }
 Start-Sleep -Milliseconds 200
 Capture-Preview 'native-latest.png'
 $scroll=Find-Control '分时图时间窗口';$scrollHandle=[IntPtr]$scroll.Current.NativeWindowHandle
 $scrollParent=[DenseCaptureNative]::GetParent($scrollHandle)
 [void][DenseCaptureNative]::PostMessage($scrollParent,0x0114,[IntPtr]6,$scrollHandle)
 Start-Sleep -Milliseconds 200
 $firstPosition=[DenseCaptureNative]::GetScrollPos($scrollHandle,2)
 if($firstPosition -ne 0){throw 'Native scrollbar did not reach the oldest hour'}
 Capture-Preview 'native-oldest.png'
 [void][DenseCaptureNative]::PostMessage($scrollParent,0x0114,[IntPtr]7,$scrollHandle)
 Start-Sleep -Milliseconds 200
 $lastPosition=[DenseCaptureNative]::GetScrollPos($scrollHandle,2)
 if($lastPosition -le $firstPosition){throw 'Native scrollbar did not return to the newest hours'}
 $nav=Find-Control '导航：项目分析';$navHandle=[IntPtr]$nav.Current.NativeWindowHandle
 $frames=New-Object 'System.Collections.Generic.List[System.Drawing.Bitmap]'
 $times=New-Object 'System.Collections.Generic.List[double]'
 $watch=[Diagnostics.Stopwatch]::StartNew()
 [void][DenseCaptureNative]::PostMessage($navHandle,0x0201,[IntPtr]1,[IntPtr](12+(12 -shl 16)))
 [void][DenseCaptureNative]::PostMessage($navHandle,0x0202,[IntPtr]0,[IntPtr](12+(12 -shl 16)))
 $bounds=New-Object DenseCaptureNative+Rect;[void][DenseCaptureNative]::GetWindowRect($taskWindow,[ref]$bounds)
 try {
  for($i=0;$i -lt 24;$i++){
   [uint32]$owner=0;[void][DenseCaptureNative]::GetWindowThreadProcessId([DenseCaptureNative]::GetForegroundWindow(),[ref]$owner)
   if($owner -ne $TargetPid){throw 'Foreground changed during native motion capture'}
   $frame=New-Object System.Drawing.Bitmap(($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top))
   $graphics=[System.Drawing.Graphics]::FromImage($frame)
   try{$graphics.CopyFromScreen($bounds.Left,$bounds.Top,0,0,$frame.Size)}finally{$graphics.Dispose()}
   $frames.Add($frame);$times.Add($watch.Elapsed.TotalMilliseconds);Start-Sleep -Milliseconds 15
  }
  for($i=0;$i -lt $frames.Count;$i++){$frames[$i].Save((Join-Path $taskOutput ('nav-frame-'+$i.ToString('00')+'.png')))}
 }finally{foreach($frame in $frames){$frame.Dispose()}}
 Capture-Preview 'native-project.png'
 Invoke-Preview '导航：用量总览'
 [pscustomobject]@{Pid=$TargetPid;Executable=$taskProcess.Path;WindowHandle=$taskWindow.ToInt64();OldestPosition=$firstPosition;NewestPosition=$lastPosition;CaptureTimesMs=$times;FrameMethod='Native screen samples; timings include capture overhead, not application frame cadence'}|ConvertTo-Json|Set-Content -Encoding UTF8 (Join-Path $taskOutput 'native-desktop.json')
} finally { [void][DenseCaptureNative]::SetThreadDpiAwarenessContext($taskPreviousDpi) }
