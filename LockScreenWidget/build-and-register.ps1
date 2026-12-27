param(
    [switch]$PackageZip,
    [switch]$UnregisterOnly,
    [switch]$SelfContained = $true,
    [string]$Version = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $root
$installDir = Join-Path $env:LOCALAPPDATA "Programs\HomeDashboardPanel\LockScreenWidget"

if ($UnregisterOnly) {
    $existing = Get-AppxPackage -Name "HomeStartPanel.LockScreenWidget" -ErrorAction SilentlyContinue
    if ($existing) {
        Stop-Process -Name "HomeStartPanelWidget" -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 300
        Remove-AppxPackage -Package $existing.PackageFullName -ErrorAction SilentlyContinue
    }
    Write-Output "Unregistered HomeStartPanel.LockScreenWidget."
    exit 0
}

# Locate dotnet
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$targetDir = if ($PackageZip) { Join-Path $repoRoot "dist\LockScreenWidget_stage" } else { $installDir }
if ($PackageZip -and (Test-Path $targetDir)) {
    Remove-Item -Recurse -Force $targetDir
}
if (-not $PackageZip) {
    Stop-Process -Name "HomeStartPanelWidget" -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}
New-Item -ItemType Directory -Force -Path $targetDir | Out-Null

$scFlag = if ($SelfContained) { "true" } else { "false" }
Write-Output ("Publishing HomeStartPanelWidget (SelfContained=" + $scFlag + ")...")
& $dotnet publish (Join-Path $root "HomeStartPanelWidget.csproj") -c Release -r win-x64 --self-contained $scFlag -p:DebugType=None -p:DebugSymbols=false -o $targetDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }

# Copy manifest (injecting Version if specified)
$manifestText = [System.IO.File]::ReadAllText((Join-Path $root "AppxManifest.xml"), [System.Text.Encoding]::UTF8)
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $cleanVer = $Version.Trim().TrimStart('v', 'V')
    $parts = $cleanVer.Split('.')
    $appxVer = if ($parts.Count -eq 3) { "$cleanVer.0" } elseif ($parts.Count -eq 2) { "$cleanVer.0.0" } else { $cleanVer }
    $manifestText = [regex]::Replace($manifestText, '(<Identity\b[^>]*\bVersion=")[^"]+(")', "`${1}$appxVer`${2}")
}
[System.IO.File]::WriteAllText((Join-Path $targetDir "AppxManifest.xml"), $manifestText, (New-Object System.Text.UTF8Encoding($false)))

# Generate crisp PNG assets into both Assets/ and Public/Assets/
Add-Type -AssemblyName System.Drawing
$assetsDir = Join-Path $targetDir "Assets"
$pubAssetsDir = Join-Path $targetDir "Public\Assets"
New-Item -ItemType Directory -Force -Path $assetsDir, $pubAssetsDir | Out-Null

function Save-IconPng([string]$outFile, [int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($size * 0.08)
    $w = [float]($size - $pad * 2)
    $r = [float]($w * 0.24)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, $r * 2, $r * 2, 180, 90)
    $path.AddArc($pad + $w - $r * 2, $pad, $r * 2, $r * 2, 270, 90)
    $path.AddArc($pad + $w - $r * 2, $pad + $w - $r * 2, $r * 2, $r * 2, 0, 90)
    $path.AddArc($pad, $pad + $w - $r * 2, $r * 2, $r * 2, 90, 90)
    $path.CloseFigure()

    $bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 24, 28, 34))
    $border = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 52, 211, 153), [float]([Math]::Max(1.5, $size * 0.05)))
    $g.FillPath($bg, $path)
    $g.DrawPath($border, $path)

    $penW = [float]([Math]::Max(1.8, $size * 0.075))
    $housePen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $penW)
    $housePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $housePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $housePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $cx = [float]($size * 0.5)
    $g.DrawLines($housePen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($size * 0.27), ($size * 0.48))),
        (New-Object System.Drawing.PointF($cx, ($size * 0.27))),
        (New-Object System.Drawing.PointF(($size * 0.73), ($size * 0.48)))
    ))
    $g.DrawLines($housePen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($size * 0.34), ($size * 0.45))),
        (New-Object System.Drawing.PointF(($size * 0.34), ($size * 0.72))),
        (New-Object System.Drawing.PointF(($size * 0.66), ($size * 0.72))),
        (New-Object System.Drawing.PointF(($size * 0.66), ($size * 0.45)))
    ))
    $dotR = [float]($size * 0.14)
    $dotBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 52, 211, 153))
    $g.FillEllipse($dotBr, [float]($cx - $dotR / 2), [float]($size * 0.52), $dotR, $dotR)

    $dotBr.Dispose(); $housePen.Dispose(); $border.Dispose(); $bg.Dispose(); $path.Dispose()
    $g.Dispose()
    $bmp.Save($outFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

function Save-PreviewPng([string]$outFile) {
    $bmp = New-Object System.Drawing.Bitmap(300, 146)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::FromArgb(255, 28, 30, 36))
    $fTitle = New-Object System.Drawing.Font("Segoe UI", 11, [System.Drawing.FontStyle]::Bold)
    $fVal   = New-Object System.Drawing.Font("Segoe UI", 15, [System.Drawing.FontStyle]::Bold)
    $fSub   = New-Object System.Drawing.Font("Segoe UI", 9, [System.Drawing.FontStyle]::Regular)
    $brW = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $brM = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 161, 161, 170))
    $g.DrawString("Home Start Panel", $fTitle, $brW, 16, 14)
    $g.DrawString("230 V", $fVal, $brW, 16, 54)
    $g.DrawString("Grid 220V", $fSub, $brM, 16, 84)
    $g.DrawString("98%", $fVal, $brW, 118, 54)
    $g.DrawString("Battery", $fSub, $brM, 118, 84)
    $g.DrawString("WAN", $fVal, $brW, 214, 54)
    $g.DrawString("Internet", $fSub, $brM, 214, 84)
    $fTitle.Dispose(); $fVal.Dispose(); $fSub.Dispose(); $brW.Dispose(); $brM.Dispose()
    $g.Dispose()
    $bmp.Save($outFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

Save-IconPng (Join-Path $assetsDir "StoreLogo.png") 50
Save-IconPng (Join-Path $assetsDir "Square44x44Logo.png") 44
Save-IconPng (Join-Path $assetsDir "Square150x150Logo.png") 150
Save-IconPng (Join-Path $assetsDir "WidgetIcon.png") 64
Save-PreviewPng (Join-Path $assetsDir "WidgetPreview.png")

Copy-Item -Force (Join-Path $assetsDir "*") $pubAssetsDir

if ($PackageZip) {
    $distDir = Join-Path $repoRoot "dist"
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null
    $zipPath = Join-Path $distDir "LockScreenWidget.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Compress-Archive -Path (Join-Path $targetDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
    Remove-Item -Recurse -Force $targetDir

    $hash = (Get-FileHash -Algorithm SHA256 $zipPath).Hash.ToLowerInvariant()
    $sumFile = Join-Path $distDir "SHA256SUMS.txt"
    $existingLines = @()
    if (Test-Path $sumFile) {
        $existingLines = @(Get-Content $sumFile | Where-Object { $_ -and ($_ -notmatch "LockScreenWidget\.zip") })
    }
    $existingLines += "$hash  LockScreenWidget.zip"
    $existingLines | Set-Content -Path $sumFile -Encoding Ascii

    $fi = Get-Item $zipPath
    Write-Output ("Packaged: " + $fi.FullName + " (" + [Math]::Round($fi.Length / 1MB, 2) + " MB)")
    Write-Output ("SHA256: " + $hash)
    exit 0
}

Write-Output "Registering Appx package from $installDir..."
$existing = Get-AppxPackage -Name "HomeStartPanel.LockScreenWidget" -ErrorAction SilentlyContinue
if ($existing) {
    Add-AppxPackage -Register (Join-Path $installDir "AppxManifest.xml") -ForceApplicationShutdown
} else {
    Add-AppxPackage -Register (Join-Path $installDir "AppxManifest.xml")
}
Stop-Process -Name "WidgetService","WidgetBoard" -Force -ErrorAction SilentlyContinue
$pkg = Get-AppxPackage -Name "HomeStartPanel.LockScreenWidget"
Write-Output ("Registered: " + $pkg.PackageFullName + " (Status: " + $pkg.Status + ")")
