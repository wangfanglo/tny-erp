param(
    [int]$Index = 0,
    [string]$OutFile = "",
    [string]$ButtonName = "",
    [string]$ExpandName = ""
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes

$dir = "C:\Users\Administrator\Desktop\TNYERP\bin\Debug\net8.0-windows10.0.19041.0"

Add-Type -Namespace W -Name Nav -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int c);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
public struct RECT { public int L,T,R,B; }
'@

function Shot-Screen([IntPtr]$handle, [string]$path) {
    $r = New-Object W.Nav+RECT
    [W.Nav]::GetWindowRect($handle, [ref]$r) | Out-Null
    $w = $r.R - $r.L
    $h = $r.B - $r.T
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $g.Dispose()
    $bmp.Save($path)
    $bmp.Dispose()
    "saved $path"
}

Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 700
$p = Start-Process -FilePath "$dir\TNYERP.exe" -ArgumentList "--page=pricing" -PassThru
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
    if ($p.MainWindowHandle -ne 0) { break }
}
if ($p.MainWindowHandle -eq 0) { throw "window not ready" }
[W.Nav]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
[W.Nav]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
Start-Sleep -Seconds 3

$handle = $p.MainWindowHandle
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)

$btnCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)

if (-not [string]::IsNullOrWhiteSpace($ExpandName)) {
    $expander = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond) |
        Where-Object { $_.Current.Name -eq $ExpandName })
    if ($expander.Count -gt 0) {
        $expander[0].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 1500
        "expanded"
    } else {
        "expander not found"
    }
}

$buttons = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond))
$hit = @($buttons | Where-Object { $_.Current.Name -eq $ButtonName })
"matched=$($hit.Count)"
if ($hit.Count -le $Index) { throw "button not found" }
$hit[$Index].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep -Milliseconds 1500

$menuCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::MenuItem)
$menuItems = @([System.Windows.Automation.AutomationElement]::RootElement.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants, $menuCond))
"menuitems=" + (($menuItems | ForEach-Object { $_.Current.Name }) -join " | ")

Shot-Screen $handle $OutFile