$ErrorActionPreference = "Stop"

$Root = $PSScriptRoot
$AppDir = Join-Path $Root "src\tiktok-mod"
$UiDir = Join-Path $AppDir "UiAssets"
$ProxyDir = Join-Path $Root "src\proxy"
$VpnCore = Join-Path $Root "src\vpn-core"
$SetupDir = Join-Path $Root "src\setup"
$AssetsDir = Join-Path $Root "assets"

$VendorDir = Join-Path $Root "vendor"
$Wv2Core = Join-Path $VendorDir "webview2\lib\net462\Microsoft.Web.WebView2.Core.dll"
$Wv2WinForms = Join-Path $VendorDir "webview2\lib\net462\Microsoft.Web.WebView2.WinForms.dll"
$Wv2Loader = Join-Path $VendorDir "webview2\runtimes\win-x64\native\WebView2Loader.dll"
$XrayDir = Join-Path $VendorDir "xray"
$YtDlpExe = Join-Path $VendorDir "yt-dlp\yt-dlp.exe"
$UbolZip = Join-Path $VendorDir "ubol\uBOLite.edge.zip"

$BuildOut = Join-Path $Root "out"
$ReleaseDir = Join-Path $Root "dist"
$IconIco = Join-Path $AssetsDir "icon.ico"
$IconPng = Join-Path $AssetsDir "icon.png"
$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$Version = "1.1.0"

if (-not (Test-Path $Csc)) { throw "csc.exe not found at $Csc (.NET Framework 4.x required)." }
if (-not (Test-Path $Wv2Core)) { throw "WebView2 SDK not found in vendor\webview2 (see README / workflow)." }
if (-not (Test-Path $UbolZip)) { throw "uBOLite.edge.zip not found in vendor\ubol (see README / workflow)." }

New-Item -ItemType Directory -Force -Path $BuildOut, $ReleaseDir | Out-Null
Get-ChildItem $BuildOut -Recurse -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force

Write-Host "=== 1/4 Compiling TikTokMod.exe ($Version) ==="
$proxySrc = @("Paths.cs", "Logger.cs", "ProxyModels.cs", "ProxyTunnel.cs", "ProxySources.cs", "ProxyChecker.cs") |
  ForEach-Object { Join-Path $ProxyDir $_ }
$vpnSrc = @("VpnModels.cs", "VpnLinkParser.cs", "VpnCatalog.cs", "XrayConfigBuilder.cs", "VpnManager.cs") |
  ForEach-Object { Join-Path $VpnCore $_ }
$appSrc = @("AssemblyInfo.cs", "ExtensionManager.cs", "V3Config.cs", "ProxyManager.cs", "LocalGateway.cs", "VideoDownloader.cs", "MainFormV3.cs", "ProgramV3.cs") |
  ForEach-Object { Join-Path $AppDir $_ }

$appExe = Join-Path $BuildOut "TikTokMod.exe"
& $Csc /nologo /target:winexe /platform:x64 /optimize+ /out:$appExe `
  /win32icon:$IconIco `
  /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
  /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll `
  /reference:$Wv2Core /reference:$Wv2WinForms `
  /resource:"$Wv2Core,Microsoft.Web.WebView2.Core.dll" `
  /resource:"$Wv2WinForms,Microsoft.Web.WebView2.WinForms.dll" `
  /resource:"$Wv2Loader,WebView2Loader.dll" `
  /resource:"$IconIco,icon.ico" /resource:"$IconPng,icon.png" `
  /resource:"$UiDir\hud.html,ui.hud.html" `
  /resource:"$UiDir\hud.css,ui.hud.css" `
  /resource:"$UiDir\hud.js,ui.hud.js" `
  /resource:"$UiDir\hud-bridge.js,ui.hud-bridge.js" `
  /resource:"$UiDir\icons.js,ui.icons.js" `
  $proxySrc $vpnSrc $appSrc
if ($LASTEXITCODE -ne 0) { throw "Failed to compile TikTokMod.exe" }

Write-Host "=== 2/4 Compiling Uninstall.exe ==="
$uninstExe = Join-Path $BuildOut "Uninstall.exe"
& $Csc /nologo /target:winexe /platform:x64 /optimize+ /out:$uninstExe `
  /win32icon:$IconIco /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
  (Join-Path $AppDir "Setup\UninstallerV4.cs")
if ($LASTEXITCODE -ne 0) { throw "Failed to compile Uninstall.exe" }

$xrayFiles = @("xray.exe", "geoip.dat", "geosite.dat", "LICENSE") | ForEach-Object { Join-Path $XrayDir $_ } | Where-Object { Test-Path $_ }
$hasYt = Test-Path $YtDlpExe

Write-Host "=== 3/4 Building Portable EXE + ZIP (with uBlock Origin Lite) ==="
Copy-Item $appExe (Join-Path $ReleaseDir "TikTokMod-Portable-$Version-x64.exe") -Force
$zs = Join-Path $BuildOut "portable-stage"
New-Item -ItemType Directory -Force -Path $zs, (Join-Path $zs "extensions") | Out-Null
Copy-Item $appExe, $Wv2Core, $Wv2WinForms, $Wv2Loader, $IconIco $zs -Force
foreach ($xf in $xrayFiles) { Copy-Item $xf $zs -Force }
if ($hasYt) { Copy-Item $YtDlpExe $zs -Force }
Copy-Item $UbolZip (Join-Path $zs "extensions\uBOLite.edge.zip") -Force
Set-Content -Path (Join-Path $zs "portable.flag") -Value "portable=1" -Encoding ASCII
$pz = Join-Path $ReleaseDir "TikTokMod-Portable-$Version-x64.zip"
if (Test-Path $pz) { Remove-Item $pz -Force }
Compress-Archive -Path "$zs\*" -DestinationPath $pz -CompressionLevel Optimal

Write-Host "=== 4/4 Building Animated Setup EXE ==="
$ps = Join-Path $BuildOut "payload-stage"
New-Item -ItemType Directory -Force -Path $ps, (Join-Path $ps "extensions") | Out-Null
Copy-Item $appExe, $uninstExe, $Wv2Core, $Wv2WinForms, $Wv2Loader, $IconIco $ps -Force
foreach ($xf in $xrayFiles) { Copy-Item $xf $ps -Force }
if ($hasYt) { Copy-Item $YtDlpExe $ps -Force }
Copy-Item $UbolZip (Join-Path $ps "extensions\uBOLite.edge.zip") -Force
$payloadZip = Join-Path $BuildOut "payload-v11.zip"
Compress-Archive -Path "$ps\*" -DestinationPath $payloadZip -CompressionLevel Optimal

$metaJson = Join-Path $BuildOut "setup-meta.json"
$metaObj = @{
  appName = "TikTok Mod"
  appVersion = $Version
  badge = "Обновление · v1.1.0"
  exeName = "TikTokMod.exe"
  uninstExe = "Uninstall.exe"
  regSubKey = "Software\Microsoft\Windows\CurrentVersion\Uninstall\TikTokModPC"
  folderName = "TikTokMod"
  payloadZip = "payload-v11.zip"
  tagline = "Теперь с настоящим расширением uBlock Origin Lite (MV3), прокруткой стрелкой вниз сразу со старта и гибким автопропуском LIVE-стримов."
  desktopDesc = "TikTok Mod v1.1 — uBlock Origin Lite + автопропуск LIVE + прокси / VPN + MP4 HD"
  step2Label = "Распаковка TikTok Mod v1.1 + uBlock + Xray + yt-dlp..."
  accentA = "#25f4ee"
  accentB = "#fe2c55"
  publisher = "TikTok Mod PC"
  features = @(
    "uBlock Origin Lite (MV3)",
    "Стрелка ↓ сразу со старта",
    "Стримы: скип / скрыть",
    "Помнит прокси / VPN"
  )
} | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText($metaJson, $metaObj, (New-Object System.Text.UTF8Encoding($false)))

$setupExe = Join-Path $ReleaseDir "TikTokMod-Setup-$Version-x64.exe"
& $Csc /nologo /target:winexe /platform:x64 /optimize+ /out:$setupExe `
  /win32icon:$IconIco `
  /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
  /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll `
  /reference:$Wv2Core /reference:$Wv2WinForms `
  /resource:"$Wv2Core,Microsoft.Web.WebView2.Core.dll" `
  /resource:"$Wv2WinForms,Microsoft.Web.WebView2.WinForms.dll" `
  /resource:"$Wv2Loader,WebView2Loader.dll" `
  /resource:"$payloadZip,payload-v11.zip" `
  /resource:"$metaJson,setup-meta.json" `
  /resource:"$SetupDir\setup.html,setup.html" `
  /resource:"$SetupDir\setup.css,setup.css" `
  /resource:"$SetupDir\setup.js,setup.js" `
  /resource:"$IconIco,icon.ico" /resource:"$IconPng,icon.png" `
  (Join-Path $SetupDir "AnimatedSetup.cs")
if ($LASTEXITCODE -ne 0) { throw "Failed to compile TikTokMod-Setup.exe" }

$hashLines = Get-ChildItem $ReleaseDir -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | Sort-Object Name | ForEach-Object {
  $h = (Get-FileHash -Algorithm SHA256 -Path $_.FullName).Hash.ToLowerInvariant()
  "$h  $($_.Name)"
}
[System.IO.File]::WriteAllLines((Join-Path $ReleaseDir "SHA256SUMS.txt"), $hashLines, (New-Object System.Text.UTF8Encoding($false)))
Get-ChildItem $ReleaseDir | Select-Object Name, Length | Format-Table -AutoSize
