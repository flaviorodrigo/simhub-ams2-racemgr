[CmdletBinding()]
param(
    [string]$SimHubDir = "C:\Program Files (x86)\SimHub",
    [string]$DatPath = "",
    [switch]$Deploy,
    [string]$FriendsPackDir = ""
)

$ErrorActionPreference = "Stop"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"

if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$gameReaderDll = Join-Path $SimHubDir "GameReaderCommon.dll"
$simHubPluginsDll = Join-Path $SimHubDir "SimHub.Plugins.dll"
$webView2CoreDll = Join-Path $SimHubDir "Microsoft.Web.WebView2.Core.dll"
$webView2WpfDll = Join-Path $SimHubDir "Microsoft.Web.WebView2.Wpf.dll"

foreach ($req in @($gameReaderDll, $simHubPluginsDll, $webView2CoreDll, $webView2WpfDll)) {
    if (-not (Test-Path $req)) {
        throw "Required SimHub assembly not found: $req"
    }
}

if ([string]::IsNullOrWhiteSpace($DatPath)) {
    $DatPath = Join-Path $PSScriptRoot "data\AgyAMS2RealNames.dat"
}
if (-not (Test-Path $DatPath)) {
    throw "AgyAMS2RealNames.dat not found at $DatPath"
}

$distDir = Join-Path $PSScriptRoot "dist"
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

# 1. Build Agy.AMS2RealNames.Plugin.dll
$realNamesCs = Join-Path $PSScriptRoot "src\Agy.AMS2RealNames\AgyAMS2RealNames.cs"
$realNamesOut = Join-Path $distDir "Agy.AMS2RealNames.Plugin.dll"

Write-Host "Building Agy.AMS2RealNames.Plugin.dll..."
& $csc /nologo /target:library `
    "/out:$realNamesOut" `
    "/r:$gameReaderDll" `
    "/r:$simHubPluginsDll" `
    "/resource:$DatPath,AgyAMS2RealNames.dat" `
    $realNamesCs
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile Agy.AMS2RealNames.Plugin.dll"
}

# 2. Build Agy.AMS2SpRecorder.Plugin.dll
$spRecorderCs = Join-Path $PSScriptRoot "src\Agy.AMS2SpRecorder\AgyAMS2SpRecorder.cs"
$spRecorderOut = Join-Path $distDir "Agy.AMS2SpRecorder.Plugin.dll"

Write-Host "Building Agy.AMS2SpRecorder.Plugin.dll..."
& $csc /nologo /target:library `
    "/out:$spRecorderOut" `
    "/r:$gameReaderDll" `
    "/r:$simHubPluginsDll" `
    "/r:$webView2CoreDll" `
    "/r:$webView2WpfDll" `
    "/r:System.Web.Extensions.dll" `
    "/r:System.Net.Http.dll" `
    "/r:System.Xaml.dll" `
    "/r:$wpfDir\PresentationFramework.dll" `
    "/r:$wpfDir\PresentationCore.dll" `
    "/r:$wpfDir\WindowsBase.dll" `
    $spRecorderCs
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile Agy.AMS2SpRecorder.Plugin.dll"
}

Write-Host "Built:"
Get-Item $realNamesOut, $spRecorderOut | Select-Object FullName, Length, LastWriteTime

if ($Deploy) {
    Write-Host "Deploying to $SimHubDir..."
    Copy-Item $realNamesOut (Join-Path $SimHubDir "Agy.AMS2RealNames.Plugin.dll") -Force
    Copy-Item $spRecorderOut (Join-Path $SimHubDir "Agy.AMS2SpRecorder.Plugin.dll") -Force
}

if (-not [string]::IsNullOrWhiteSpace($FriendsPackDir)) {
    Write-Host "Deploying to $FriendsPackDir..."
    Copy-Item $realNamesOut (Join-Path $FriendsPackDir "Agy.AMS2RealNames.Plugin.dll") -Force
    Copy-Item $spRecorderOut (Join-Path $FriendsPackDir "Agy.AMS2SpRecorder.Plugin.dll") -Force
}
