# Troubleshooting

## `running scripts is disabled on this system`

If PowerShell's execution policy blocks `./scripts/setup.ps1`, run it with a one-off process bypass (no global policy change required):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup.ps1
```

## `.NET SDK is not installed or not on PATH`

`scripts/setup.ps1` requires the .NET 10 SDK. Install it using `winget` or the official Microsoft installer, then open a new terminal:

```powershell
winget install Microsoft.DotNet.SDK.10
dotnet --version
```

## `global.json` SDK version mismatch

`global.json` pins `10.0.100` with `rollForward: latestFeature`. Confirm you have a .NET 10.0.x SDK installed (`dotnet --list-sdks`).

## Restore fails due to Central Package Management

All NuGet package versions are managed in `Directory.Packages.props`. Do not add `Version="..."` attributes inside individual `.csproj` files.

## Window appears off-screen on multi-monitor setups

The initial `0.1.0-dev` foundation only queries primary screen metrics (`SystemParameters.PrimaryScreenWidth`). Full multi-monitor and per-monitor DPI v2 placement are planned for the Core Notch milestone in [ROADMAP.md](../../ROADMAP.md).
