$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot

dotnet run --project (Join-Path $projectRoot 'tests\DisplayRotate.Tests\DisplayRotate.Tests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet publish (Join-Path $projectRoot 'src\DisplayRotate.WinUI\DisplayRotate.WinUI.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:WindowsAppSDKSelfContained=true -p:EnableMsixTooling=true `
    -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=None `
    -o (Join-Path $projectRoot 'artifacts\publish-winui')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Get-FileHash (Join-Path $projectRoot 'artifacts\publish-winui\DisplayRotate.WinUI.exe') -Algorithm SHA256
