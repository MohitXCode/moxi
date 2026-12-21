# Accessibility

Moxi aims to be usable with keyboard, assistive technologies, and motion/contrast preferences.

## Baseline Requirements

- **Keyboard navigation:** All interactive controls must be reachable via `Tab`, activatable via `Enter`/`Space`, and dismissible via `Esc`.
- **Accessible names:** Every icon-only or ambiguous button must define `AutomationProperties.Name`.
- **Focus indicators:** Maintain clearly visible keyboard focus styles on all interactive elements.
- **Color contrast:** Maintain WCAG AA contrast (at least 4.5:1 for normal text) across dark, light, and high-contrast themes.
- **Reduced motion:** Always query `IPlatformWindowService.ShouldReduceMotion()` (backed by `SystemParameters.ClientAreaAnimation`) and skip or shorten decorative transitions when animations are disabled.

## Planned Verification

A full Windows Narrator, high-contrast theme, and DPI scaling audit is tracked under Milestone 5 in [ROADMAP.md](../../ROADMAP.md).
