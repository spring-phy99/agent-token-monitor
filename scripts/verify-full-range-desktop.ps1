param([Parameter(Mandatory=$true)][int]$TargetPid)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class FullRangeNative {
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
 [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h,IntPtr r,IntPtr region,uint flags);
 [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool repaint);
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
 [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
 [DllImport("user32.dll")] public static extern int GetScrollPos(IntPtr h,int bar);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
}
'@
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskExpected = Join-Path $taskRoot 'artifacts\preview-0.9.5\CodexTokenMonitor.exe'
$taskProcess = Get-Process -Id $TargetPid
if ($taskProcess.Path -ne $taskExpected) { throw 'Capture is restricted to the verified classic 0.9.5.' }
for ($i = 0; $i -lt 40 -and $taskProcess.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 250; $taskProcess.Refresh() }
$taskWindow = [FullRangeNative]::FindPreview($TargetPid)
if ($taskWindow -eq [IntPtr]::Zero) { throw 'Classic window is unavailable.' }
$taskOutput = Join-Path $taskRoot 'artifacts\verification\v0.9.5'
$taskPreviousDpi = [FullRangeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
try {
 [void][FullRangeNative]::MoveWindow($taskWindow, 100, 36, 1480, 980, $true)
 [void][FullRangeNative]::SetForegroundWindow($taskWindow)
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
  [void][FullRangeNative]::GetWindowThreadProcessId([FullRangeNative]::GetForegroundWindow(), [ref]$taskForegroundPid)
  if ($taskForegroundPid -ne $TargetPid) { throw 'Preview is not foreground; refusing to capture unrelated desktop contents.' }
  $bounds = New-Object FullRangeNative+Rect
  [void][FullRangeNative]::GetWindowRect($taskWindow, [ref]$bounds)
  $bitmap = New-Object System.Drawing.Bitmap(($bounds.Right-$bounds.Left), ($bounds.Bottom-$bounds.Top))
  $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
  try { $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size); $bitmap.Save((Join-Path $taskOutput $Name)) }
  finally { $graphics.Dispose(); $bitmap.Dispose() }
 }
 function Invoke-Preview([string]$Name) { (Find-Control $Name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 350 }
 function Select-Index([string]$Name,[int]$Index) {
  $control=Find-Control $Name; $handle=[IntPtr]$control.Current.NativeWindowHandle
  foreach($key in (@(0x24)+(@(0x28)*$Index))){[void][FullRangeNative]::PostMessage($handle,0x0100,[IntPtr]$key,[IntPtr]::Zero)}
  Start-Sleep -Milliseconds 350
 }
 Capture-Preview 'initial.png'
 function Find-Chart {
  # Owner-drawn controls are exposed as unnamed panes by the native UIA provider.
  $tool=(Find-Control '用量系列').Current.BoundingRectangle
  $type=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::DataGrid)
  $table=$taskUi.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$type).Current.BoundingRectangle
  $panes=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Pane)
  $candidates=$taskUi.FindAll([System.Windows.Automation.TreeScope]::Descendants,$panes)
  $chart=$candidates|Where-Object { $b=$_.Current.BoundingRectangle; $b.Top -ge $tool.Bottom -and $b.Bottom -le $table.Top -and $b.Width -gt 500 -and $b.Height -gt 100 }|Sort-Object { $_.Current.BoundingRectangle.Width }|Select-Object -First 1
  if($null -eq $chart){throw 'Native chart pane is unavailable'}
  return $chart
 }
 $measurements=@()
 foreach($period in @([pscustomobject]@{Index=0;Name='30days'},[pscustomobject]@{Index=3;Name='7days'},[pscustomobject]@{Index=4;Name='all-history'})) {
  Select-Index '统计日期' $period.Index
  Select-Index '时间粒度' 2
  Start-Sleep -Milliseconds 200
  $chart=Find-Chart
  [void][FullRangeNative]::RedrawWindow($taskWindow,[IntPtr]::Zero,[IntPtr]::Zero,0x185)
  Start-Sleep -Milliseconds 300
  $scrollCondition=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::ScrollBar)
  $scrollCount=$chart.FindAll([System.Windows.Automation.TreeScope]::Descendants,$scrollCondition).Count
  if($scrollCount -ne 0){throw 'Unexpected scrollbar inside the chart'}
  $bounds=$chart.Current.BoundingRectangle
  $measurements+=[pscustomobject]@{Period=$period.Name;ChartTop=$bounds.Top;ChartBottom=$bounds.Bottom;ChartHeight=$bounds.Height;ChartScrollbars=$scrollCount}
  Capture-Preview ('full-range-'+$period.Name+'.png')
 }
 if(@($measurements|Select-Object -ExpandProperty ChartBottom -Unique).Count -ne 1){throw 'Chart baseline moved between selected periods'}
 [pscustomobject]@{Pid=$TargetPid;Executable=$taskProcess.Path;WindowHandle=$taskWindow.ToInt64();Measurements=$measurements;Method='Native full-range desktop checks'}|ConvertTo-Json -Depth 5|Set-Content -Encoding UTF8 (Join-Path $taskOutput 'native-desktop.json')
} finally { [void][FullRangeNative]::SetThreadDpiAwarenessContext($taskPreviousDpi) }
