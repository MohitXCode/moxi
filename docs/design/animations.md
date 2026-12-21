# Animations

Motion in Moxi should feel responsive, purposeful, and lightweight.

## Principles

- **Fast and calm:** Expand/collapse transitions should stay brief (typically 150–250 ms) with smooth deceleration easing.
- **GPU-friendly properties:** Animate transforms and opacity rather than expensive layout recalculations where possible.
- **Interruptible:** Mid-transition hover or click reversals should glide from the current value instead of jumping.
- **Reduced motion aware:** When `IPlatformWindowService.ShouldReduceMotion()` returns `true` (or the user enables `RespectReducedMotion`), transition immediately without decorative motion.
- **Idle cost zero:** Stop all storyboards and timers completely when the notch is at rest.

## Status

The initial `0.1.0-dev` shell toggles expansion instantaneously. Smooth animated transitions are planned for the Core Notch milestone.
