# Run Kards.Ui.OrcxBridge.Tests (xUnit) without hitting testhost sandbox issues.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-bridge-tests.ps1 [-Filter "FullyQualifiedName~OrcxEffectGraphTests"]
# Why: in some sandboxed shells testhost.exe started directly from the repo bin folder is denied
# OpenProcess on its parent; running the copied test binaries from OrC-KSD-github\artifacts works.
param([string]$Filter = "")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$ws = Split-Path -Parent $root
$lock = Join-Path $ws "OrC-KSD-github\tools\Invoke-OrcDotnet.ps1"
$proj = Join-Path $root "tests\Kards.Ui.OrcxBridge.Tests\Kards.Ui.OrcxBridge.Tests.csproj"
$dotnet = "C:\Program Files\dotnet\dotnet.exe"

& powershell -NoProfile -ExecutionPolicy Bypass -File $lock -CommandLine "build `"$proj`" --no-restore -v minimal"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$src = Join-Path $root "tests\Kards.Ui.OrcxBridge.Tests\bin\Debug\net8.0"
$run = Join-Path $ws "OrC-KSD-github\artifacts\bridge-tests-run"
if (Test-Path $run) { Remove-Item -Recurse -Force $run }
Copy-Item -Recurse $src $run

$dll = Join-Path $run "Kards.Ui.OrcxBridge.Tests.dll"
$vstestArgs = @("vstest", $dll)
if ($Filter -ne "") { $vstestArgs += "--TestCaseFilter:$Filter" }
& $dotnet @vstestArgs
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $run -ErrorAction SilentlyContinue
exit $code
