param(
    [string]$Page = "jobs",
    [string]$Steps = "1313,240",
    [string]$OutFile = "C:\Users\Administrator\Desktop\TNYERP\shots\click.png"
)

$ErrorActionPreference = "Stop"
$dir = "C:\Users\Administrator\Desktop\TNYERP\bin\Debug\net8.0-windows10.0.19041.0"

Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600
$p = Start-Process -FilePath "$dir\TNYERP.exe" -ArgumentList "--page=$Page" -PassThru
for ($i = 0; $i -lt 24; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
    if ($p.MainWindowHandle -ne 0) { break }
}
if ($p.MainWindowHandle -eq 0) { throw "TNYERP window not ready" }

Add-Type -AssemblyName System.Drawing
Add-Type -Namespace W -Name UCap2 -MemberDefinition @'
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
[W.UCap2]::ShowWindow($h, 9) | Out-Null
[W.UCap2]::MoveWindow($h, 0, 0, 1366, 768, $true) | Out-Null
[W.UCap2]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Seconds 3

$stepList = $Steps -split ';'
$first = $stepList[0] -split ','
[W.UCap2]::SetCursorPos([int]$first[0], [int]$first[1]) | Out-Null
[W.UCap2]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
[W.UCap2]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800

for ($i = 1; $i -lt $stepList.Count; $i++) {
    $pt = $stepList[$i] -split ','
    [W.UCap2]::SetCursorPos([int]$pt[0], [int]$pt[1]) | Out-Null
    [W.UCap2]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
    [W.UCap2]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 1200
}

$r = New-Object W.UCap2+RECT
[W.UCap2]::GetWindowRect($h, [ref]$r) | Out-Null
$bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
$g.Dispose()
$bmp.Save($OutFile)
$bmp.Dispose()
Write-Output "captured first click $Page -> $OutFile"
