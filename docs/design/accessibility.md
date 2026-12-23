# Accessibility

Moxi aims to be usable with keyboard, assistive technologies, and motion/contrast preferences.

## Baseline Requirements

- **Keyboard navigation:** All interactive controls must be reachable via `Tab`, activatable via `Enter`/`Space`, and dismissible via `Esc`.
- **Accessible names:** Every icon-only or ambiguous button must define `AutomationProperties.Name`.
- **Focus indicators:** Maintain clearly visible keyboard focus styles on all interactive elements.
- **Color contrast:** Maintain WCAG AA contrast (at least 4.5:1 for normal text) across dark, light, and high-contrast themes.
- **Reduced motion:** Always query `IPlatformWindowService.ShouldReduceMotion()` (backed by `SystemParameters.ClientAreaAnimation`) and skip or shorten decorative transitions when animations are disabled.

## Keyboard Navigation Reference

| Surface | Key | Action |
|---|---|---|
| Global | Configured hotkey (`Ctrl+Alt+Space` default) | Expand/collapse notch and focus controls intentionally (hover/passive updates never steal focus) |
| Notch / Widgets | `Tab` / `Shift+Tab` | Move forward/backward through interactive controls |
| Notch / Popups | `Esc` | Dismiss innermost interaction: cancel shortcut recording → close confirmation/menu → clear search → collapse notch |
| Media Seek Track | `Left` / `Right` / `Home` / `End` | Seek backward/forward 5%, start, or end |
| Clipboard | `Up` / `Down` / `Enter` | Navigate entries and copy selected entry |
| Quick Notes | `Ctrl+N` / `Ctrl+S` / `Ctrl+F` | New note, save, focus search (standard `Ctrl+C`/`V`/`X`/`A`/`Z`/`Y` preserved) |
| Focus Timer | `Space` / `R` / `S` | Start/pause, reset, skip |
| Calendar | `Arrow keys` / `PageUp` / `PageDown` / `Home` | Navigate dates, previous/next month, jump to today |
| Settings | `Ctrl+F` / `Enter` / `Esc` | Focus search, open first result, clear search |

## Screen Reader, High Contrast & Motion Policy

- **UI Automation:** Interactive controls and icon buttons expose `AutomationProperties.Name` and stable `AutomationProperties.AutomationId`; `MediaPlayerControl` exposes `SeekTrackGrid` (`SeekTrackAutomationPeer`) with `AutomationControlType.Slider`, `IRangeValueProvider` (`IsReadOnly` when seeking is unavailable), and position/duration `ItemStatus`; restrained `LiveSetting="Polite"` announcements are used for explicit status changes (never for per-second timer ticks, clock updates, or background clipboard/note contents).
- **Keyboard Event Routing & Collapse Safety:** Widget `PreviewKeyDown` handlers respect focused `ButtonBase` controls, confirmation dialogs, and text inputs (`ClipboardControl`, `CalendarControl`, `TimerControl`, `NotesControl`); `MainWindow.OnMouseLeaveTick` preserves expansion while `IsKeyboardFocusWithin` is true and closes via `Esc` or external focus loss.
- **High Contrast & Scaling:** `ThemeService.ApplyHighContrastBrushes` maps notch and Settings brushes to `SystemColors` when Windows High Contrast is active. `ClipboardControl` wraps its root inside an adaptive vertical `ScrollViewer` and uses `WrapPanel` for its footer and confirmation actions so all privacy controls wrap and remain reachable without horizontal clipping across `100%`–`200%` text scaling inside the fixed `380 DIP` notch (OS display DPI scaling scales the entire window proportionally).
- **Reduced Motion:** `IPlatformWindowService.ShouldReduceMotion()` and `AppearanceSettings.MotionMode` disable/shorten decorative transitions while preserving status feedback.

## Planned Verification

A full physical Windows Narrator, OS High Contrast theme, and multi-DPI display scaling audit remains tracked under Milestone 5 in [ROADMAP.md](../../ROADMAP.md).
