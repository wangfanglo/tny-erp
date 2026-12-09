param(
    [string]$Page = "pricing",
    [string]$OutFile = "",
    [string]$ExpandName = "",
    [int]$Width = 1366,
    [int]$Height = 768
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
$dir = "C:\Users\Administrator\Desktop\TNYERP\bin\Debug\net8.0-windows10.0.19041.0"

Add-Type -Namespace W -Name N3 -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h,int x,int y,int w,int ht,bool r);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int c);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
public struct RECT { public int L,T,R,B; }
'@

function ShotPrint([IntPtr]$h, [string]$path) {
    $r = New-Object W.N3+RECT
    [W.N3]::GetWindowRect($h, [ref]$r) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [W.N3]::PrintWindow($h, $hdc, 2) | Out-Null
    $g.ReleaseHdc($hdc)
    $g.Dispose()
    $bmp.Save($path)
    $bmp.Dispose()
    "saved $path"
}

Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600
$p = Start-Process -FilePath "$dir\TNYERP.exe" -ArgumentList "--page=$Page" -PassThru
for ($i = 0; $i -lt 24; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
    if ($p.MainWindowHandle -ne 0) { break }
}
if ($p.MainWindowHandle -eq 0) { throw "window not ready" }
$h = $p.MainWindowHandle
[W.N3]::ShowWindow($h, 9) | Out-Null
[W.N3]::MoveWindow($h, 0, 0, $Width, $Height, $true) | Out-Null
[W.N3]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Seconds 3

if (-not [string]::IsNullOrWhiteSpace($ExpandName)) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $hit = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond) |
        Where-Object { $_.Current.Name -eq $ExpandName })
    if ($hit.Count -gt 0) {
        $hit[0].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 1400
        "expanded"
    } else { "expander not found" }
}

ShotPrint $h $OutFile