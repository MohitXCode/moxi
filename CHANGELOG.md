# Changelog

All notable changes to Moxi will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Widget Management & Customizable Navigation** (`WidgetPlacement`, `WidgetLayoutSettings`, `WidgetLayoutValidator`, `WidgetNavigationPolicy`, `WidgetsSettingsViewModel`, `WidgetLayoutItemViewModel`, `WidgetNavigationPreview`): new **Widgets** Settings page with live navigation preview, Primary / More / Hidden placement groups, explicit keyboard-accessible Move Up/Down/Primary/More/Hide/Restore controls, Primary capacity enforcement (max 4 including permanent Home), Default widget selector (never auto-opens sensitive Clipboard/Notes), `AutoShowActiveMedia` preference, transactional Reset widget layout, and schema `CurrentSchemaVersion = 3` migration preserving all existing General/Appearance settings.
- Dynamic notch header navigation in `MainWindow` driven directly by validated `WidgetLayoutSettings` (reorders Primary buttons, rebuilds More menu, stops System Monitor sampling when hidden, preserves Clipboard consent/history, Notes drafts, Timer sessions, Media playback, and File Shelf references).
- Unit and integration tests for `WidgetLayoutValidator`, `WidgetNavigationPolicy`, and `WidgetsSettingsViewModel`.
- **Appearance & Personalization** Settings page (`AppearanceSettings`, `AppearanceValidator`, `AppearanceSettingsViewModel`, `NotchPreviewControl`, `ThemeService`) with live **System / Dark / Light** theme switching (`AppsUseLightTheme` + `SystemEvents.UserPreferenceChanged`, zero polling, High Contrast respected), native DWM dark/light title bar attribute, curated accent presets + validated custom 6-digit hex inputs, surface-only notch background opacity (`0.60–1.00`), safe notch geometry sliders (collapsed width/height, collapsed/expanded corner radius), motion intensity (`Default` / `Subtle` / `Off`), synthetic live Collapsed/Expanded preview, and isolated Reset Appearance with inline confirmation.
- Live notch updates in `MainWindow` without restarting or recreating the window, plus schema migration `SchemaVersion = 2` preserving existing settings.
- Unit and integration tests for `AppearanceValidator`, `AppearanceSettingsViewModel`, isolated reset, invalid hex rejection, concurrent General/Appearance updates, and search catalog (**230 total passing tests**).
- Standalone native WPF **Settings** window (`SettingsWindow`, `SettingsWindowService`, `SettingsViewModel`, `GeneralSettingsViewModel`, `AboutSettingsViewModel`, `SettingsSearchCatalog`, `Themes/Settings.xaml`). Single-instance, lazy-created, resizable (`780×560`, min `640×460`), accessible via System Tray, Notch context menu, and `More` menu.
- Implemented **General** settings (real-time `HoverToExpand`, debounced `HoverDelayMs` `0–1000 ms`, debounced `CollapseDelayMs` `100–3000 ms`, `RespectReducedMotion`, synchronized `CalendarFirstDayOfWeek` & `CalendarShowWeekNumbers`), **About** page (verified version, MIT license, official GitHub links), and metadata-driven local search (`Ctrl+F`, `Esc` to clear, `Enter` to open).
- Settings schema migration and safety (`SchemaVersion = 1`, `SettingsValidator`, `SettingsMigration`, `UnsupportedSettingsSchemaException`), corrupt-file `.corrupt.bak` preservation, no-op write skipping, and lock-free `SettingsChanged` notifications in `MoxiSettingsService`.
- Unit and integration tests for `SettingsMigration`, `JsonSettingsStore` recovery/future-schema protection, `SettingsViewModel` debounce/rollback/search (**189 total passing tests**).
- Lightweight native Windows **System Monitor** widget (`SystemMetricsSnapshot`, `SystemMonitorOptions`, `ISystemMetricsProvider`, `MetricsCalculator`, `WindowsSystemMetricsProvider`, `SystemMonitorWidgetDescriptor`, `SystemMonitorViewModel`, `SystemMonitorControl`). Samples CPU (`GetSystemTimes`, noting multi-group >64-core systems), physical memory (`GlobalMemoryStatusEx`, formatted in binary GiB), network throughput (`NetworkInterface` byte deltas excluding loopback/tunnel), disk read/write activity (language-independent PDH English counters), and battery/power status (`GetSystemPowerStatus`, automatically hidden on desktops). Samples every `1.5s` strictly while selected, expanded, visible, display on, and system awake; resets baselines on deactivation/resume; zero admin elevation, zero WMI, zero persistence.
- `System Monitor` entry in the `More` (`⋯`) overflow menu (`Clipboard`, `File Shelf`, `Calendar`, `System Monitor`).
- Isolated `#if DEBUG` `PreviewSystemMetricsProvider` using strictly synthetic scenarios.
- Unit and integration tests for `MetricsCalculator` and `SystemMonitorViewModel` (**180 total passing tests**).
- Offline monthly **Calendar** widget (`CalendarGridBuilder`, `CalendarFirstDayPreference`, `CalendarOptions`, `CalendarDayCell`, `CalendarWeekRow`, `CalendarMonthGrid`, `CalendarRelativeDateFormatter`, `CalendarWidgetDescriptor`, `CalendarViewModel`, `CalendarControl`). Pure 6×7 = 42-cell `DateOnly` grid with leap-year and boundary handling, today highlight, selected-date border, adjacent-month dates, weekend toning, relative date distance, localized month/weekday headers, configurable first day of week (`System`/`Monday`/`Sunday`), optional ISO-8601 week numbers, midnight rollover, inline preferences, and scoped keyboard navigation (`Arrows`, `PageUp`/`PageDown`, `Home`, `Esc`).
- Scalable **More (`⋯`) overflow menu** in the expanded notch header (`Home`, `Media`, `Notes`, `Focus`, `More`) housing `Clipboard`, `File Shelf`, and `Calendar` with active-item dot indicator, secondary-active highlight on `More`, and open-menu collapse suppression.
- Unit and integration tests for `CalendarGridBuilder`, `CalendarRelativeDateFormatter`, `CalendarViewModel`, `MoxiSettingsService`, `NotchNavigationCatalog`, and the 7-widget registry (**160 total passing tests**).
- Local Pomodoro **Focus Timer** widget (`FocusTimerEngine`, `FocusTimerOptions`, `FocusSessionStats`, `FocusTimerSnapshot`, `IFocusTimerStore`, `WindowsFocusTimerStore`, `TimerNotificationService`, `TimerWidgetDescriptor`, `TimerViewModel`, `TimerControl`). Uses injectable `TimeProvider` monotonic elapsed time plus persisted UTC deadlines (`%LOCALAPPDATA%\Moxi\timer.json`, atomic writes + corruption backup), supports Start/Pause/Resume/Reset/Skip, presets (`15m`/`25m`/`45m`/`60m`/`Custom`), 4-session long-break cycle, optional tray balloon notifications & `SystemSounds.Asterisk` completion sound, independent auto-start flags (default off), local daily/total stats with reset confirmation, separate completion timer for hidden/tray accuracy, collapsed timer pill & combined media+timer pill, and scoped shortcuts (`Space`, `R`, `S`, `Esc`).
- `Focus` widget tab in the expanded notch navigation (`Home`, `Media`, `Clipboard`, `Shelf`, `Notes`, `Focus`).
- Isolated `#if DEBUG` `PreviewFocusTimerStore` using strictly synthetic scenarios.
- Unit and integration tests for `FocusTimerEngine`, `WindowsFocusTimerStore`, and `TimerViewModel` (monotonic clock immunity to wall-clock jumps, explicit sleep/resume reconciliation, background `ITimer` completion without visual ticks, preferences, shutdown flush — 130 total passing tests).
- Local-first, **DPAPI-encrypted** Quick Notes widget (`Note`, `NoteOptions`, `NoteBook`, `INoteStore`, `NoteSearchService`, `DpapiNoteProtector`, `WindowsNoteStore`, `NotesWidgetDescriptor`, `NotesViewModel`, `NotesControl`). Supports creating, editing, searching, pinning, copying (via `IClipboardService.TrySetText` to suppress self-capture loops), deleting with confirmation and undo, relative timestamps, keyboard shortcuts (`Ctrl+N`, `Ctrl+S`, `Ctrl+F`, `Esc`), limits of 100 notes / 20,000 characters without silent truncation, 500 ms debounced autosave with flush on switch/collapse/exit, atomic temp-file writes, and corrupted-storage backup preservation (never silently overwrites).
- `Notes` widget tab in the expanded notch navigation (`Home`, `Media`, `Clipboard`, `Shelf`, `Notes`).
- Isolated `#if DEBUG` `PreviewNoteStore` using strictly synthetic note scenarios.
- Unit and integration tests for `NoteBook`, `NoteSearchService`, `NoteTimestampFormatter`, `WindowsNoteStore` (DPAPI round-trip, corruption backup, encryption failure), and `NotesViewModel` (real debounced autosave, save-failure navigation, retry, copy feedback, corrupted-storage recovery, character-limit protection, delayed initial-load guarding, keyboard selection — 113 total passing tests).
- Temporary, **memory-only** File Shelf widget (`FileShelf`, `ShelfItem`, `ShelfOptions`, `IShellFileService`, `WindowsShellFileService`, `FileIconProvider`, `ShelfWidgetDescriptor`, `ShelfViewModel`, `ShelfControl`). Holds up to 12 local path references without copying, moving, deleting, renaming, modifying, reading, or executing original files. Auto-expands on incoming `DataFormats.FileDrop` drags with debounced highlight clearing, uses `DragDropEffects.Copy` exclusively for drag-out, rejects UNC/device/network paths before filesystem access, avoids cloud-placeholder hydration, caches file-type icons via `SHGFI_USEFILEATTRIBUTES` (bounded to 64 entries with immediate `DestroyIcon`), and supports multi-selection (`Ctrl+Click`, `Shift+Click`, `Ctrl+A`), Explorer reveal, unavailable-file indicators, and inline clear confirmation.
- `Shelf` widget tab in the expanded notch navigation (`Home`, `Media`, `Clipboard`, `Shelf`) and sleek dark `MoxiSlimScrollBarStyle` for compact lists.
- Isolated `#if DEBUG` `PreviewShellFileService` using strictly synthetic filenames (`empty`, `drop-target`, `single`, `missing`, `selected`, `long-names`, `full`, `confirm-clear`, `populated`).
- Unit and integration tests for `FileShelf`, `ShelfSizeFormatter`, `FileDragPolicy`, `FileDragSession`, and `ShelfViewModel` (89 total passing tests).
- Privacy-first, opt-in, **memory-only** clipboard history widget (`ClipboardHistory`, `ClipboardContentPolicy`, `IClipboardService`, `WindowsClipboardService`, `ClipboardWidgetDescriptor`, `ClipboardViewModel`, `ClipboardControl`). Disabled by default, event-driven (`AddClipboardFormatListener` / `WM_CLIPBOARDUPDATE`), respects Windows exclusion markers, prevents self-copy feedback loops, supports search, pinning, copying, deletion, pause/resume, and inline clear confirmation.
- Compact expanded-notch widget navigation icons (`Home`, `Media`, `Clipboard`) keeping user-selected `Clipboard` active during new media events.
- Isolated `#if DEBUG` `PreviewClipboardService` using strictly synthetic, non-sensitive sample data.
- Unit and integration tests for `ClipboardHistory` and `ClipboardViewModel` (47 total passing tests).
- Isolated `#if DEBUG` media preview harness (`src/Moxi.App/Preview/PreviewMediaSessionService.cs`) supporting deterministic scenarios (`clock`, `playing`, `paused`, `missing-artwork`, `long-title`, `podcast`, `livestream`, `multi-session`, `unsupported`) with locally generated artwork; compiled out of Release builds.
- Automated `MediaViewModel` integration tests (`tests/Moxi.IntegrationTests/MediaViewModelTests.cs`) using a fake `IMediaSessionService` (28 total passing tests).
- Self-contained Windows x64 packaging option (`-SelfContained`) in `scripts/package.ps1`.
- System-wide media playback integration via Windows GSMTC (`WindowsMediaSessionService`, `IMediaSessionService`, `MediaProgressCalculator`, `MediaWidgetDescriptor`).
- Collapsed notch media pill with rounded album artwork and subtle 3-bar playback indicator (stops and dims when paused or when reduced motion is enabled).
- Expanded `MediaPlayerControl` with rounded 68×68 artwork (music-note vector fallback), truncated title/artist metadata, artwork-derived accent color, drag-to-seek progress track, live/unknown-duration support, vector transport controls, and multi-session switcher.
- Unit tests for `MediaProgressCalculator` and integration test coverage for `MediaWidgetDescriptor` (21 total passing tests).
- Centralized WPF design system (`src/Moxi.App/Themes/`: `Colors.xaml`, `Typography.xaml`, `Spacing.xaml`, `Dimensions.xaml`, `Animations.xaml`, `Controls.xaml`).
- Seamless top-edge notch vector geometry with symmetrical curved shoulders and rounded lower corners.
- Deterministic `NotchStateMachine` (`Collapsed`, `Expanding`, `Expanded`, `Collapsing`, `Pinned`) with smooth reversal on rapid hover/click interactions.
- Live minute-aligned clock and date display with pin toggle, `Esc` handling, and custom dark right-click context menu.
- Win32 overlay integration (`WS_EX_TOOLWINDOW`, `WS_EX_NOACTIVATE`, physical-pixel placement via `SetWindowPos`), Per-Monitor V2 DPI app manifest, and `DisplaySettingsChanged` / `PowerModes.Resume` handling.
- Multi-monitor enumeration (`EnumDisplayMonitors`, `GetMonitorInfoW`, `GetDpiForMonitor`) and `NotchPlacementCalculator` supporting negative coordinates and mixed DPI scales.
- Monochrome system tray icon (`TrayIconService`) with Show/Hide, Pin/Unpin, Enable/Disable hover expansion, About, and Exit actions.
- Global keyboard shortcut (`Ctrl+Alt+Space`) via `GlobalHotkeyService` with graceful conflict handling.
- Single-instance session guard (`SingleInstanceGuard`).
- Unit tests for `NotchStateMachine` and `NotchPlacementCalculator` (15 total passing tests).
- Initial repository foundation for Moxi (`0.1.0-dev`, Pre-Alpha).
- Modular .NET 10 / WPF solution (`Moxi.Core`, `Moxi.Platform.Windows`, `Moxi.Widgets`, `Moxi.App`).
- Minimal launchable notch shell with expand/collapse toggle, `Esc` collapse, and close button.
- Atomic local JSON settings store (`JsonSettingsStore`) and widget registry (`WidgetRegistry`).
- Minimal built-in `ClockWidgetDescriptor` registered at startup to validate the widget pipeline.
- Unit and integration test projects (`Moxi.UnitTests`, `Moxi.IntegrationTests`).
- PowerShell automation scripts (`setup.ps1`, `build.ps1`, `test.ps1`, `package.ps1`).
- GitHub Actions workflows for CI, CodeQL, dependency review, and draft releases.
- Centralized package management (`Directory.Packages.props`), compiler/analyzer defaults (`Directory.Build.props`), and formatting rules (`.editorconfig`).
- Open-source governance, design, architecture, development, and maintainer documentation.

### Fixed

- Separated Settings window theme brushes (`Settings*`) from notch foreground brushes (`Moxi*`) via shared `ColorContrast.DeriveNotchPalette` (WCAG AA contrast targets on opaque backgrounds, zero hardcoded preview colors), fixing unreadable dark-on-dark notch text in Light/System-Light mode.
- Synchronized `CollapsedLayer` dimensions with configured `CollapsedWidth`/`CollapsedHeight` (clipped to bounds and re-applied after active animations).
- Made `ConfirmResetAppearanceAsync` transactional: preserves pending edits if reset persistence fails, retains failed reset intent for Retry, preserves edits made after the reset request, and clears invalid hex errors on success.
- Added themed `SettingsSlimScrollBarStyle`, active accent swatch selection ring, `ThemeService` visual-key caching to skip unnecessary brush rebuilds, and case-insensitive `NormalizeTheme`/`NormalizeMotionMode`.
- Expanded notch height (`204` → `224` DIP, host `240` → `256` DIP) to eliminate bottom clipping on media transport buttons.
- Safe mouse-capture release, `LostMouseCapture` handling, `Esc` seek cancellation, and track-change-during-seek cancellation in `MediaPlayerControl` and `MediaViewModel`.
- Marked `OnSeekMouseDown` and `OnSeekMouseUp` routed events handled before async continuations.
- Unique per-instance session tracking in `WindowsMediaSessionService` so simultaneous media sessions from the same application (e.g., multiple Chrome tabs) are distinguishable as `Chrome (1)`, `Chrome (2)`.

### Changed

- Bound the expanded notch header accent dot to the active track's artwork-derived accent color and styled the multi-session `Switch` button as a rounded pill.
