# Quick Start

Follow these steps to run the current `0.1.0-dev` Moxi shell from source.

## Prerequisites

- .NET 10 SDK installed and available on `PATH` (see [Development Setup](../development/setup.md)).

## Run

```powershell
# Restore packages
./scripts/setup.ps1

# Build and launch
./scripts/build.ps1 -Configuration Debug
dotnet run --project src/Moxi.App/Moxi.App.csproj
```

## Interacting with the Shell

- Moxi opens as a compact pill at the top center of the primary screen.
- Click **Moxi** to expand or collapse the shell panel (showing the registered `Clock` widget descriptor).
- Press `Esc` to collapse the expanded panel.
- Click **Close** to exit cleanly.
