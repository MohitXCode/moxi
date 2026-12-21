# AGENTS.md

Instructions for AI coding agents working in the **Moxi** repository.

## Product Overview

- **Product:** Moxi (`moxi`) — "Your desktop, simplified."
- **Type:** Lightweight, native Windows 10/11 desktop notch productivity application.
- **Model:** Public open-source, MIT license, distributed via GitHub Releases.
- **Status:** Pre-Alpha (`0.1.0-dev`). Do not claim planned features are implemented until built and verified.

## Repository Layout

- `src/Moxi.Core/` — Platform-agnostic domain models, settings, abstractions, and widget registry (`net10.0`).
- `src/Moxi.Platform.Windows/` — Windows-specific implementations (`net10.0-windows`, WPF/Win32 interop).
- `src/Moxi.Widgets/` — Self-contained widget descriptors and modules (`net10.0-windows`).
- `src/Moxi.App/` — WPF entry point, DI composition root, views, and view models (`net10.0-windows`).
- `tests/Moxi.UnitTests/` — Fast, deterministic unit tests for `Moxi.Core` (`net10.0`).
- `tests/Moxi.IntegrationTests/` — Integration tests across core, widgets, and filesystem (`net10.0-windows`).
- `scripts/` — PowerShell automation (`setup.ps1`, `build.ps1`, `test.ps1`, `package.ps1`).
- `docs/` — Authoritative documentation tree indexed at `docs/README.md`.
- `.github/` — Issue forms, PR template, Dependabot, CODEOWNERS, and Actions workflows.

## Architecture Boundaries

```text
Moxi.App -> Moxi.Core, Moxi.Platform.Windows, Moxi.Widgets
Moxi.Platform.Windows -> Moxi.Core
Moxi.Widgets -> Moxi.Core
Moxi.Core -> (no project references)
```

- Keep `Moxi.Core` free of WPF, Win32, and UI framework references.
- Isolate Win32 P/Invoke and OS-specific APIs inside `Moxi.Platform.Windows`.
- Use MVVM (`CommunityToolkit.Mvvm`) in `Moxi.App` and register services via DI in `Program.cs`.
- Avoid circular dependencies, global mutable state, and unnecessary abstractions.

## Technology Stack

- C# with nullable reference types enabled (`<Nullable>enable</Nullable>`)
- .NET 10 LTS (`global.json` pins `10.0.100`, `rollForward: latestFeature`)
- WPF (Windows desktop UI)
- `CommunityToolkit.Mvvm`
- `Microsoft.Extensions.Hosting` and `Microsoft.Extensions.DependencyInjection`
- xUnit v2 + Coverlet
- Central Package Management (`Directory.Packages.props`)

## Common Commands

```powershell
# Restore packages
dotnet restore Moxi.sln

# Check formatting
dotnet format Moxi.sln --verify-no-changes --no-restore

# Build (Release)
dotnet build Moxi.sln --configuration Release --no-restore

# Run tests (Release)
dotnet test Moxi.sln --configuration Release --no-build

# Package win-x64 release archive + SHA-256
./scripts/package.ps1 -Version 0.1.0-dev -Runtime win-x64
```

## Working Rules

1. **Inspect before editing:** Read relevant code, callers, and tests first.
2. **Preserve existing behavior:** Keep changes minimal and strictly scoped to the task.
3. **No speculative bloat:** Do not add cloud services, databases, telemetry, auth, or unused dependencies.
4. **No unrelated formatting changes:** Match `.editorconfig` and only touch lines needed for the task.
5. **Security and privacy:** Never commit secrets, certificates, tokens, private paths, or real clipboard data.
6. **Honesty in verification:** Never fabricate test results or claim unexecuted checks passed.
7. **Keep docs synchronized:** Update relevant `docs/`, `CHANGELOG.md`, or `ROADMAP.md` alongside behavior changes.
8. **Clean up:** Remove temporary files and debugging artifacts before finishing.

## Performance & Accessibility Expectations

- Prefer event-driven updates over polling loops.
- Dispose unmanaged handles, timers, and event subscriptions cleanly.
- Support cancellation tokens for background operations.
- Respect Windows reduced-motion settings (`IPlatformWindowService.ShouldReduceMotion()`).
- Provide `AutomationProperties.Name` and keyboard navigation on interactive controls.

## Dependency Management

- Add and update NuGet package versions **only** in `Directory.Packages.props`.
- Never pin versions directly inside individual `.csproj` files.
- Document new third-party dependencies in `THIRD_PARTY_NOTICES.md`.

## Definition of Done

- Code compiles cleanly with no new warnings.
- Relevant unit or integration tests are added and pass (or gaps are explicitly reported if the environment lacks the .NET SDK).
- Formatting complies with `.editorconfig`.
- Internal documentation links remain valid.
- No temporary files, secrets, or dead code remain in the working tree.
