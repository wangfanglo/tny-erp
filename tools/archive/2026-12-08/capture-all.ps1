param([string]$Pages = "home,jobs,board,order,checkout,customers,pricing,stock,finance")

# 一次构建，多页连拍：build -> makepri -> 逐页启动截图
$ErrorActionPreference = "Stop"
$dotnet = "$env:LOCALAPPDATA\dotnet-winui3\dotnet.exe"
$dir = "C:\Users\Administrator\Desktop\TNYERP\bin\Debug\net8.0-windows10.0.19041.0"
$mk = "C:\Users\Administrator\.nuget\packages\microsoft.windows.sdk.buildtools\10.0.22621.756\bin\10.0.22621.0\x64\makepri.exe"
$stage = "$env:TEMP\pri-cycle"
$root = "C:\Users\Administrator\Desktop\TNYERP"

Set-Location $root
& $dotnet build -c Debug > "$env:TEMP\bcycle.log" 2>&1
Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 1200

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item "$dir\App.xbf" $stage
Copy-Item "$dir\MainWindow.xbf" $stage
foreach ($f in @("Pages", "Themes", "Assets")) { if (Test-Path "$dir\$f") { Copy-Item "$dir\$f" $stage -Recurse } }
Push-Location $stage
& $mk createconfig /cf priconfig.xml /dq en-US /o > $null 2>&1
& $mk new /pr . /cf priconfig.xml /of resources.pri /o > $null 2>&1
Pop-Location
Copy-Item "$stage\resources.pri" "$dir\resources.pri" -Force

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h); [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c); public struct RECT { public int L,T,R,B; }'

$log = @()
foreach ($page in $Pages.Split(",")) {
    $page = $page.Trim()
    if (-not $page) { continue }

    Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 900

    $p = Start-Process -FilePath "$dir\TNYERP.exe" -ArgumentList "--page=$page" -PassThru
    Start-Sleep -Seconds 6
    $q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if (-not $q) { $log += "FAIL $page (exited)"; continue }
    $q.Refresh()
    if ($q.MainWindowHandle -eq 0) { $log += "FAIL $page (no window)"; continue }

    [W.U]::ShowWindow($q.MainWindowHandle, 3) | Out-Null   # SW_MAXIMIZE
    [W.U]::SetForegroundWindow($q.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 1400

    $r = New-Object W.U+RECT
    [W.U]::GetWindowRect($q.MainWindowHandle, [ref]$r) | Out-Null
    $w = $r.R - $r.L; $h = $r.B - $r.T
    $out = Join-Path $root "shots\$page.png"
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()

    $small = $out -replace ".png$", "-s.png"
    python -c "from PIL import Image; im=Image.open(r'$out'); im.thumbnail((1500,1500), Image.LANCZOS); im.save(r'$small')"
    $log += "OK $page ${w}x${h}"
}

Get-Process -Name TNYERP -ErrorAction SilentlyContinue | Stop-Process -Force
$log | Out-File "$env:TEMP\cycle-result.txt" -Encoding utf8
