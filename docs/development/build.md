# Build

Moxi uses centralized MSBuild configuration in `Directory.Build.props` and Central Package Management in `Directory.Packages.props`.

## Build Scripts

```powershell
# Debug build
./scripts/build.ps1 -Configuration Debug

# Release build (matches CI)
./scripts/build.ps1 -Configuration Release

# Skip restore if packages are already restored
./scripts/build.ps1 -Configuration Release -NoRestore
```

## Direct .NET CLI Commands

```powershell
dotnet restore Moxi.sln
dotnet build Moxi.sln --configuration Release --no-restore
```

## Packaging a Release Archive

```powershell
# Framework-dependent win-x64 package (requires .NET 10 Desktop Runtime)
./scripts/package.ps1 -Version 0.1.0-dev -Runtime win-x64 -OutputDir artifacts

# Self-contained win-x64 package (no separate .NET runtime required)
./scripts/package.ps1 -Version 0.1.0-dev -Runtime win-x64 -SelfContained -OutputDir artifacts
```

This publishes the selected variant to `artifacts/publish-win-x64` (or `artifacts/publish-win-x64-self-contained`), compresses it to a versioned ZIP archive, and writes its `.sha256` checksum.
