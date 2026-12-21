#Requires -Version 5.1
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string]$Version,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained,
    [string]$OutputDir = 'artifacts'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $variant = if ($SelfContained) { "$Runtime-self-contained" } else { $Runtime }
    $publishDir = Join-Path $OutputDir "publish-$variant"
    $archiveName = "Moxi-$Version-$variant.zip"
    $archivePath = Join-Path $OutputDir $archiveName
    $checksumPath = "$archivePath.sha256"

    if (Test-Path $publishDir) {
        Remove-Item -Recurse -Force $publishDir
    }
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    $selfContainedArg = if ($SelfContained) { 'true' } else { 'false' }

    dotnet publish src/Moxi.App/Moxi.App.csproj `
        --configuration Release `
        --runtime $Runtime `
        --self-contained $selfContainedArg `
        -p:Version=$Version `
        -p:PublishSingleFile=false `
        --output $publishDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if (Test-Path $archivePath) {
        Remove-Item -Force $archivePath
    }
    Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $archivePath

    $hash = (Get-FileHash -Path $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $archiveName" | Set-Content -Path $checksumPath -Encoding ascii

    Write-Host "Packaged: $archivePath"
    Write-Host "Checksum: $checksumPath"
}
finally {
    Pop-Location
}
