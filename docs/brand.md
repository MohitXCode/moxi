# Moxi Brand Guidelines

**Moxi** (*"Your desktop, simplified."*) is an open-source, MIT-licensed native Windows desktop productivity utility.

## 1. Brand Name & Capitalization

- Always write **Moxi** in titlecase in prose, UI titles, and documentation.
- Use `moxi` in lowercase only for repository slugs, package names, and CLI identifiers.

## 2. Approved Symbol & Wordmark

- **Symbol (`E6 — Signature Minimal`):** A rounded top-edge notch capsule with a single decisive `M`-notch cutout and lower accent notch.
- **Wordmark (`W1 — Geometric Compact`):** Custom geometric `Moxi` lettering with balanced `M-o-x-i` optical spacing and a pill tittle on the `i`.
- **Lockups:** Use horizontal (`moxi-lockup-horizontal-*.svg`) for headers and READMEs; use stacked (`moxi-lockup-stacked-*.svg`) for centered onboarding or square social cards.

## 3. Brand Palette

| Role | Name | Hex | RGB |
| :--- | :--- | :--- | :--- |
| Primary Accent | Periwinkle | `#7A97FF` | `122, 151, 255` |
| Secondary Accent | Electric Blue | `#4361EE` | `67, 97, 238` |
| Dark Surface | Obsidian | `#07080A` | `7, 8, 10` |
| Elevated Dark | Graphite | `#181B23` | `24, 27, 35` |
| Light Ink / Surface | Warm White | `#F7F7F5` | `247, 247, 245` |

## 4. Clearspace & Minimum Sizes

- **Clearspace:** Maintain at least `8u` (`12.5%` of symbol width) around the standalone symbol and `6u` around the wordmark.
- **Minimum Sizes:**
  - **System Tray / Small UI:** `16×16` px using the simplified optical variant (`moxi-symbol-small.svg` / `tray-*-16.png`).
  - **Application Icon:** `16×16` through `256×256` px in `assets/brand/icons/moxi.ico` (Electric Blue `#4361EE` + Warm White `#F7F7F5` for visibility across light and dark Windows surfaces).
  - **Wordmark Lockup:** Minimum `20` px height (`~78` px width).

## 5. Background, Monochrome & Accessibility Usage

- **Dark Backgrounds:** Use `*-dark.svg` (Warm White `#F7F7F5` + Periwinkle `#7A97FF`).
- **Light Backgrounds:** Use `*-light.svg` (Obsidian `#07080A` + Electric Blue `#4361EE`).
- **Monochrome:** Use `*-mono-black.svg` (`#000000`) or `*-mono-white.svg` (`#FFFFFF`) when single-color reproduction is required.
- **System Tray:** `TrayIconService` selects `tray-dark-*` (white) on dark Windows taskbars and `tray-light-*` (obsidian) on light Windows taskbars, and respects Windows High Contrast `SystemColors`.

## 6. Incorrect Usage

Do not:
- Stretch, skew, or rotate the symbol or wordmark.
- Place the symbol inside unnecessary rounded-square app containers or add drop shadows/glows.
- Use Warm White `#F7F7F5` alone on light backgrounds where contrast drops below `3:1`.
- Embed proprietary fonts, external scripts, or raster images inside brand SVGs.
- Permanently place the logo inside the collapsed notch.

## 7. Source Assets & Regeneration

All production brand assets live in `assets/brand/`:

- `assets/brand/symbol/` — Master E6 SVGs (`moxi-symbol*.svg`)
- `assets/brand/wordmark/` — Master W1 SVGs (`moxi-wordmark-*.svg`)
- `assets/brand/lockups/` — Horizontal and stacked lockups (`moxi-lockup-*.svg`)
- `assets/brand/icons/` — Multi-resolution `moxi.ico` (`16`–`256` px) and tray PNGs (`16`–`32` px)

To regenerate all SVGs, transparent RGBA PNGs, and `moxi.ico` deterministically (requires Python 3.10+, Pillow, and Chrome/Edge):

```powershell
python scripts/generate-brand-assets.py
```

Moxi brand assets in this repository are provided under the repository's [MIT License](../LICENSE).
