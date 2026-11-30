$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
dotnet test "$root\tests\QuotaBar.Tests\QuotaBar.Tests.csproj"
exit $LASTEXITCODE
