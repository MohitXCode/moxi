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

- [x] Measure idle CPU (60s Release window: 0.104% 1-core; Phase 11A.1 continuous WPF Dispatcher `app.Run` 3x median on 20 logical processors: `0.833%` 1-core / `0.34 MB` alloc), memory, and optimize playback bar animations (`ScaleTransform.ScaleY`)
- [x] Sustained Release-mode isolated-harness startup/shutdown and active playback benchmarks (Phase 11A.1 on 20 logical processors: 5x isolated `Perf11A` `startup-only` `InitAndShowMs` median `630.40 ms` [`616.80–652.06 ms`], `ShutdownMs` median `17.21 ms` [`17.06–18.38 ms`], distinct from full production process startup; 60s continuous WPF Dispatcher Release: collapsed `4.635%` 1-core / `7.06 MB`, expanded `3.098%` / `6.10 MB`, paused `0.703%` / `0.28 MB`, hidden `0.547%` / `0.30 MB`; synthetic `IFullscreenService` `A4` `1.041%` / `0.33 MB`)
- [x] Sustained Release-mode active focus timer, productivity, and combined benchmarks (Phase 11A.1 60s continuous WPF Dispatcher Release on 20 logical processors: active timer `2.422%` 1-core / `2.20 MB`; Media + Timer `0.807%` / `2.46 MB`; Monitor + Media + Timer 3x median `1.172%` 1-core / `4.94 MB` alloc vs `1.302%` / `8.35 MB` baseline, `-40.8%` alloc; awaited Quick Notes autosave `F30` `1.823%` / `9.02 MB`, `120/120` completed; awaited Privacy storage inspection `F32` `0.078%` / `0.38 MB`, `59/60` completed, `1` timer-cancelled, `0` failed, `0` outstanding)
- [x] Sustained Release-mode active System Monitor, widget-switching, and headless allocation isolation benchmarks (Phase 11A.1 on 20 logical processors: `WindowsSystemMetricsProvider` 3x 100-sample micro `9.094 ms` / `106.65 KB` → `0.451 ms` / `27.56 KB` per sample, `-95.0%` latency / `-74.2%` alloc; 60s active System Monitor `D18` 3x median `1.120%` 1-core / `4.64 MB` alloc vs `1.354%` / `7.36 MB` baseline, `-37.0%` alloc; sustained 2/sec direct widget switching `E22` 3x median `9.192%` 1-core / `68.41 MB` alloc vs `8.775%` / `69.73 MB` baseline — no CPU improvement claimed; headless `WidgetsSettingsViewModel` 114 ops without live UI `4.233 MB` in-memory / `4.351 MB` disk; direct `Calendar <-> Notes` tab switching `E25` `8.072%` / `44.61 MB`)
- [x] Calendar high-contrast compatibility, long localized month title rendering, and actual `More` popup + Primary/More navigation lifecycle verification (`ThemeService.MoxiAccentInkBrush` WCAG contrast across custom accents & simulated High Contrast, `DockPanel` right-first header layout, `FlowDirection` RTL + arrow-key mirroring, `MainWindow` Primary/`More` navigation & hide/restore tests, and 40 `Visual12E7` scenarios; physical OS High Contrast toggle & Narrator remain on the hardware checklist)
- [ ] Real Windows `SetWinEventHook` (`WindowsFullscreenService`) fullscreen monitoring, physical display power-off and wake testing
- [ ] Full production process startup/shutdown verification (separate from isolated `Perf11A` harness)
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
  - Phase 11B memory management, allocation profiling, and endurance engineering (completed on `perf/memory-lifecycle`, 20 logical processors, `dotnet-trace` 11.0.756701 + `TraceEvent` 3.1.18):
    - [x] Allocation-stack profiling & hotspot fixes: `CalendarViewModel` reusable 6×7 `CalendarWeekRowItem`/`CalendarDayCellItem` + cached `WeekdayHeaders` (`F31` 15s Release: `185.99 MB` -> `18.44 MB`, `-90.1%` alloc, `29.368%` -> `4.686%` 1-core CPU); `ClipboardViewModel` observable `ClipboardEntryItem` in-place reconciliation (`F28` 15s: `88.89 MB` -> `7.15 MB`, `-92.0%` alloc, `Gen0/1/2` `7/3/1` -> `0/0/0`); `MainWindow.OnNavMoreClick` `MenuItem` reuse (`E25` corrected real `More` popup + `Quick Notes` primary nav 15s `29/30` ops: `21.60 MB` / `19.573%` -> `16.21 MB` / `15.403%`, `-25.0%` alloc / `-21.3%` CPU; earlier `E25` run with missing `NavNotesButton` lookup replaced); `WidgetLayoutValidator.Normalize` `List.Sort` (`E23` `-26.4%` alloc, `E24` `-45.3%` alloc)
    - [x] 200-cycle lifecycle & `WeakReference` retention verification: `EmptyWpfWindow_200` (`0` alive), `MoxiSettingsWindow_200` (`0` alive windows/VMs, handles flat `786` from cycle 150–200), `SettingsViewModelOnly_200` (`0` alive, `3.20 -> 3.20 MB` live heap), `MorePopup_200` (handles flat `814` from cycle 50–200), `NativeServices_DisplayPower_Fullscreen_200` (`814 -> 814` handles, `0` handle growth)
    - [x] Sustained Release endurance & visual regression checks: four 15m (900s) runs (`2.10–6.42 MB` live heap post-recovery) + 5m (300s) corrected `Endurance C` (`300/300` verified alternating reorder/hide-restore/calendar/popup ops, `4.01%` 1-core CPU, `6.36 MB` live heap post-recovery, `802` handles); 30 synthetic visual QA screenshots inspected across Calendar, Clipboard, More popup, Light theme, and reduced motion
    - [ ] Optional 30-minute continuous mixed-workload endurance verification and real physical-hardware endurance testing
- [x] Accessibility & keyboard navigation engineering (Phase 11C / 11C.1 / final acceptance: context-scoped `PreviewKeyDown` routing across `ClipboardControl`, `CalendarControl`, `TimerControl`, and `NotesControl`; `WeeksItemsControl` `TabNavigation="Once"` with native `Enter`/`Space` day-cell activation; `MainWindow.OnMouseLeaveTick` `IsKeyboardFocusWithin` collapse guard; `SeekTrackGrid`/`SeekTrackAutomationPeer` `Slider` + `IRangeValueProvider` UIA peer; adaptive `ScrollViewer` + `WrapPanel` `ClipboardControl` footer verified unclipped at `125%`–`200%` text scaling; `ThemeService.ApplyHighContrastBrushes` `SystemColors` mapping; 3x `E25` `More` nav median `16.648%` CPU / `16.04 MB`; visual QA across `100%`–`200%` text scaling, High Contrast, and Calendar boundary keyboard navigation; and `361` automated tests)
- [x] Windows compatibility & native integration reliability (Phase 11D / 11D.1 on `fix/windows-compatibility`: `SetWindowPos` physical multi-monitor/mixed-DPI placement + `OnDpiChanged` on `MainWindow` & monitor-aware `SettingsWindow` work-area clamping; `MOXI_SANDBOX_PROFILE` temp-scoped sandbox with SHA-256 mutex binding; `SessionLock`/`SessionUnlock` lifecycle; `TaskbarCreated` tray recovery + `ITrayIconBackend` tests; `WindowsFullscreenService` `IsIconic` + `MINIMIZESTART`/`HIDE` + live STA hook test; `WindowsMediaSessionService` missing-WinRT fallback + `RefreshAsync`; `WindowsClipboardService` dispatcher-shutdown guard; `ClipboardControl` confirmation focus preservation; 17 notch + 12 Settings monitor/DPI topologies; 3x packaged `win-x64` startup `239–305 ms`; `E25` `12.704%` 1-core CPU; and `402` automated tests; see [docs/windows-compatibility.md](docs/windows-compatibility.md))
- [x] Pre-beta regression & QA (Phase 11E on `test/pre-beta-regression`: `AboutSettingsViewModel` entry-assembly version fix (`0.1.0-dev` even in harnesses); `SettingsWindow` `520×360` wrapped Startup labels & scrollable sidebar; `PreBetaRegressionTests` cross-feature, shutdown coordination, and v1->v4 schema upgrade coverage; 3x consecutive Release test passes (`407/407` each); packaged `win-x64` ZIP SHA-256 + Unicode/space-path launch + duplicate-instance prevention; `E25` Release check; and continuous 30-minute mixed-workload endurance (`1,800/1,800` ops, `5.545%` 1-core CPU, `10.23 MB` live heap post-recovery, `0.405 MB` flat LOH, `912 -> 900` handles))
- [ ] Pre-beta performance investigation: evaluate realistic physical-device scrolling workloads for Clipboard history (`Perf12E3` 60s stress showed virtualized/recycled `EntriesList` at `6.972%` 1-core CPU / `136.13 MB` alloc vs. pre-materialized `ItemsControl` baseline at `0.805%` CPU / `7.19 MB` alloc while cutting search-filtering allocations by `76.5%`) and Quick Notes (`Perf12E5` virtualized/recycled `NotesListControl` cut search CPU/alloc and editor open/close dramatically while increasing allocation and CPU during repeated full-list scrolling jumps)
- [ ] Pre-beta manual & hardware readiness checklist: physical Windows 10 (`19041+`) verification, physical mixed-DPI multi-monitor & portrait hardware, physical display power-off & S3/Modern Standby sleep/wake, live Explorer restart, live packaged Tray-menu graceful exit, real Spotify/Chrome/Edge/VLC media clients, physical Windows Narrator & OS High Contrast toggle, and external-app drag-and-drop

## 6. Product Design & Brand Identity (Phase 12)

- [x] Phase 12A / 12A.1 — Visual direction audit & approval (**Hybrid D — Moxi Craft**, Variation 3 Signature geometry `16`/`24` DIP)
- [x] Phase 12B.1 / 12B.2 / 12B.3 — Original brand identity (**E6 Signature Minimal** + **W1 Geometric Compact**), `assets/brand/` SVG masters, 10-frame `moxi.ico`, adaptive exception-safe `TrayIconService`, `SettingsWindow`/About integration, `README.md` & [docs/brand.md](docs/brand.md)
- [x] Phase 12C — Production design system tokens (`Colors`, `Typography`, `Spacing`, `Dimensions`, `Controls`, `Settings`, `ThemeService` split-brush caching), `NotchGeometrySpec` Signature geometry (`164×34` collapsed, `24` DIP expanded radius, `16` DIP shoulders, value-type metrics), shared control fixes, and `450` automated tests
- [x] Phase 12D — Coordinated interruptible motion system (`IMonotonicClock`, `MotionTokens`, `NotchTransitionCoordinator`, per-window `MotionBehavior`, live `ClientAreaAnimation` / `ReducedMotionChanged` propagation), synchronized surface + content opacity + centered reusable clipping, zero-allocation geometry mutation, genuine artwork crossfade, widget switching, shared control & Settings toggle microinteractions, sequential WPF frame-sheet verification, Release performance profiling (`3.177%` 1-core normal expand/collapse CPU, `-41.8%` vs Phase 12C), and `478` automated tests
- [x] Phase 12E.1 / 12E.1.1 — Adaptive collapsed notch (`CollapsedPresentationPolicy` `164`–`268` DIP with `168` DIP combined-private refinement, narrow-display fallbacks, and `DisplaySelectionPolicy.CalculateAvailableCollapsedBodyWidth`), privacy-hardened `ShowCollapsedMediaTitle` (`false` default, **Collapsed notch** Settings subsection), title-only metadata handling, mid-collapse transition preservation, contextual `HomeWidgetControl` (Idle / Media-only / Timer-only / Dual), crisp `16×16` `NotchNavigationCatalog` vector icons + icon-equipped `More` menu, `58` verified visual deliverables, 3-run Release `Perf12E` profiling (`0.156%` idle / `2.863%` private media / `0.078%` dual Home / `6.509%` expand-collapse), and `514` automated tests
- [x] Phase 12E.2 — Premium native Windows Media Player (`MediaAccentPolicy` WCAG contrast via `ColorContrast`, `MediaViewModel` brush/artwork caching & operation-owned command/seek guards, Hybrid D `MediaPlayerControl` layout, refined `SeekTrackGrid`, `16×16` transport icons, production empty-state navigation, High Contrast `EffectiveAccentBrush`, enhanced `SessionMenu` + `SessionTitleCache` & bounded `WindowsMediaSessionService` title population, visual/DPI/motion verification, 3-run stateful Release `Perf12E2` profiling, and `564` automated tests)
- [x] Phase 12E.3 — Premium privacy-first Clipboard Manager (`ClipboardControl` Hybrid D redesign with status/overflow header, `Ctrl+F` search + clear button, `Pinned`/`Recent` grouping, 2-line `DisplayPreview`, contextual hover/focus row actions, slim scrollbar, unclipped footer, redesigned opt-in consent, virtualized recycling `ListBox`, grapheme-safe `BuildPreview`, idempotent `Loaded`/`Unloaded`/`DataContextChanged` lifecycle, search-undo flush on clear/disable, `PRIVACY.md` consistency fix, and `577` automated tests)
- [x] Phase 12E.4 — Premium File Shelf (`ShelfControl` Hybrid D redesign with original vector tray empty state, zero-I/O file-type badges `[PDF]`/`[IMG]`/`[ZIP]`/etc., two-column extension-preserving truncation, minimal immediate-parent-folder duplicate disambiguation, `Access denied` vs `File missing` feedback, non-virtualized `<=12`-item `ListBox` with `Up`/`Down`/`Home`/`End`/`Ctrl+A`/`Delete`/`Escape` keyboard navigation, neighbor-selection survival, and `BringIntoView` pixel scrolling (`-92.8%` scroll allocations vs virtualized recycling), concise `"4 of 12 items"` footer, live syntactic `DragEnter` preview banner without `DragOver` disk I/O, generation- & entry-ID-owned outgoing drag validation, `MainWindow` session-switcher generation hardening, `32` verified visual scenarios, 3x alternating `Perf12E4` Release profiling, and `584` automated tests)
- [x] Phase 12E.5 — Premium Quick Notes (`NotesControl` Hybrid D redesign with `"Capture a thought"` empty state, `"Search notes…"` + clear-search action, `"Pinned"`/`"Recent"` grouping with inline quick-pin, virtualized container-recycling `ListBox`, focused multiline editor with `CanEditActiveNote` guard, 120 ms cancellable `"Saving…"` presentation delay over `"Unsaved changes"` -> `"Saved"` with operation-owned indicator callbacks, awaited `DeleteAllNotesAsync` UI reconciliation, `_lifecycleGeneration` coordination & failed/cancelled deletion autosave recovery, editor + search undo-stack isolation, 3-run alternating `Perf12E5` medians (`03_SearchFilter_100Notes`: `43.13% -> 15.59%` CPU / `8,207 -> 908 KB/op` at `454 -> 766` ops; `05_OpenAndCloseNotes`: `29.06% -> 0.68%` CPU / `2,162 -> 108 MB`; `07_MixedInteraction`: `70.81% -> 3.07%` CPU / `4,935 -> 224 MB`; trade-off: increased allocation and CPU during repeated full-list scrolling jumps, with realistic physical-device scrolling evaluation tracked pre-beta), `41` verified visual scenarios, and `602` automated tests)
- [x] Phase 12E.6 / 12E.6.1 / 12E.6.2 — Premium Focus Timer (`TimerControl` Hybrid D Horizontal Compact redesign with `62×62` zero-allocation circular progress arc, exact `0.0`/`1.0` geometry boundaries, `30pt` tabular hero countdown, active preset pills, culture-invariant `1–180` min custom validation, styled preferences checkboxes, `PrimaryActionCommand` + `EffectiveAccentBrush` integration fixes, `MoxiAccentTextBrush`/`AccentTextBrush` WCAG AA `>= 4.5:1` normal-text contrast, separated validation vs. corrupted-storage/persistence error lifecycle, `_stateRevision` & `_resetInProgress` ownership, engine-derived deferred preset feedback, High Contrast cycle-dot/track strokes, WCAG AA semantic notch brushes, `26` + `14` verified visual scenarios, full 1-minute real-time `TimeProvider.System` completion (`60.033s`, `33.1 ms` drift, `1` callback), 3-run alternating 60s navigation comparison (`Nav_1Hz` median `5.182%` -> `4.350%`, `Nav_4Hz` `8.698%` -> `5.990%`, `Nav_4Hz_ReducedMotion` `2.734%` -> `3.880%` with identical `LayoutUpdates` `301`), and `639` automated tests)
- [x] Phase 12E.7 / 12E.7.1 — Premium Calendar Redesign (`CalendarControl` Hybrid D Concept A minimal floating dates, `MoxiAccentInkBrush` WCAG contrast for Today across custom accents & High Contrast, `MoxiAccentTextBrush` relative-date caption, right-first `DockPanel` header preventing long-month clipping, `FlowDirection` + RTL arrow-key mirroring, `AutomationProperties.ItemStatus` + ISO week accessible names, active first-day preference indicators + focus restoration, `DateOnly.MinValue`/`MaxValue` boundary numeral & unsupported-cell clearing fixes, `>= 4.5:1` adjacent-month composited contrast, 44 `Visual12E7` scenarios, `Perf12E7` Release benchmarks with 0 binding errors, `MainWindow` Primary/`More` lifecycle tests, and `675` automated tests)
- [x] Phase 12E.8 — Premium System Monitor Redesign (`SystemMonitorControl` Hybrid D compact metric cards with original `12×12` vector icons, directional Network/Disk icons, theme-adaptive `MonitorSeverity` bar/status tokens for Dark/Light/Custom/High Contrast, `ThemeService` card-surface WCAG contrast, `MetricsCalculator.CalculateRateBytesPerSec` finite guard, `SystemMonitorViewModel` non-finite `NaN`/`Infinity` percentage/rate sanitization, UIA live accessible names & severity cues beyond color alone, discharging `"Low battery"` status, 38+ `Visual12E8` scenarios including `MainWindow` Primary/`More` captures, `Perf12E8` v2 Category A/B `1,500 ms` benchmarks with `0` binding errors and `0` inactive samples, and `685` automated tests)
- [x] Phase 12F.2 — Premium Settings Shell, Responsive Navigation & Search (Hybrid D + A/C `SettingsWindow` shell with `208` DIP expanded sidebar and `< 700` DIP `56` DIP compact icon rail with hysteresis, approved Phase 12B E6 brand mark & live version/status, multi-term ranked & section-badged local search, `Ctrl+F`/`Escape`/`Up`/`Down`/`Enter` keyboard navigation, `SettingsNavigation.SettingId` destination scroll/highlight/focus, shell-level persistent feedback/recovery banner, `Settings.xaml` + `ThemeService` Dark/Light/High Contrast tokens, 40 `Visual12F2` scenarios, alternating 60s `Perf12F2` Release benchmarks with `0` binding errors, and `693` automated tests)
- [ ] Phase 12F.3–12H — Settings page content polish (General/Appearance, Widgets, Behavior/Shortcuts, Privacy/About, 12F.7 acceptance), onboarding, and final visual QA

## 7. Public Beta

- [ ] Code signing evaluation and pipeline integration
- [ ] Optional, user-controlled update checks
- [ ] Real application icons and verified screenshots
- [ ] Beta release published via GitHub Releases

## 7. Stable Release (`1.0.0`)

- [ ] Resolve beta feedback and stability issues
- [ ] Finalize documentation and upgrade notes
- [ ] Publish `v1.0.0` via GitHub Releases
