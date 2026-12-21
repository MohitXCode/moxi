# Coding Standards

## Formatting and Analyzers

- Rules are enforced via `.editorconfig` and `Directory.Build.props` (`AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`, `Nullable=enable`).
- Verify formatting before submitting a PR:

```powershell
dotnet format Moxi.sln --verify-no-changes --no-restore
```

## C# Conventions

- File-scoped namespaces (`namespace Moxi.Core.Widgets;`).
- `PascalCase` for types, methods, properties, and events.
- `IPascalCase` for interfaces.
- `_camelCase` for `private readonly` fields.
- Prefer `record` types for immutable data and configuration models.
- Always pass `CancellationToken` to async I/O operations.
- Do not suppress analyzer warnings without a brief inline justification explaining why.

## Dependencies

- Pin all package versions in `Directory.Packages.props` only.
- Update `THIRD_PARTY_NOTICES.md` whenever a new package is added.

## Performance Discipline

- Avoid continuous polling loops when native Windows events are available.
- Dispose unmanaged handles, timers, and event subscriptions deterministically.
- Respect `IPlatformWindowService.ShouldReduceMotion()` for animations.
