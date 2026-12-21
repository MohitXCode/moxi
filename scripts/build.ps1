#Requires -Version 5.1
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoRestore
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if (-not $NoRestore) {
        dotnet restore Moxi.sln
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    dotnet build Moxi.sln --configuration $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Build succeeded ($Configuration)."
}
finally {
    Pop-Location
}
