# Privacy Policy

Moxi is built around a **local-first, privacy-respecting** design.

## Current Behavior (`0.1.0-dev`)

In its current Pre-Alpha foundation state, Moxi:

- Stores no personal data on remote servers.
- Makes **no network requests**.
- Includes **no telemetry, analytics, or crash-reporting SDKs**.
- Does **not** read the clipboard or monitor user files.
- Defines a local configuration path at `%LOCALAPPDATA%\Moxi\settings.json` via `WindowsAppPaths` and `JsonSettingsStore`.
- Reads active media metadata and artwork solely from Windows Global System Media Transport Controls (GSMTC) in memory — **no listening history is saved**, no metadata is uploaded, and no third-party artwork APIs are queried.
- Provides an **opt-in, memory-only clipboard history** that is **disabled by default**. It does not read existing clipboard contents when enabled, listens only to future `WM_CLIPBOARDUPDATE` events after consent, respects Windows exclusion markers (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInHistory`), never writes clipboard entries to disk or logs, and clears all entries (including pinned ones) on erase or application exit.

## Intended Data Handling for Planned Features

The following features are **not yet implemented** and will follow these principles when built:

- **Local storage:** Settings, quick notes, and widget preferences will be stored locally under `%LOCALAPPDATA%\Moxi`.
- **Clipboard content:** Clipboard history will be **opt-in**, kept strictly on-device, never transmitted, and clearable at any time.
- **File access:** The file shelf will only reference files the user explicitly drags onto or selects for Moxi.
- **Network requests & third-party services:** Weather integration and optional update checks will be **opt-in** and disabled by default.
- **Diagnostics & crash reports:** No automatic crash uploads. If local diagnostic logging is added, users will be able to inspect and delete logs before sharing.
- **Update checks:** Disabled by default (`CheckForUpdates = false`).

## User Control & Data Deletion

Users can remove all local Moxi configuration at any time by closing Moxi and deleting `%LOCALAPPDATA%\Moxi`.
