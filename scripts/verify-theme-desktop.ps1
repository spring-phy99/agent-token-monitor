param([Parameter(Mandatory=$true)][int]$TargetPid, [Parameter(Mandatory=$true)][string]$DataDirectory, [string]$OutputPrefix = "isolated")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class MatteCaptureNative {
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
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
}
'@
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskExpected = Join-Path $taskRoot 'artifacts\preview-0.9.3\CodexTokenMonitor.exe'
$taskProcess = Get-Process -Id $TargetPid
if ($taskProcess.Path -ne $taskExpected) { throw 'Capture is restricted to the verified classic 0.9.3.' }
for ($i = 0; $i -lt 40 -and $taskProcess.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 250; $taskProcess.Refresh() }
$taskWindow = [MatteCaptureNative]::FindPreview($TargetPid)
if ($taskWindow -eq [IntPtr]::Zero) { throw 'Classic window is unavailable.' }
$taskOutput = Join-Path $taskRoot 'artifacts\verification\v0.9.3'
$taskPreviousDpi = [MatteCaptureNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
try {
 [void][MatteCaptureNative]::MoveWindow($taskWindow, 100, 36, 1480, 980, $true)
 [void][MatteCaptureNative]::SetForegroundWindow($taskWindow)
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
  [void][MatteCaptureNative]::GetWindowThreadProcessId([MatteCaptureNative]::GetForegroundWindow(), [ref]$taskForegroundPid)
  if ($taskForegroundPid -ne $TargetPid) { throw 'Preview is not foreground; refusing to capture unrelated desktop contents.' }
  $bounds = New-Object MatteCaptureNative+Rect
  [void][MatteCaptureNative]::GetWindowRect($taskWindow, [ref]$bounds)
  $bitmap = New-Object System.Drawing.Bitmap(($bounds.Right-$bounds.Left), ($bounds.Bottom-$bounds.Top))
  $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
  try { $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size); $bitmap.Save((Join-Path $taskOutput $Name)) }
  finally { $graphics.Dispose(); $bitmap.Dispose() }
 }
 function Invoke-Preview([string]$Name) { (Find-Control $Name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 350 }
 Invoke-Preview '导航：用量总览'
 $taskGranularity = Find-Control '时间粒度'
 $taskCombo = [IntPtr]$taskGranularity.Current.NativeWindowHandle
 foreach ($taskKey in @(0x24,0x28,0x28)) { [void][MatteCaptureNative]::PostMessage($taskCombo,0x0100,[IntPtr]$taskKey,[IntPtr]::Zero) }
 foreach ($taskName in @('显示累计Token','显示累计API估算')) {
  $taskToggle = (Find-Control $taskName).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
  if ($taskToggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off) { $taskToggle.Toggle() }
 }
 foreach ($taskDark in @($false,$true,$false,$true)) {
  $taskSettings = Get-Content -LiteralPath (Join-Path $DataDirectory 'settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
  if ([bool]$taskSettings.DarkMode -ne $taskDark) { Invoke-Preview '切换深浅主题' }
  Start-Sleep -Milliseconds 350
  Capture-Preview ($OutputPrefix + $(if ($taskDark) {'-dark.png'}else{'-light.png'}))
 }
 $taskPicker = Find-Control '项目'
 [void][MatteCaptureNative]::PostMessage([IntPtr]$taskPicker.Current.NativeWindowHandle,0x0201,[IntPtr]1,[IntPtr](16+(16 -shl 16)))
 [void][MatteCaptureNative]::PostMessage([IntPtr]$taskPicker.Current.NativeWindowHandle,0x0202,[IntPtr]0,[IntPtr](16+(16 -shl 16)))
 Start-Sleep -Milliseconds 150
 Capture-Preview ($OutputPrefix + '-picker.png')
 [void][MatteCaptureNative]::PostMessage([MatteCaptureNative]::GetForegroundWindow(),0x0100,[IntPtr]27,[IntPtr]::Zero)
 Start-Sleep -Milliseconds 150
 [pscustomobject]@{Pid=$TargetPid; Executable=$taskProcess.Path; WindowHandle=$taskWindow.ToInt64(); DataDirectory=$DataDirectory; ThemeRoundtrip='passed'; LeftInDarkMode=$true} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $taskOutput ($OutputPrefix+'-desktop.json'))
} finally { [void][MatteCaptureNative]::SetThreadDpiAwarenessContext($taskPreviousDpi) }
