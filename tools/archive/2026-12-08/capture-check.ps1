param([string]$OutDir = "C:\Users\Administrator\Desktop\TNYERP\shots")

$ErrorActionPreference = "Stop"
$dir = "C:\Users\Administrator\Desktop\TNYERP\bin\Debug\net8.0-windows10.0.19041.0"
$pages = @("home","order","quotes","jobs","checkout","board","customers","pricing","stock","outsource","dictionary","finance","settings")
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h); [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r); public struct RECT { public int L,T,R,B; }'

foreach ($page in $pages) {
    Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 700
    $p = Start-Process -FilePath "$dir\TNYERP.exe" -ArgumentList "--page=$page" -PassThru
    $q = $null
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 500
        $q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
        if ($q -and $q.MainWindowHandle -ne 0) { break }
    }
    if (-not $q -or $q.MainWindowHandle -eq 0) { "FAIL $page no window" | Write-Output; continue }
    $q.Refresh()
    [W.U]::SetForegroundWindow($q.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 900
    $r = New-Object W.U+RECT
    [W.U]::GetWindowRect($q.MainWindowHandle, [ref]$r) | Out-Null
    $w = $r.R - $r.L; $h = $r.B - $r.T
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
    $out = Join-Path $OutDir ("check-$page.png")
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    "OK $page ${w}x${h}" | Write-Output
}
