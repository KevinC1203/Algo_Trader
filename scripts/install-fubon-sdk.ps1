#Requires -Version 5.1
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path (Join-Path $Root "AlgoTrader.slnx"))) {
    throw "Run this script from the AlgoTrader repo (expected AlgoTrader.slnx in $Root)."
}
$PkgDir = Join-Path $Root "packages\fubon"
$Nupkg = Join-Path $PkgDir "FubonNeo.2.5.0.nupkg"
$ZipUrl = "https://www.fbs.com.tw/TradeAPI_SDK/fubon_binary/FubonNeo.2.5.0.nupkg.zip"
$ZipPath = Join-Path $env:TEMP "FubonNeo.2.5.0.nupkg.zip"

New-Item -ItemType Directory -Force -Path $PkgDir | Out-Null

if (-not (Test-Path $Nupkg)) {
    Write-Host "Downloading FubonNeo 2.5.0 from Fubon..."
    Invoke-WebRequest -Uri $ZipUrl -OutFile $ZipPath -UseBasicParsing
  Expand-Archive -Path $ZipPath -DestinationPath $PkgDir -Force
    if (-not (Test-Path $Nupkg)) {
        Get-ChildItem $PkgDir -Filter "*.nupkg" | ForEach-Object {
            if ($_.Name -ne "FubonNeo.2.5.0.nupkg") {
                Copy-Item $_.FullName $Nupkg
            }
        }
    }
    Remove-Item $ZipPath -ErrorAction SilentlyContinue
}

$NugetExample = Join-Path $Root "nuget.config.example"
$NugetConfig = Join-Path $Root "nuget.config"
if (-not (Test-Path $NugetConfig)) {
    Copy-Item $NugetExample $NugetConfig
    Write-Host "Created nuget.config from nuget.config.example"
}

Push-Location $Root
dotnet restore AlgoTrader.slnx
dotnet build src\AlgoTrader.Server\AlgoTrader.Server.csproj -v q
Pop-Location

if (-not (Test-Path $Nupkg)) {
    Write-Error "FubonNeo.2.5.0.nupkg is still missing. Download from https://www.fbs.com.tw/TradeAPI/docs/download/download-sdk.txt"
}

Write-Host ""
Write-Host "Fubon SDK 2.5.0 installed at: $Nupkg"
Write-Host "Start Server and check: curl http://127.0.0.1:5188/api/session/sdk"
Write-Host "See docs/fubon-sdk-setup.md for login and test environment."