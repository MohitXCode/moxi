# Debugging

## Launching from CLI

```powershell
dotnet run --project src/Moxi.App/Moxi.App.csproj
```

## Launching in an IDE

Open `Moxi.sln`, set `Moxi.App` as the startup project, and start debugging with `Debug | Any CPU`.

## Local Configuration Path

Runtime settings resolve to `%LOCALAPPDATA%\Moxi\settings.json` via `WindowsAppPaths`. Deleting this folder resets local configuration cleanly.

## Common Inspection Points

- `src/Moxi.App/Program.cs` — Dependency injection container and host lifecycle.
- `src/Moxi.App/ViewModels/NotchViewModel.cs` — Expansion state and commands.
- `src/Moxi.App/Views/MainWindow.xaml.cs` — Window placement and keyboard handling.
