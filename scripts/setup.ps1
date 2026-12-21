#Requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Write-Error '.NET SDK is not installed or not on PATH. Install .NET 10 SDK (see docs/development/setup.md) and re-run this script.'
        exit 1
    }

    Write-Host 'Installed .NET SDK:'
    dotnet --version

    Write-Host 'Restoring NuGet packages...'
    dotnet restore Moxi.sln
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    Write-Host 'Setup complete.'
}
finally {
    Pop-Location
}
