# Moxi Roadmap

This roadmap tracks Moxi's planned evolution from initial foundation to stable release. Only completed, verified items are checked off.

## 1. Foundation (Current — `0.1.0-dev`)

- [x] Establish repository structure and open-source governance files
- [x] Select and document technology stack ([ADR-0001](docs/architecture/decisions/0001-technology-stack.md))
- [x] Create modular solution (`Moxi.Core`, `Moxi.Platform.Windows`, `Moxi.Widgets`, `Moxi.App`)
- [x] Implement minimal launchable WPF shell and atomic JSON settings store
- [x] Add unit and integration test projects
- [x] Configure CI, CodeQL, dependency review, Dependabot, and draft release workflows
- [x] Verify build, formatting, and test suite on a machine with .NET 10 SDK installed
- [x] Confirm copyright holder and repository owner handles (`LICENSE`, `CODEOWNERS`)

## 2. Core Notch Experience

- [x] Win32 extended window styles (`WS_EX_TOOLWINDOW`, `WS_EX_NOACTIVATE`) for non-intrusive overlay behavior
- [x] Smooth hover and click expand/collapse transitions respecting reduced motion
- [x] Multi-monitor enumeration and per-monitor DPI v2 placement
- [x] System tray icon with quick settings and exit menu
- [x] Global keyboard shortcut registration (`Ctrl+Alt+Space`)
- [x] Sleep, resume, and display-change handling
- [x] Symmetrical curved-shoulder notch geometry and centralized WPF design system (`Themes/*`)
- [x] Live clock & date surface, pinned state, and dark right-click context menu
- [ ] Manual verification across mixed-DPI multi-monitor hardware and Windows 10

## 3. Productivity Widgets

- [x] Calendar and clock display in the notch shell (live minute-aligned clock & date, offline monthly calendar with ISO week numbers and configurable first day of week)
- [x] Media playback controls (Windows Global System Media Transport Controls)
- [x] Opt-in clipboard history (memory-only, event-driven `WM_CLIPBOARDUPDATE`, search, pin, copy, delete, clear confirmation)
- [x] Focus timer widget (Pomodoro engine, monotonic + UTC deadline recovery, sleep/resume, optional tray notification & sound, local daily stats)
- [x] Quick notes (local-only, DPAPI CurrentUser encrypted storage, debounced autosave, search, pin, undo delete)
- [x] System resource monitoring (event/low-frequency sampling: `GetSystemTimes`, `GlobalMemoryStatusEx`, `GetSystemPowerStatus`, `NetworkInterface` counters, PDH disk activity; 1.5s sampling only while visible)
- [x] File shelf and drag-and-drop (memory-only path references, max 12 items, native copy-only drag-out, UNC/device/network rejection)
- [ ] Optional weather integration

## 4. Customization

- [x] Light, dark, and system theme switching (Phase 10B: live `ThemeService`, custom accent/background hex, surface-only opacity, geometry bounds, motion intensity, live synthetic preview, DWM title bar)
- [x] Configurable widget ordering and visibility (Phase 10C: **Widgets** Settings page, Primary/More/Hidden groups, live preview, default widget, `AutoShowActiveMedia`, transactional reset, schema v3 migration)
- [x] Startup launch preference (opt-in) (Phase 10D: per-user `HKCU\...\Run` registration respecting `StartupApproved\Run`, Debug/temp/missing-exe guard, start hidden in tray with visible fallback)
- [x] Customizable keyboard shortcuts (Phase 10D: **Shortcuts** Settings page, transactional `RegisterHotKey` for Toggle notch / Show-hide / Pin / Open Settings, live recording, conflict preservation, rollback on save failure)
- [x] Settings UI backed by `JsonSettingsStore` (Phase 10A–10E: standalone `SettingsWindow`, `General`, `Appearance`, `Widgets`, `Behavior`, `Shortcuts`, `Privacy & Data`, `About`, local search, schema v4 migration & validation)

## 5. Performance and Accessibility

- [x] Measure idle CPU (60s Release window: 0.104% 1-core; Phase 11A.1 continuous WPF Dispatcher `app.Run` 3x median `0.833%` 1-core / `0.34 MB` alloc), memory, and optimize playback bar animations (`ScaleTransform.ScaleY`)
- [x] Sustained Release-mode startup/shutdown and active playback benchmarks (Phase 11A.1 5x Release `startup-only`: `InitAndShowMs` median `630.40 ms` [`616.80–652.06 ms`], `ShutdownMs` median `17.21 ms` [`17.06–18.38 ms`]; 60s continuous WPF Dispatcher Release: collapsed `4.635%` 1-core / `7.06 MB`, expanded `3.098%` / `6.10 MB`, paused `0.703%` / `0.28 MB`, hidden `0.547%` / `0.30 MB`)
- [x] Sustained Release-mode active focus timer and combined media+timer benchmarks (Phase 11A.1 60s continuous WPF Dispatcher Release: active timer `2.422%` 1-core / `2.20 MB`; Media + Timer `0.807%` / `2.46 MB`; Monitor + Media + Timer 3x median `1.172%` 1-core / `4.94 MB` alloc vs `1.302%` / `8.35 MB` baseline, `-40.8%` alloc)
- [x] Sustained Release-mode active System Monitor, widget-switching, and allocation-attribution benchmarks (Phase 11A.1: `WindowsSystemMetricsProvider` 3x 100-sample micro `9.094 ms` / `106.65 KB` → `0.451 ms` / `27.56 KB` per sample, `-95.0%` latency / `-74.2%` alloc; 60s active System Monitor `D18` 3x median `1.120%` 1-core / `4.64 MB` alloc vs `1.354%` / `7.36 MB` baseline, `-37.0%` alloc; sustained 2/sec notch widget switching `E22` 3x median `9.192%` / `68.41 MB` vs `8.775%` / `69.73 MB`; `WidgetsSettingsViewModel` 114 ops without WPF UI `4.233 MB` in-memory / `4.351 MB` disk vs `423.61–797.86 MB/min` with live `MainWindow` visual rendering)
- [ ] Calendar high-contrast compatibility, long localized month title rendering, and live `More` menu visual verification
- [ ] Physical display power-off and wake testing
- [ ] Sleep and resume testing
- [ ] Mixed-DPI multi-monitor testing
- [ ] Real Spotify, Chrome, Edge, and VLC integration testing
- [ ] Clipboard contention and password-manager exclusion marker compatibility testing
- [ ] Physical drag-and-drop compatibility across external apps, removable-drive ejection, cloud-placeholder validation, and async rejection behavior
- [ ] Disk-full and read-only storage recovery, Windows shutdown with pending note saves, and long-duration note editing stability
- [ ] Active Settings-open 60s performance matrix:
  - Settings General idle
  - Settings About idle
  - Appearance idle
  - Expanded preview idle
  - Repeated theme switching
  - Repeated geometry adjustments
  - Post-Settings idle
  - Phase 11 performance follow-ups (observed during 60s Phase 10C Release benchmarks; not classified as confirmed leaks without longer-duration profiling):
    - Sustained actual notch widget switching
    - Private memory growth during the 60s real notch widget switching run (`75.47 MB` → `132.33 MB`)
    - Managed allocations during rapid real notch widget switching (`~93.56 MB`)
    - Managed allocations during repeated widget reordering (`~145.57 MB`)
    - Managed allocations during repeated visibility changes (`~143.39 MB`)
    - Longer-duration resource stabilization testing
- [ ] Full keyboard navigation and visible focus indicators across all widgets
- [ ] Screen reader audit (Windows Narrator / UI Automation tree)
- [ ] High-contrast, reduced-motion, and Windows 10/11 compatibility verification

## 6. Public Beta

- [ ] Code signing evaluation and pipeline integration
- [ ] Optional, user-controlled update checks
- [ ] Real application icons and verified screenshots
- [ ] Beta release published via GitHub Releases

## 7. Stable Release (`1.0.0`)

- [ ] Resolve beta feedback and stability issues
- [ ] Finalize documentation and upgrade notes
- [ ] Publish `v1.0.0` via GitHub Releases
