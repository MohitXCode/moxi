# Privacy Policy

Moxi is built around a **local-first, privacy-respecting** design.

## Current Behavior (`0.1.0-dev`)

In its current Pre-Alpha foundation state, Moxi:

- Stores no personal data on remote servers.
- Makes **no network requests**.
- Includes **no telemetry, analytics, or crash-reporting SDKs**.
- Does **not** read the clipboard by default or monitor user files (only future plain-text updates are captured after explicit opt-in consent).
- Defines a local configuration path at `%LOCALAPPDATA%\Moxi\settings.json` via `WindowsAppPaths` and `JsonSettingsStore`.
- Reads active media metadata and artwork solely from Windows Global System Media Transport Controls (GSMTC) in memory — **no listening history is saved**, no metadata is uploaded, and no third-party artwork APIs are queried. Track titles are **hidden in the collapsed notch by default** (`ShowCollapsedMediaTitle = false`) for screen-sharing privacy unless explicitly enabled in **Settings -> Appearance**.
- Provides an **opt-in, memory-only clipboard history** that is **disabled by default**. It does not read existing clipboard contents when enabled, listens only to future `WM_CLIPBOARDUPDATE` events after consent, respects Windows exclusion markers (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInHistory`), never writes clipboard entries to disk or logs, and clears all entries (including pinned ones) on erase or application exit.
- Provides a **temporary, memory-only File Shelf** that stores up to 12 local path references solely in memory (cleared on exit). It never copies, moves, deletes, renames, modifies, reads contents of, uploads, or executes original files, never logs filenames or paths, rejects UNC/device/network paths before filesystem access, avoids hydrating cloud-only placeholders, classifies file-type badges purely by extension, shows only the immediate parent folder name when disambiguating duplicate filenames, and uses `DragDropEffects.Copy` exclusively for outgoing drags. Note that Moxi cannot guarantee how external applications handle a file once dropped into them.
- Provides a **local-first Quick Notes widget** stored separately from settings at `%LOCALAPPDATA%\Moxi\notes\notes.dat`. Notes are encrypted at rest with Windows DPAPI (`CurrentUser` scope), protecting against casual inspection by other Windows accounts (not against malware running as the same signed-in user). Moxi never falls back to plaintext if encryption fails, never silently overwrites corrupted storage (a timestamped backup is preserved), never logs note contents, and makes no network requests. Notes persist locally until deleted.
- Provides a **local Focus Timer** storing preferences, daily/total session counts, and recovery deadlines separately at `%LOCALAPPDATA%\Moxi\timer.json` with atomic writes and corruption backup preservation. No cloud sync, analytics, or network requests.
- Provides an **offline monthly Calendar** using only local system date and regional formatting preferences. No calendars, accounts, or events are accessed or synced; only `CalendarFirstDayOfWeek` and `CalendarShowWeekNumbers` are stored in `settings.json`.
- Provides a **local System Monitor** displaying live CPU, physical memory, network throughput, disk activity, and battery/power readings solely in memory while the widget is visible. Requires no administrator privileges, collects no IP/MAC addresses, SSIDs, traffic payloads, process names, window titles, or serial numbers, transmits nothing externally, and persists zero resource history.
- Provides a **local Settings window** managing only `%LOCALAPPDATA%\Moxi\settings.json` (including Appearance, Widget Layout, Behavior, Shortcuts, Privacy & Data, and read-only inspection of Windows `AppsUseLightTheme` for `System` theme mode). Hiding a widget never deletes user data and never enables or bypasses Clipboard consent. Startup registration is strictly opt-in, per-user (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), requires no admin privileges, and respects Windows Startup Apps overrides. Fullscreen detection uses event-driven window geometry notifications only — it never captures screen frames, never reads window titles/contents, and stores no usage history. Global shortcuts use Win32 `RegisterHotKey` (zero low-level keyboard hooks); keys are captured solely while the user explicitly clicks Record. Settings search and live previews run strictly in memory with synthetic sample data. External links open only when clicked by the user.
- Provides **in-app Data Management, Quick Notes Export, and Privacy-Safe Diagnostics** inside **Settings -> Privacy & Data**: users can inspect approximate local store sizes on demand, clear memory-only Clipboard/File Shelf state without touching disk files, permanently delete Quick Notes or reset Focus Timer files (with safe, non-recursive, reparse-point-aware cleanup), reset application preferences while preserving notes, export Quick Notes locally as UTF-8 Markdown or JSON (with an explicit notice that exports are unencrypted), and generate/copy/save a strictly allowlisted diagnostic report containing zero usernames, paths, note text, clipboard entries, or media titles.

## Intended Data Handling for Planned Features

The following features are **not yet implemented** and will follow these principles when built:

- **Local storage:** Settings and future widget preferences will be stored locally under `%LOCALAPPDATA%\Moxi`.
- **Network requests & third-party services:** Weather integration and optional update checks will be **opt-in** and disabled by default.
- **Diagnostics & crash reports:** No automatic crash uploads. If local diagnostic logging is added, users will be able to inspect and delete logs before sharing.
- **Update checks:** Disabled by default (`CheckForUpdates = false`).

## User Control & Data Deletion

Users can remove all local Moxi configuration at any time by closing Moxi and deleting `%LOCALAPPDATA%\Moxi`.
