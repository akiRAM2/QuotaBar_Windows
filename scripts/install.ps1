# Copies the build to %LOCALAPPDATA%\Programs\QuotaBar and starts it.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = "$root\dist\QuotaBar"
if (-not (Test-Path "$source\QuotaBar.exe")) { throw "先に scripts\build.ps1 を実行してください。" }
$target = Join-Path $env:LOCALAPPDATA 'Programs\QuotaBar'
Get-Process QuotaBar -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item "$source\*" $target -Recurse -Force
Start-Process "$target\QuotaBar.exe"
Write-Output "$target\QuotaBar.exe"
