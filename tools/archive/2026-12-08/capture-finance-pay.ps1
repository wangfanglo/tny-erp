param([string]$OutFile = "C:\Users\Administrator\Desktop\TNYERP\shots\batch1-1366-finance-pay.png")

$ErrorActionPreference = "Stop"
$dir = "C:\Users\Administrator\Desktop\TNYERP\bin\Debug\net8.0-windows10.0.19041.0"

Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600
$p = Start-Process -FilePath "$dir\TNYERP.exe" -ArgumentList "--page=finance" -PassThru
for ($i = 0; $i -lt 24; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
    if ($p.MainWindowHandle -ne 0) { break }
}
if ($p.MainWindowHandle -eq 0) { throw "TNYERP window not ready" }

Add-Type -AssemblyName System.Drawing
Add-Type -Namespace W -Name UCap -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h,int x,int y,int w,int ht,bool r);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int c);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
public struct RECT { public int L,T,R,B; }
'@
$h = $p.MainWindowHandle
[W.UCap]::ShowWindow($h, 9) | Out-Null
[W.UCap]::MoveWindow($h, 0, 0, 1366, 768, $true) | Out-Null
[W.UCap]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Seconds 3

[W.UCap]::SetCursorPos(365, 255) | Out-Null
[W.UCap]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
[W.UCap]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800

$r = New-Object W.UCap+RECT
[W.UCap]::GetWindowRect($h, [ref]$r) | Out-Null
$bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[W.UCap]::PrintWindow($h, $hdc, 2) | Out-Null
$g.ReleaseHdc($hdc)
$g.Dispose()
$bmp.Save($OutFile)
$bmp.Dispose()
Write-Output "captured finance pay tab -> $OutFile"
