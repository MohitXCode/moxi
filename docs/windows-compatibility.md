# Windows Compatibility & Native Integration

This document records Moxi's Windows platform requirements, native API audit, and compatibility verification status as of Phase 11D (`0.1.0-dev`).

## Minimum Supported Windows Version

- **Target Framework:** `net10.0-windows10.0.19041.0` (`Moxi.App`, `Moxi.Platform.Windows`, `Moxi.IntegrationTests`)
- **Application Manifest:** `PerMonitorV2` (`true/pm` fallback) via `src/Moxi.App/app.manifest`
- **Minimum Supported OS:** **Windows 10 version 2004 (Build 19041), 64-bit (`win-x64`)** and **Windows 11 (64-bit)**
  - `.NET 10` supports Windows 10 1607+ / Windows 11, while `Moxi.App` and `Moxi.Platform.Windows` target the `10.0.19041.0` Windows SDK contract for WinRT `GlobalSystemMediaTransportControlsSessionManager` (`Windows.Media.Control`) and modern DWM / Per-Monitor V2 APIs.
  - `GetDpiForMonitor` (`shcore.dll`, Windows 8.1+), `RegisterPowerSettingNotification` (`GUID_CONSOLE_DISPLAY_STATE`, Windows 8+), `AddClipboardFormatListener` (Vista+), `SetWinEventHook` (Vista+), and `RegisterHotKey` with `MOD_NOREPEAT` (Windows 7+) are all baseline on Windows 10 Build 19041+.
  - Optional integrations (such as `GlobalSystemMediaTransportControlsSessionManager` on stripped N/KN editions or missing Media Feature Pack, or PDH disk counters) degrade gracefully without blocking application startup.
  - **Unsupported:** Windows 7, Windows 8/8.1, and Windows 10 builds earlier than `19041` (2004).

## Compatibility Matrix

| Feature | Environment / Scope | Verification Method | Actual Result | Remaining Limitation |
| --- | --- | --- | --- | --- |
| Core startup, WPF UI, & `win-x64` packaging (framework-dependent & self-contained) | Windows 11 Pro Build 26300 (`win-x64`) | Verified on actual Windows environment | Framework-dependent (`236 ms` to input idle, `92.41 MB` WS) and self-contained (`247 ms`, `90.21 MB` WS) launched cleanly in isolated profiles (`0` early exits) | Windows 10 physical test remains open |
| Multi-monitor & mixed-DPI positioning (`SetWindowPos`, `OnDpiChanged`, negative coords, 100%–200%) | 17 synthetic monitor/DPI topologies | Verified with synthetic adapters | All 17 topologies clamp within physical monitor bounds without double DPI scaling; `OnDpiChanged` & `SettingsWindow.ClampToWorkArea` added | Physical mixed-DPI multi-monitor & portrait hardware verification remains open |
| Fullscreen suppression (`SetWinEventHook`) | Win32 classifier & hook lifecycle | Verified through isolated native integration | Minimized (`IsIconic`), `EVENT_SYSTEM_MINIMIZESTART`, `EVENT_OBJECT_HIDE`, maximized, and vanished-window (`style=0`) cases handled without permanent hiding | Real multi-monitor borderless game/video hardware check remains open |
| Display power, session lock/unlock, & sleep/resume | `DisplayPowerMonitor`, `SystemEvents.PowerModeChanged`, `SystemEvents.SessionSwitch` | Verified with synthetic adapters | `SessionLock`/`SessionUnlock` pause/resume timers, media refresh, fullscreen re-eval, and repositioning; `wParam.ToInt64()` 64-bit safe | Physical display power-off & S3/Modern Standby wake test remains open |
| System tray & Explorer `TaskbarCreated` recovery | `TrayIconService` & `MainWindow` message hook | Verified through isolated native integration | `RecoverAfterTaskbarCreated` re-asserts tray visibility/state and falls back to visible notch if tray restoration fails | Live Windows Explorer restart check remains open |
| Global shortcuts (`RegisterHotKey`) | `WindowsHotkeyService` | Verified through isolated native integration | Bounded IDs (`0x4D00..0x4D7F`), conflict `1409` preserves other shortcuts, failed unregister keeps ID reserved, clean disposal | Real cross-app hotkey contention on Windows 10/11 remains open |
| Media integration (Windows GSMTC) | `WindowsMediaSessionService` | Source-reviewed only / synthetic adapters | Graceful fallback on `PlatformNotSupportedException` / `FileNotFoundException` / `COMException`, `RefreshAsync` on wake/unlock | Real Spotify, Chrome, Edge, VLC client testing remains open |
| Clipboard monitoring (`WM_CLIPBOARDUPDATE`) | `WindowsClipboardService` | Verified through isolated native integration | Bounded retry on `COMException`, exclusion markers, self-copy suppression, safe abort on dispatcher shutdown, clean listener removal | Real cross-app clipboard contention remains open |
| File Shelf & shell metadata (`WindowsShellFileService`) | Local temp files, Unicode, read-only, UNC rejection | Verified on actual Windows environment | Preserves original files, rejects UNC/device paths, avoids cloud placeholder hydration | Physical drag-and-drop with external apps & removable-drive removal remains open |
| Storage recovery (`JsonSettingsStore`, `WindowsNoteStore`, `WindowsFocusTimerStore`) | Corrupted JSON, DPAPI failure, unsupported schema | Verified on actual Windows environment | Preserves timestamped backups and refuses to silently overwrite corrupted stores | Physical disk-full hardware check remains open |
| Accessibility (`CalendarControl` keyboard + `ClipboardControl` 200% scaling) | Rendered WPF STA UI (`AccessibilityTests`) | Verified on actual Windows environment | `Enter`, `Space`, and `UIA Invoke` activate focused & adjacent-month cells; 200% Clipboard Tab/`Shift+Tab` scrolls footer & confirmation actions into view without focus loss | Physical Windows Narrator & OS High Contrast toggle audit remains open |
