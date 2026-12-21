# Architecture Overview

Moxi is organized as a small, modular .NET 10 solution that separates platform-agnostic core logic from Windows-specific integration, widget modules, and the WPF application shell.

## Module Dependency Diagram

```mermaid
flowchart TD
    App["Moxi.App (WPF Shell & DI Root)"]
    Platform["Moxi.Platform.Windows (Win32 / WPF Services)"]
    Widgets["Moxi.Widgets (Built-in Widgets)"]
    Core["Moxi.Core (Domain, Config, Abstractions)"]

    App --> Platform
    App --> Widgets
    App --> Core
    Platform --> Core
    Widgets --> Core
```

## Responsibilities

| Project | Target | Responsibility |
| --- | --- | --- |
| `src/Moxi.Core` | `net10.0` | Configuration models (`MoxiSettings`), atomic JSON store (`JsonSettingsStore`), widget contracts (`IMoxiWidget`, `WidgetRegistry`), and platform interfaces (`IPlatformWindowService`, `IAppPaths`). Zero UI or Win32 dependencies. |
| `src/Moxi.Platform.Windows` | `net10.0-windows` | Windows implementations of `IAppPaths` and `IPlatformWindowService`, future Win32 overlay/multi-monitor/tray/shortcut interop. |
| `src/Moxi.Widgets` | `net10.0-windows` | Self-contained widget descriptors and modules (currently `ClockWidgetDescriptor`). |
| `src/Moxi.App` | `net10.0-windows` | Entry point (`Program.cs`), DI container composition, MVVM view models (`NotchViewModel`), and WPF views (`MainWindow`). |

## Architectural Guardrails

- Dependencies flow strictly inward toward `Moxi.Core`.
- No global mutable state; services are wired through `Microsoft.Extensions.DependencyInjection`.
- Keep widgets individually testable and isolated from one another.
- Add abstractions only when driven by real testing or platform boundaries.
