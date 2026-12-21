# Testing

## Running Tests

```powershell
# Run all unit and integration tests
./scripts/test.ps1 -Configuration Release

# Collect code coverage (Coverlet / Cobertura)
./scripts/test.ps1 -Configuration Release -CollectCoverage

# Run unit tests only (cross-platform net10.0)
dotnet test tests/Moxi.UnitTests/Moxi.UnitTests.csproj --configuration Release
```

## Test Layers

- **Unit tests (`tests/Moxi.UnitTests`):** Fast, deterministic tests targeting `Moxi.Core` (`net10.0`). No filesystem side effects or OS UI dependencies.
- **Integration tests (`tests/Moxi.IntegrationTests`):** Tests combining `Moxi.Core`, `Moxi.Widgets`, and isolated temporary filesystem directories (`net10.0-windows`).
- **Regression tests:** Every confirmed bug fix should include a test reproducing the defect before the fix.
- **UI testing (planned):** Automated UI checks (e.g., UI Automation) will be introduced alongside the interactive notch milestone.
- **Performance testing (planned):** Measure idle CPU, private working set, and cold-start time on reference Windows 10/11 hardware before beta. No benchmark numbers are claimed yet.
- **Manual Windows compatibility checklist:** Before releases, verify launch, expand/collapse, `Esc`, close, DPI scaling (100% / 125% / 150%), and Windows reduced-motion settings on both Windows 10 and Windows 11.
