#Requires -Version 5.1
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild,
    [switch]$CollectCoverage
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $argsList = @('test', 'Moxi.sln', '--configuration', $Configuration, '--verbosity', 'normal', '--logger', 'trx', '--results-directory', 'TestResults')
    if ($NoBuild) {
        $argsList += '--no-build'
    }
    if ($CollectCoverage) {
        $argsList += @('--collect', 'XPlat Code Coverage')
    }

    dotnet @argsList
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Tests passed ($Configuration)."
}
finally {
    Pop-Location
}
