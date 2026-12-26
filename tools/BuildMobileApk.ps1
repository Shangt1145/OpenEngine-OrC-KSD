param(
    [string]$Version = "3.0.0-alpha.1",
    [string]$HtmlPath = "",
    [string]$SdkRoot = "",
    [string]$OutputPath = ""
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$openRoot = Split-Path -Parent $scriptDir
$workspace = Split-Path -Parent $openRoot
$androidDir = Join-Path $openRoot "mobile\android"
$buildDir = Join-Path $openRoot "artifacts\mobile-build"

if (-not $SdkRoot) {
    if ($env:ANDROID_HOME) { $SdkRoot = $env:ANDROID_HOME }
    elseif ($env:ANDROID_SDK_ROOT) { $SdkRoot = $env:ANDROID_SDK_ROOT }
    else { $SdkRoot = "H:\AndroidSdk" }
}
if (-not (Test-Path $SdkRoot)) { throw "Android SDK not found: $SdkRoot" }

$buildToolsDir = Get-ChildItem (Join-Path $SdkRoot "build-tools") -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | Select-Object -First 1
if (-not $buildToolsDir) { throw "Android build-tools not found under $SdkRoot" }
$platformDir = Get-ChildItem (Join-Path $SdkRoot "platforms") -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | Select-Object -First 1
if (-not $platformDir) { throw "Android platform not found under $SdkRoot" }
$androidJar = Join-Path $platformDir.FullName "android.jar"
$aapt2 = Join-Path $buildToolsDir.FullName "aapt2.exe"
$d8 = Join-Path $buildToolsDir.FullName "d8.bat"
$zipalign = Join-Path $buildToolsDir.FullName "zipalign.exe"
$apksigner = Join-Path $buildToolsDir.FullName "apksigner.bat"

$javac = (Get-Command javac.exe -ErrorAction SilentlyContinue).Source
if (-not $javac -and $env:JAVA_HOME) { $javac = Join-Path $env:JAVA_HOME "bin\javac.exe" }
if (-not $javac -or -not (Test-Path $javac)) { throw "javac.exe not found (install JDK 17+)" }
$keytool = Join-Path (Split-Path -Parent $javac) "keytool.exe"

if (-not $HtmlPath) {
    $candidates = @(
        (Join-Path $workspace "dist\OrC-KSD-$Version-win-x64\OrC-Mobile.html"),
        (Join-Path $workspace "dist\OrC-Mobile.html"),
        (Join-Path $openRoot "bin\Debug\net10.0-windows\OrC-Mobile.html")
    )
    foreach ($candidate in $candidates) {
        $diySibling = Join-Path (Split-Path -Parent $candidate) "OrC-Mobile-DIY.html"
        if ((Test-Path $candidate) -and (Test-Path $diySibling)) { $HtmlPath = $candidate; break }
    }
}
if (-not $HtmlPath -or -not (Test-Path $HtmlPath)) {
    throw "OrC-Mobile.html / OrC-Mobile-DIY.html not found. Run Client.exe --export-mobile first or pass -HtmlPath."
}
$diyHtmlPath = Join-Path (Split-Path -Parent $HtmlPath) "OrC-Mobile-DIY.html"
if (-not (Test-Path $diyHtmlPath)) { throw "OrC-Mobile-DIY.html not found next to $HtmlPath" }

if (-not $OutputPath) {
    $OutputPath = Join-Path $workspace "dist\mobile\OrC-KSD-Mobile-$Version.apk"
}
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null

if (Test-Path $buildDir) { Remove-Item -Recurse -Force $buildDir }
$assetsDir = Join-Path $buildDir "assets"
$genDir = Join-Path $buildDir "gen"
$classesDir = Join-Path $buildDir "classes"
$dexDir = Join-Path $buildDir "dex"
New-Item -ItemType Directory -Force -Path $assetsDir, $genDir, $classesDir, $dexDir | Out-Null
Copy-Item -LiteralPath $HtmlPath -Destination (Join-Path $assetsDir "OrC-Mobile.html") -Force
Copy-Item -LiteralPath $diyHtmlPath -Destination (Join-Path $assetsDir "OrC-Mobile-DIY.html") -Force

Write-Host "Compiling resources..."
& $aapt2 compile --dir (Join-Path $androidDir "res") -o (Join-Path $buildDir "res.zip")
if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed" }

Write-Host "Linking APK resources..."
& $aapt2 link -o (Join-Path $buildDir "base.apk") -I $androidJar `
    --manifest (Join-Path $androidDir "AndroidManifest.xml") `
    -A $assetsDir --java $genDir `
    (Join-Path $buildDir "res.zip") `
    --min-sdk-version 24 --target-sdk-version 35 `
    --version-code 1 --version-name $Version --auto-add-overlay
if ($LASTEXITCODE -ne 0) { throw "aapt2 link failed" }

Write-Host "Compiling Java..."
$javaSources = @()
$javaSources += Get-ChildItem $genDir -Recurse -Filter *.java | ForEach-Object { $_.FullName }
$javaSources += Join-Path $androidDir "src\com\orckds\mobile\MainActivity.java"
& $javac -encoding UTF-8 -source 8 -target 8 -Xlint:-options -bootclasspath $androidJar -d $classesDir $javaSources
if ($LASTEXITCODE -ne 0) { throw "javac failed" }

Write-Host "Dexing..."
$classFiles = Get-ChildItem $classesDir -Recurse -Filter *.class | ForEach-Object { $_.FullName }
& $d8 --lib $androidJar --min-api 24 --output $dexDir $classFiles
if ($LASTEXITCODE -ne 0) { throw "d8 failed" }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$apkPath = Join-Path $buildDir "base.apk"
$dexPath = Join-Path $dexDir "classes.dex"
$zip = [System.IO.Compression.ZipFile]::Open($apkPath, "Update")
try {
    $entry = $zip.GetEntry("classes.dex")
    if ($entry) { $entry.Delete() }
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $dexPath, "classes.dex", "Optimal") | Out-Null
}
finally { $zip.Dispose() }

Write-Host "Aligning..."
$alignedPath = Join-Path $buildDir "aligned.apk"
& $zipalign -f 4 $apkPath $alignedPath
if ($LASTEXITCODE -ne 0) { throw "zipalign failed" }

Write-Host "Signing..."
$keystore = Join-Path $buildDir "debug.keystore"
if (-not (Test-Path $keystore)) {
    & $keytool -genkeypair -v -keystore $keystore -storepass android -alias androiddebugkey `
        -keypass android -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=OrC-KSD,O=OrC,C=CN"
    if ($LASTEXITCODE -ne 0) { throw "keytool failed" }
}
& $apksigner sign --ks $keystore --ks-key-alias androiddebugkey --ks-pass pass:android --key-pass pass:android --out $OutputPath $alignedPath
if ($LASTEXITCODE -ne 0) { throw "apksigner sign failed" }
& $apksigner verify --verbose $OutputPath
if ($LASTEXITCODE -ne 0) { throw "apksigner verify failed" }

$sizeMb = [math]::Round((Get-Item $OutputPath).Length / 1MB, 1)
Write-Host "APK_OK $OutputPath sizeMb=$sizeMb"
