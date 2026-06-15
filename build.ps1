#requires -Version 5.1
<#
.SYNOPSIS
    Build, test, and (optionally) launch the Clarify Windows app.

.DESCRIPTION
    One-command verification for the WPF/.NET 8 app. Must run on Windows with the
    .NET 8 SDK installed (`dotnet --version` should report 8.x or newer).

.PARAMETER Configuration
    Build configuration. Default: Debug.

.PARAMETER NoTest
    Skip the unit-test step.

.PARAMETER Run
    Launch the app after a successful build/test.

.PARAMETER Clean
    Remove bin/obj before building.

.EXAMPLE
    .\build.ps1                 # build + test
    .\build.ps1 -Run            # build + test, then launch
    .\build.ps1 -NoTest -Run    # build + launch, skip tests
    .\build.ps1 -Clean          # clean, then build + test
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [switch]$NoTest,
    [switch]$Run,
    [switch]$Clean
)

$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot

$solution = Join-Path $PSScriptRoot "Clarify.sln"
if (-not (Test-Path $solution)) {
    throw "Solution not found at $solution"
}

function Write-Step($message) {
    Write-Host ""
    Write-Host "==> $message" -ForegroundColor Cyan
}

# Verify the SDK is available and Windows-capable.
Write-Step "Checking .NET SDK"
$sdkVersion = (& dotnet --version) 2>$null
if ($LASTEXITCODE -ne 0) {
    throw "The .NET SDK was not found on PATH. Install .NET 8 SDK from https://dotnet.microsoft.com/download"
}
Write-Host "dotnet $sdkVersion"

if ($Clean) {
    Write-Step "Cleaning bin/obj"
    Get-ChildItem -Path $PSScriptRoot -Include bin, obj -Recurse -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    & dotnet clean $solution -c $Configuration | Out-Host
}

Write-Step "Building ($Configuration)"
& dotnet build $solution -c $Configuration --nologo | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

if (-not $NoTest) {
    Write-Step "Running tests"
    & dotnet test $solution -c $Configuration --nologo --no-build | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

Write-Host ""
Write-Host "Build succeeded." -ForegroundColor Green

if ($Run) {
    $exe = Join-Path $PSScriptRoot "Clarify\bin\$Configuration\net8.0-windows\Clarify.exe"
    if (-not (Test-Path $exe)) {
        throw "Built executable not found at $exe"
    }
    Write-Step "Launching Clarify (tray app — look for the tray icon)"
    Start-Process $exe
}
