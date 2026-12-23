# Windows Compatibility & Native Integration

This document records Moxi's Windows platform requirements, official Microsoft/.NET support boundaries, native API audit, and compatibility verification status as of Phase 11D.1 (`0.1.0-dev`).

## Windows Version & Architecture Matrix

- **Target Windows SDK Contract:** `net10.0-windows10.0.19041.0` (`Moxi.App`, `Moxi.Platform.Windows`, `Moxi.IntegrationTests`); `net10.0-windows` (`Moxi.Widgets`).
- **Implicit `SupportedOSPlatformVersion`:** `10.0.19041.0` (Windows 10 version 2004 / Build 19041) for `Moxi.App` and `Moxi.Platform.Windows` per [.NET OS-specific TFMs](https://learn.microsoft.com/en-us/dotnet/standard/frameworks#net-5-os-specific-tfms).
- **Technical Minimum Executable Version:** **Windows 10 version 2004 (Build 19041), 64-bit (`win-x64`)** (required by the WinRT `Windows.Media.Control` / `10.0.19041.0` contract, `PerMonitorV2` DPI manifest, `GetDpiForMonitor`, `RegisterPowerSettingNotification`, `AddClipboardFormatListener`, and `SetWinEventHook`).
- **Microsoft-Supported .NET 10 Runtime Environments:** Windows 10 1607+ and Windows 11 ([.NET 10 Supported OS Policy](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md)). Compiling against `.NET 10` does **not** mean Moxi supports Windows versions below Build 19041.
- **Supported Processor Architectures:** `win-x64` (packaged & tested). Windows 11 `arm64` and `x86` are **unverified**.
- **Moxi-Tested Windows Configuration:** Windows 11 Pro Build `26300` (`win-x64`, `.NET 10.0.16`).
- **Unverified Environments:** Windows 10 (all builds, including Build 19041), Windows 11 ARM64, Windows N/KN editions without the Media Feature Pack, and physical multi-monitor/mixed-DPI hardware.
- **Unsupported:** Windows 7, Windows 8/8.1, and Windows 10 builds earlier than `19041`.
- **Official References:**
  - [High DPI Desktop Application Development on Windows (`PerMonitorV2`)](https://learn.microsoft.com/en-us/windows/win32/hidpi/high-dpi-desktop-application-development-on-windows)
  - [`SystemParameters.WorkArea` (primary-display scope)](https://learn.microsoft.com/en-us/dotnet/api/system.windows.systemparameters.workarea)
  - [`GlobalSystemMediaTransportControlsSessionManager`](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager)

## Production Sandbox Isolation

- Packaged Release verification uses a single strictly scoped environment variable: `MOXI_SANDBOX_PROFILE=<name>` (alphanumeric, `-`, `_`, max 32 chars).
- `WindowsAppPaths` resolves sandbox profiles strictly under `%TEMP%\MoxiSandbox\<name>` and rejects invalid names, path separators, UNC paths, and reparse points.
- `SingleInstanceGuard` derives its mutex name deterministically from `SHA-256(ConfigDirectory)`, preventing concurrent writers to the same store and isolating sandbox runs from the user's real `%LOCALAPPDATA%\Moxi` store.
- When `IAppPaths.IsSandboxed` is `true`, `Program.cs` uses in-memory no-op `IStartupService` and `IShortcutRegistrationService` implementations so sandbox launches cannot modify `HKCU\...\Run` or register system-wide hotkeys.

## Compatibility Matrix

| Feature | Environment / Scope | Verification Method | Actual Result | Remaining Limitation |
| --- | --- | --- | --- | --- |
| Packaged `win-x64` startup (framework-dependent & self-contained) | Windows 11 Pro Build 26300 (`win-x64`, 3 launches each, `MOXI_SANDBOX_PROFILE`) | Verified on actual Windows environment | Framework-dependent: `251–282 ms` to `WaitForInputIdle` (`88.67–90.93 MB` WS); Self-contained: `239–305 ms` (`89.50–90.55 MB` WS); `0` early exits (terminated externally after idle check; forced cleanup, not graceful exit) | Live packaged Tray-menu graceful exit, full async init timing, and Windows 10 physical verification remain open |
| Multi-monitor & mixed-DPI notch & Settings placement | 17 notch topologies + 12 Settings work-area scenarios + 100%–200% DPI visual QA (`96`–`192` DPI) | Verified with synthetic adapters | Physical `SetWindowPos`, `OnDpiChanged`, monitor removal fallback, spanning-display overlap, small work area (`MinWidth`/`MinHeight` relaxation), negative coords, and 100%–200% DPI renders with zero clipping all pass | Physical mixed-DPI multi-monitor & portrait hardware verification remains open |
| Fullscreen suppression (`SetWinEventHook`) | Live `Start`/`StopMonitoring`/`Dispose` on STA + `ClassifyFullscreenWindow` | Verified through isolated native integration | Live `SetWinEventHook` installs/unhooks cleanly on STA; `IsIconic`, `MINIMIZESTART`, `HIDE`, maximized exclusion, and vanished-window guards verified | Real multi-monitor borderless fullscreen game/video hardware test remains open |
| Display power, session lock/unlock, & sleep/resume | `DisplayPowerMonitor`, `SessionSwitch`, `FocusTimerEngine`, `VisibilityPolicy` | Verified with synthetic adapters | `SessionLock`/`SessionUnlock` & resume sequence completes Focus Timer once, preserves visibility, and resets baselines | Physical display power-off & S3/Modern Standby wake test remains open |
| System tray & Explorer `TaskbarCreated` recovery | `TrayIconService` (`ITrayIconBackend`) & `MainWindow` message hook | Verified with synthetic adapters | `RecoverAfterTaskbarCreated` preserves visible/hidden/pin/hover state, prevents duplicates (`CreateCount=1`), and returns `false` on failure | Live Windows Explorer restart check (and WinForms `NotifyIcon` vs Moxi hook interaction) remains open |
| Global shortcuts (`RegisterHotKey`) | `WindowsHotkeyService` | Verified through isolated native integration | Bounded IDs (`0x4D00..0x4D7F`), conflict `1409` preserves other shortcuts, failed unregister keeps ID reserved, clean disposal | Real cross-app hotkey contention on Windows 10/11 remains open |
| Media integration (Windows GSMTC) | `WindowsMediaSessionService` | Source-reviewed only | Graceful fallback on `PlatformNotSupportedException` / `FileNotFoundException` / `COMException`, `RefreshAsync` on wake/unlock | Real Spotify, Chrome, Edge, VLC client testing remains open |
| Clipboard monitoring (`WM_CLIPBOARDUPDATE`) | `WindowsClipboardService` | Verified through isolated native integration | Bounded retry on `COMException`, exclusion markers, self-copy suppression, dispatcher-shutdown guard, clean listener removal | Real cross-app clipboard contention remains open |
| File Shelf & shell metadata (`WindowsShellFileService`) | Local temp files, Unicode, read-only, UNC rejection | Verified on actual Windows environment | Preserves original files, rejects UNC/device paths, avoids cloud placeholder hydration | Physical drag-and-drop with external apps & removable-drive removal remains open |
| Storage recovery (`JsonSettingsStore`, `WindowsNoteStore`, `WindowsFocusTimerStore`) | Corrupted JSON, DPAPI failure, unsupported schema | Verified on actual Windows environment | Preserves timestamped backups and refuses to silently overwrite corrupted stores | Physical disk-full hardware check remains open |
| Accessibility (`CalendarControl` keyboard + `ClipboardControl` 200% scaling) | Rendered WPF STA UI (`AccessibilityTests`) | Verified on actual Windows environment | `Enter`, `Space`, and `UIA Invoke` activate focused & adjacent-month cells; 200% Clipboard Tab/`Shift+Tab` scrolls footer & confirmation actions into view without focus loss | Physical Windows Narrator & OS High Contrast toggle audit remains open |
