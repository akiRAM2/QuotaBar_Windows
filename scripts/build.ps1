# Builds dist\QuotaBar\QuotaBar.exe as a self-contained single file (no .NET runtime needed to run it).
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
dotnet publish "$root\src\QuotaBar\QuotaBar.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "$root\dist\QuotaBar"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output "$root\dist\QuotaBar\QuotaBar.exe"
