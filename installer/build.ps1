<#
.SYNOPSIS
  Publishes Clarify (self-contained, win-x64) and builds the Inno Setup installer.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 1.0.0
#>
param(
  [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$root      = Split-Path -Parent $PSScriptRoot          # repo root (parent of installer\)
$project   = Join-Path $root "Clarify\Clarify.csproj"
$publishDir = Join-Path $root "publish\v$Version"
$iss       = Join-Path $PSScriptRoot "Clarify.iss"

# 1. Publish self-contained (folder layout keeps the fr/ja/zh-Hans satellite assemblies).
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=false -p:DebugType=none -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# 2. Locate the Inno Setup compiler.
$iscc = @(
  "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
  "${env:ProgramFiles}\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "ISCC.exe not found. Install Inno Setup 6 (winget install JRSoftware.InnoSetup)." }

# 3. Compile the installer.
& $iscc "/DMyAppVersion=$Version" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }

Write-Host "Installer built: $(Join-Path $root "publish\Clarify-Windows-$Version-Setup.exe")"
