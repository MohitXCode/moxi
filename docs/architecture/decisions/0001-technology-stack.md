# ADR-0001: Technology Stack

- **Status:** Accepted
- **Date:** 2026-12-21

## Context

Moxi is a native, lightweight Windows 10/11 desktop notch application designed to run continuously in the background, offer smooth expand/collapse interactions, consume minimal memory and idle CPU, and distribute simply through GitHub Releases.

Because the repository was empty at initialization, we needed to select one coherent, long-term maintainable technology stack.

## Options Evaluated

1. **C# + .NET 10 LTS + WPF**
   - Mature, native Windows desktop framework with built-in hardware-accelerated rendering.
   - Straightforward transparent, borderless, topmost overlay windows (`AllowsTransparency`, `WindowStyle="None"`, Win32 `WS_EX_TOOLWINDOW`/`WS_EX_NOACTIVATE` interop) on both Windows 10 and Windows 11.
   - Simple unpackaged distribution (framework-dependent or self-contained archives) with no MSIX requirement.
   - Small dependency footprint and strong tooling.
2. **C# + .NET 10 LTS + WinUI 3 (Windows App SDK)**
   - Modern Fluent controls and Windows Composition APIs.
   - Heavier runtime dependency (Windows App SDK), higher baseline memory overhead, and more fragile workarounds required for transparent, non-activating topmost overlay windows.
   - Greater packaging friction for simple GitHub Release ZIP distribution.
3. **Web-based shell (Electron / Tauri)**
   - Unnecessary browser engine overhead (Electron) or cross-language complexity (Tauri) for a Windows-only utility requiring deep Win32 shell/media/clipboard integration.

## Decision

Adopt **C# + .NET 10 LTS + WPF** with:

- `CommunityToolkit.Mvvm` for lightweight, source-generated MVVM.
- `Microsoft.Extensions.Hosting` and `Microsoft.Extensions.DependencyInjection` for DI and lifecycle management.
- `xUnit` v2 + `Coverlet` for automated testing.
- Central Package Management (`Directory.Packages.props`) and deterministic builds (`Directory.Build.props`).

## Consequences

- **Positive:** Fast startup, reliable transparent overlay support across Windows 10 and 11, clean unpackaged GitHub Release distribution, and straightforward unit testing of platform-agnostic `Moxi.Core`.
- **Negative:** Modern Fluent styling, smooth rounded-corner composition, and Windows 11-style backdrop effects require intentional custom XAML styling and targeted Win32 interop in `Moxi.Platform.Windows`.
- **Follow-up:** Revisit native Win32/DWM backdrop APIs during the Core Notch milestone.
