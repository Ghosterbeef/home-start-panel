param(
    [switch]$Install,
    [string]$Version = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root "HomeDashboardPanel.cs"
$dashSrc = Join-Path $root "DashboardWindow.cs"
$ico  = Join-Path $root "app.ico"

if ($Install) {
    Stop-Process -Name HomeDashboardPanel -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
    $outDir = Join-Path $env:LOCALAPPDATA "Programs\HomeDashboardPanel"
} else {
    $outDir = Join-Path $root "dist"
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$compileSrc = $src
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $cleanVer = $Version.Trim().TrimStart('v', 'V')
    $parts = $cleanVer.Split('.')
    $asmVer = if ($parts.Count -eq 3) { "$cleanVer.0" } elseif ($parts.Count -eq 2) { "$cleanVer.0.0" } else { $cleanVer }
    $tmpSrc = Join-Path $outDir "_build_src.cs"
    $code = [System.IO.File]::ReadAllText($src, [System.Text.Encoding]::UTF8)
    $code = $code -replace 'public const string CurrentVersion = "[^"]+";', "public const string CurrentVersion = `"$cleanVer`";"
    $code = $code -replace '\[assembly: AssemblyVersion\("[^"]+"\)\]', "[assembly: AssemblyVersion(`"$asmVer`")]"
    $code = $code -replace '\[assembly: AssemblyFileVersion\("[^"]+"\)\]', "[assembly: AssemblyFileVersion(`"$asmVer`")]"
    [System.IO.File]::WriteAllText($tmpSrc, $code, (New-Object System.Text.UTF8Encoding($false)))
    $compileSrc = $tmpSrc
}

$exe = Join-Path $outDir "HomeDashboardPanel.exe"
$fx  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fx\WPF"

& "$fx\csc.exe" /nologo /target:winexe /optimize+ /utf8output /codepage:65001 `
    "/win32icon:$ico" `
    "/out:$exe" `
    "/r:$wpf\PresentationCore.dll" `
    "/r:$wpf\PresentationFramework.dll" `
    "/r:$wpf\WindowsBase.dll" `
    "/r:$wpf\UIAutomationClient.dll" `
    "/r:$wpf\UIAutomationTypes.dll" `
    "/r:$fx\System.Xaml.dll" `
    "/r:$fx\System.Windows.Forms.dll" `
    "/r:$fx\System.Drawing.dll" `
    "/r:$fx\System.Web.Extensions.dll" `
    $compileSrc $dashSrc

if ($LASTEXITCODE -ne 0) { throw "Compilation failed (exit $LASTEXITCODE)" }

if ($compileSrc -ne $src -and (Test-Path $compileSrc)) {
    Remove-Item -Force $compileSrc -ErrorAction SilentlyContinue
}

$hash = (Get-FileHash -Algorithm SHA256 $exe).Hash.ToLowerInvariant()
$sumFile = Join-Path $outDir "SHA256SUMS.txt"
"$hash  HomeDashboardPanel.exe" | Set-Content -Path $sumFile -Encoding Ascii

$fi = Get-Item $exe
Write-Output "Built: $($fi.FullName) ($($fi.Length) bytes)"
Write-Output "SHA256: $hash"
