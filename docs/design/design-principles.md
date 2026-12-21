# Design Principles

Moxi is designed to feel like a calm, refined native desktop utility that complements the user's workspace rather than competing for attention.

## Aesthetic Direction

- **Minimal:** Show only what matters at rest; reveal controls progressively on expansion.
- **Unobtrusive:** Sit cleanly at the top center of the screen with soft elevation and crisp edges.
- **Consistent:** Share one coherent set of surface, border, and typography tokens across all widgets.

## Initial Visual Tokens (`src/Moxi.App/Themes/Colors.xaml`)

| Token | Value | Purpose |
| --- | --- | --- |
| `MoxiBackgroundBrush` | `#050505` | Primary seamless black notch background |
| `MoxiElevatedSurfaceBrush` | `#141414` | Menus and elevated surfaces |
| `MoxiSecondarySurfaceBrush` | `#1C1C1E` | Secondary controls and subtle containers |
| `MoxiPrimaryTextBrush` | `#F5F5F7` | Primary high-contrast text |
| `MoxiSecondaryTextBrush` | `#A1A1AA` | Secondary labels and date text |
| `MoxiMutedTextBrush` | `#8E8E93` | Muted captions and hints |
| `MoxiAccentBrush` | `#8B9CFF` | Active accent indicator and pinned state |
| `MoxiSubtleBorderBrush` | `#1FFFFFFF` | Translucent white hairline divider/border |

## Guidelines for Upcoming UI Work

- **Typography:** Prefer Windows system UI font (`Segoe UI Variable` on Windows 11, `Segoe UI` fallback on Windows 10) for native clarity.
- **Spacing:** Use a 4 px base grid (4, 8, 12, 16, 24 px).
- **Corner radii:** Use concentric radii (outer notch radius larger than inner card/button radius).
- **Icons:** Use a single crisp monochrome vector icon set; avoid mixing emoji into product chrome.
- **Themes:** Support System, Dark, and Light themes once theme switching is implemented.
