$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'artifacts\publish'

dotnet run --project (Join-Path $root 'tests\DisplayRotate.Tests\DisplayRotate.Tests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet publish (Join-Path $root 'src\DisplayRotate\DisplayRotate.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -o $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$hash = Get-FileHash (Join-Path $output 'DisplayRotate.exe') -Algorithm SHA256
Write-Host "Built: $output\DisplayRotate.exe"
Write-Host "SHA-256: $($hash.Hash)"
