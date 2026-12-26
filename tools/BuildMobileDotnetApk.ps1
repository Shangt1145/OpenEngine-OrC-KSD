param(
    [string]$Version = "3.0.0-alpha.2",
    [string]$SdkRoot = "",
    [string]$OutputPath = "",
    [switch]$SkipExport
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$openRoot = Split-Path -Parent $scriptDir
$workspace = Split-Path -Parent $openRoot
$mobileProj = Join-Path $openRoot "mobile\dotnet\OrcMobile.csproj"
$refsDir = Join-Path $openRoot "mobile\dotnet\refs"
$lockScript = Join-Path $workspace "OrC-KSD-github\tools\Invoke-OrcDotnet.ps1"

if (-not $SdkRoot) {
    if ($env:ANDROID_HOME) { $SdkRoot = $env:ANDROID_HOME }
    elseif ($env:ANDROID_SDK_ROOT) { $SdkRoot = $env:ANDROID_SDK_ROOT }
    else { $SdkRoot = "H:\AndroidSdk" }
}
if (-not (Test-Path $SdkRoot)) { throw "Android SDK not found: $SdkRoot" }
$env:ANDROID_HOME = $SdkRoot
$env:ANDROID_SDK_ROOT = $SdkRoot
if (-not $env:JAVA_HOME) {
    $jdk = Get-ChildItem "C:\Program Files\Microsoft" -Directory -Filter "jdk-*" -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if ($jdk) { $env:JAVA_HOME = $jdk.FullName }
}

$dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = "C:\Program Files\dotnet\dotnet.exe" }

if (-not $SkipExport) {
    $clientDll = Join-Path $openRoot "bin\Debug\net10.0-windows\Client.dll"
    if (-not (Test-Path $clientDll)) { throw "Client.dll not found: $clientDll (build Client first)" }
    Write-Host "Exporting mobile HTML..."
    & $dotnet $clientDll --export-mobile | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Client --export-mobile failed" }
}
$battleHtml = Join-Path $openRoot "bin\Debug\net10.0-windows\OrC-Mobile-Battle.html"
$diyHtml = Join-Path $openRoot "bin\Debug\net10.0-windows\OrC-Mobile-DIY.html"
$homeHtml = Join-Path $openRoot "bin\Debug\net10.0-windows\OrC-Mobile.html"
foreach ($f in @($homeHtml, $diyHtml, $battleHtml)) {
    if (-not (Test-Path $f)) { throw "Missing mobile HTML: $f" }
}

Write-Host "Preparing Roslyn script references for Android..."
$runtimePack = Get-ChildItem "C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Runtime.Mono.android-x64" -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^\d+(\.\d+)+' } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $runtimePack) { throw "Microsoft.NETCore.App.Runtime.Mono.android-x64 pack not found (install .NET Android workload)" }
$runtimeLib = Join-Path $runtimePack.FullName "runtimes\android-x64\lib\net10.0"
$coreLib = Join-Path $runtimePack.FullName "runtimes\android-x64\native\System.Private.CoreLib.dll"
if (-not (Test-Path $runtimeLib) -or -not (Test-Path $coreLib)) { throw "Android runtime assemblies not found under $($runtimePack.FullName)" }

New-Item -ItemType Directory -Force -Path $refsDir | Out-Null
Get-ChildItem $refsDir -Filter "*.dll" -ErrorAction SilentlyContinue | Remove-Item -Force
Copy-Item (Join-Path $runtimeLib "*.dll") $refsDir -Force
Copy-Item $coreLib $refsDir -Force
$engineSlot = Join-Path $workspace "OrC-KSD-github\artifacts\slot\bin"
$engineFallback = Join-Path $openRoot "mobile\dotnet\bin\Debug\net10.0-android"
foreach ($name in @("Orc.Kernel.dll", "Orc.Orcx.dll")) {
    $slotFile = if ($name -eq "Orc.Kernel.dll") { Join-Path $engineSlot "Orc.Kernel\debug\$name" } else { Join-Path $engineSlot "Orc.Orcx\debug\$name" }
    $src = if (Test-Path $slotFile) { $slotFile } else { Join-Path $engineFallback $name }
    if (-not (Test-Path $src)) { throw "Engine assembly not found: $name" }
    Copy-Item $src $refsDir -Force
}

Write-Host "Building .NET Android APK..."
$cmd = "build `"$mobileProj`" -c Debug -t:Rebuild -v minimal -p:AndroidSdkDirectory=$SdkRoot"
& powershell -NoProfile -ExecutionPolicy Bypass -File $lockScript -CommandLine $cmd
if ($LASTEXITCODE -ne 0) { throw "Android build failed" }

$apk = Join-Path $openRoot "mobile\dotnet\bin\Debug\net10.0-android\com.orckds.mobile-Signed.apk"
if (-not (Test-Path $apk)) { throw "APK not found: $apk" }
if (-not $OutputPath) {
    $OutputPath = Join-Path $workspace "dist\mobile\OrC-KSD-Mobile-$Version.apk"
}
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
Copy-Item $apk $OutputPath -Force
$hash = (Get-FileHash $OutputPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeMb = [math]::Round((Get-Item $OutputPath).Length / 1MB, 1)
Write-Host "APK_OK $OutputPath sizeMb=$sizeMb sha256=$hash"
