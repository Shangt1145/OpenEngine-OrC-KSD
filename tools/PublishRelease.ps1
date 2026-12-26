param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$FrameworkDependent,
    [switch]$Zip
)

$ErrorActionPreference = "Stop"
$openEngineRoot = Split-Path -Parent $PSScriptRoot
$workspace = Split-Path -Parent $openEngineRoot
$outDir = Join-Path $workspace "dist\OrC-KSD"
$lock = Join-Path $workspace "OrC-KSD-github\tools\Invoke-OrcDotnet.ps1"
$selfContained = if ($FrameworkDependent) { "false" } else { "true" }

if (-not (Test-Path $lock)) { throw "找不到构建锁脚本：$lock" }
if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function Invoke-Locked([string]$commandLine) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $lock -CommandLine $commandLine
    if ($LASTEXITCODE -ne 0) { throw "构建失败（exit=$LASTEXITCODE）：$commandLine" }
}

Invoke-Locked "publish `"$openEngineRoot\Client.csproj`" -c $Configuration -r $Runtime --self-contained $selfContained -o `"$outDir`" -v minimal"
Invoke-Locked "publish `"$openEngineRoot\studio\OrC.Studio.csproj`" -c $Configuration -r $Runtime --self-contained $selfContained -o `"$outDir\studio`" -v minimal"

# 发布包必须自带基础规则包（含 Orc 卡牌、Orcx 动作/小游戏与运行期数据表），否则换机器找不到 v5\kards.core。
$corePackSource = Join-Path $workspace "OrC-KSD-github\packages\kards.core"
$bundledPackTarget = Join-Path $outDir "v5\kards.core"
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $bundledPackTarget) | Out-Null
Copy-Item -LiteralPath $corePackSource -Destination $bundledPackTarget -Recurse -Force

$exe = Join-Path $outDir "Client.exe"
$studioExe = Join-Path $outDir "studio\OrC.Studio.exe"
if (-not (Test-Path $exe)) { throw "发布失败：未生成 $exe" }
if (-not (Test-Path $studioExe)) { throw "发布失败：未生成 $studioExe" }

if ($Zip) {
    $zipPath = Join-Path $workspace "dist\OrC-KSD-$Runtime.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host "ZIP: $zipPath"
}

Write-Host "发布完成：$outDir"
Write-Host "直接双击运行：$exe"
Write-Host "DIY 工坊：$studioExe"
