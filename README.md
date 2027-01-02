<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/lockups/moxi-lockup-horizontal-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="assets/brand/lockups/moxi-lockup-horizontal-light.svg" />
    <img src="assets/brand/symbol/moxi-symbol-app.svg" alt="Moxi — Your desktop, simplified." width="210" />
  </picture>
  <p><strong>Your desktop, simplified.</strong></p>
  <p>
    Moxi is a lightweight, open-source dynamic notch for Windows that brings media controls and everyday productivity tools to the top of your screen.
  </p>
  <p>
    <a href="https://github.com/MohitXCode/moxi/actions/workflows/ci.yml"><img src="https://github.com/MohitXCode/moxi/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI" /></a>
    <a href="https://github.com/MohitXCode/moxi/actions/workflows/codeql.yml"><img src="https://github.com/MohitXCode/moxi/actions/workflows/codeql.yml/badge.svg?branch=main" alt="CodeQL" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT License" /></a>
    <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4.svg" alt="Windows 10 and 11" />
    <img src="https://img.shields.io/badge/status-Pre--Alpha%20(0.1.0--dev)-informational.svg" alt="Status: Pre-Alpha (0.1.0-dev)" />
  </p>
</div>

> **Development status:** Moxi is currently **Pre-Alpha (`0.1.0-dev`)**. There are no public binary releases yet. Builds from `main` are available by compiling from source below.

## Overview

Moxi attaches unobtrusively to the top center of your display on Windows 10 and Windows 11, expanding smoothly when you interact with it and staying out of your way when you do not.

Core priorities:

- **Performance:** Event-driven updates, minute-aligned clock ticks, and minimal idle overhead.
- **Privacy:** Local-first design with no accounts, tracking, telemetry, or required cloud services.
- **Native integration:** Built with C#, .NET 10 LTS, WPF, Win32 overlay interop, and Windows GSMTC.
- **Maintainability:** Clean modular architecture separating `Moxi.Core` from platform and UI code.

## Current Features vs. Planned Features

### Implemented in `0.1.0-dev`

- **Dynamic notch shell:** Seamless black curved-shoulder vector geometry (`176×34` collapsed → `380×224` expanded) with smooth easing, hover-intent delay, click toggle, `Esc` collapse, pin mode, and dark right-click context menu.
- **System-wide media player (Windows GSMTC):** Automatically detects active playback from compatible apps (Spotify, Chrome, Edge, Firefox, Apple Music, VLC, Media Player) with rounded album artwork, artwork-derived accent color, truncated title/artist metadata, drag-to-seek progress bar, live/unknown-duration support, vector transport controls, and multi-session switching (including duplicate app instances).
- **Privacy-first clipboard history (opt-in, memory-only):** Disabled by default with a first-use consent screen. Event-driven (`WM_CLIPBOARDUPDATE`), stores up to 25 recent plain-text copies strictly in memory (cleared on exit), respects Windows exclusion markers, and includes search, pinning, copying, deletion, pause/resume, and inline clear confirmation.
- **Temporary File Shelf (memory-only):** Drag up to 12 local files or folders onto the notch (or pick via `Add files…`) and drag them back out with `DragDropEffects.Copy` only. Features Hybrid D file-type badges (`[PDF]`, `[IMG]`, `[ZIP]`, etc.), extension-preserving filename truncation, minimal parent-folder disambiguation for duplicate filenames, live incoming drop preview (`Add N files`, `Already on shelf`, `Shelf full`, `Unsupported location`), and full keyboard navigation (`Arrows`, `Home`/`End`, `Ctrl+A`, `Delete`, `Esc`). Originals are never copied, moved, modified, deleted, read, or uploaded; UNC/device/network paths are rejected; cleared on exit.
- **Quick Notes (local, DPAPI-encrypted):** Create, edit, search, pin, copy, and delete up to 100 plain-text notes (20,000 chars max) with 500 ms debounced autosave, atomic writes, corrupted-storage backup preservation, undo delete, and keyboard shortcuts (`Ctrl+N`, `Ctrl+S`, `Ctrl+F`, `Esc`). Encrypted at rest via Windows DPAPI (`CurrentUser`) at `%LOCALAPPDATA%\Moxi\notes\notes.dat`.
- **Focus Timer (local Pomodoro):** Monotonic + UTC-deadline countdown engine with Start/Pause/Resume/Reset/Skip, presets (`15m`/`25m`/`45m`/`60m`/`Custom`), 4-session long-break cycle, sleep/resume and restart recovery, optional tray notifications & completion sound, local daily/total stats (`%LOCALAPPDATA%\Moxi\timer.json`), collapsed timer pill & combined media+timer pill, and scoped shortcuts (`Space`, `R`, `S`, `Esc`).
- **System Monitor (local, zero-admin):** Lightweight `1.5s` resource overview inside the `More` (`⋯`) menu showing CPU (`GetSystemTimes`), physical RAM (`GlobalMemoryStatusEx`, GiB), network download/upload throughput (bytes/s, excluding loopback/tunnel), disk read/write activity (PDH English counters), and battery/power status (hidden on desktops). Sampling stops immediately when hidden, collapsed, switched away, or suspended. Zero WMI, zero persistence, zero personal/network identifiers.
- **Offline monthly Calendar & scalable `More` navigation:** 6×7 monthly grid with today/selected highlights, relative date distance, localized headers, configurable first day of week (`System`/`Monday`/`Sunday`), optional ISO-8601 week numbers, midnight rollover, and keyboard navigation (`Arrows`, `PageUp`/`PageDown`, `Home`, `Esc`). Accessed via the compact `More` (`⋯`) overflow menu alongside `Clipboard`, `File Shelf`, and `System Monitor`.
- **Minimal live clock & date:** Displayed cleanly when no media session is active.
- **Native Windows integration:** `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` overlay styles, multi-monitor enumeration with Per-Monitor V2 DPI awareness, display/resume repositioning, monochrome system tray menu, `Ctrl+Alt+Space` global shortcut, single-instance guard, and reduced-motion support.
- **Native Settings window (Phase 10A–10E, 12F.2–12F.7):** Single-instance, lazy-created `780×560` (min `640×460`) Hybrid D + A/C WPF window (`Settings…` from Tray, Notch context menu, or `More` menu) with a responsive `208` DIP sidebar that collapses to a `56` DIP icon rail below `700` DIP, **General**, **Appearance** (live System/Dark/Light themes, DWM title bar, accents, opacity, geometry, motion, synthetic preview), **Widgets** (Primary/More/Hidden placement, reordering, live navigation preview, default widget, auto-media toggle, isolated reset), **Behavior** (opt-in Windows startup, start hidden in tray, display selection, horizontal positioning, fullscreen suppression), **Shortcuts** (customizable `RegisterHotKey` global shortcuts), **Privacy & Data** (local-first overview, category-first local data management with contextual actions, on-demand store sizes, targeted deletion/reset, UTF-8 Markdown/JSON Quick Notes export, strictly allowlisted diagnostic report), **About** (product identity, authoritative version, grouped Project/Support/Legal resources), upgraded multi-term section-badged local search (`Ctrl+F`) with destination navigation, persistent shell-level feedback banner, and schema v4 migration.
- **Local configuration & testing:** Atomic JSON settings store (`%LOCALAPPDATA%\Moxi\settings.json`) with serialized `MoxiSettingsService`, widget registry, unit & integration test suites (786 tests), and PowerShell build/test/package scripts (framework-dependent and self-contained `win-x64`).
- **Accessibility & keyboard navigation (Phase 11C):** Intentional keyboard activation (`Ctrl+Alt+Space`), consistent `Tab`/`Shift+Tab`/`Enter`/`Space`/`Esc` hierarchy, visible rounded focus indicators, keyboard-accessible Media seek (`Left`/`Right`/`Home`/`End`), Calendar (`Arrows`/`PageUp`/`PageDown`/`Home`), Clipboard (`Up`/`Down`/`Enter`), adaptive `ScrollViewer` + `WrapPanel` Clipboard footer, High Contrast `SystemColors` mapping, and restrained UIA live-region announcements. See [Accessibility](docs/design/accessibility.md) and [Windows Compatibility](docs/windows-compatibility.md).

### Planned Features (Not Yet Implemented)

- Optional weather integration
- Optional automatic update checks

Track progress in [ROADMAP.md](ROADMAP.md).

## System Requirements

- **OS:** Windows 10 version 2004 (Build 19041) or later (64-bit), or Windows 11 (64-bit)
- **Runtime (framework-dependent builds):** .NET 10 Desktop Runtime (self-contained builds include the runtime)
- **Building from source:** .NET 10 SDK (see `global.json`) and PowerShell 5.1+

## Installation

No public binary release is published yet. Future releases will be distributed via [GitHub Releases](https://github.com/MohitXCode/moxi/releases) with SHA-256 checksums.

For now, build and run from source.

## Development Setup & Build

```powershell
# Clone the repository
git clone https://github.com/MohitXCode/moxi.git
cd moxi

# Restore packages
./scripts/setup.ps1

# Build in Release configuration
./scripts/build.ps1 -Configuration Release

# Run automated tests
./scripts/test.ps1 -Configuration Release

# Launch Moxi
dotnet run --project src/Moxi.App/Moxi.App.csproj
```

To package a `win-x64` release archive with a SHA-256 checksum:

```powershell
# Framework-dependent
./scripts/package.ps1 -Version 0.1.0-dev -Runtime win-x64

# Self-contained (no separate .NET runtime required)
./scripts/package.ps1 -Version 0.1.0-dev -Runtime win-x64 -SelfContained
```

## Privacy Principles

Moxi is built local-first: no user accounts, no telemetry, and no network requests. Active media metadata and artwork are read in memory directly from Windows GSMTC — no listening history is stored or uploaded. See [PRIVACY.md](PRIVACY.md) for details.

## Documentation

Central index: [docs/README.md](docs/README.md)

- **Getting Started:** [Installation](docs/getting-started/installation.md) &middot; [Quick Start](docs/getting-started/quick-start.md) &middot; [Troubleshooting](docs/getting-started/troubleshooting.md)
- **Development:** [Setup](docs/development/setup.md) &middot; [Build](docs/development/build.md) &middot; [Testing](docs/development/testing.md) &middot; [Debugging](docs/development/debugging.md) &middot; [Coding Standards](docs/development/coding-standards.md)
- **Architecture:** [Overview](docs/architecture/overview.md) &middot; [Lifecycle](docs/architecture/application-lifecycle.md) &middot; [Widget System](docs/architecture/widget-system.md) &middot; [ADR-0001](docs/architecture/decisions/0001-technology-stack.md)
- **Design:** [Design Principles](docs/design/design-principles.md) &middot; [Accessibility](docs/design/accessibility.md) &middot; [Animations](docs/design/animations.md)
- **Maintainers:** [Release Process](docs/maintainers/release-process.md) &middot; [Repository Settings](docs/maintainers/repository-settings.md) &middot; [Maintenance](docs/maintainers/maintenance.md)

## Contributing, Security & Support

- **Contributing:** Read [CONTRIBUTING.md](CONTRIBUTING.md) and our [Code of Conduct](CODE_OF_CONDUCT.md). Open a [pull request](https://github.com/MohitXCode/moxi/pulls) or [issue](https://github.com/MohitXCode/moxi/issues).
- **Security:** Report vulnerabilities privately following [SECURITY.md](SECURITY.md).
- **Support:** See [SUPPORT.md](SUPPORT.md).

## License

Licensed under the [MIT License](LICENSE). Third-party packages are documented in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
