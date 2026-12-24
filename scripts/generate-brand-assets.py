#!/usr/bin/env python3
"""
Deterministic brand asset generator for Moxi (Phase 12B.2).
Prerequisites: Python 3.10+, Pillow (pip install pillow), Google Chrome or Microsoft Edge.
Generates production SVG masters, transparent RGBA PNGs, and multi-resolution moxi.ico.
"""
import os
import struct
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from PIL import Image

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BRAND_DIR = os.path.join(REPO_ROOT, "assets", "brand")
for sub in ["symbol", "wordmark", "lockups", "icons"]:
    os.makedirs(os.path.join(BRAND_DIR, sub), exist_ok=True)

# Approved E6 Signature Minimal paths (64x64 viewBox)
E6_MASTER = (
    '<path d="M12 11H21.5L32 24.5L42.5 11H52C55.3 11 58 13.7 58 17V39'
    'C58 46.7 51.7 53 44 53H37V36.5L32 43L27 36.5V53H20C12.3 53 6 46.7 6 39'
    'V17C6 13.7 8.7 11 12 11Z" fill="{fg}"/>'
    '<path d="M27 48H37V53H27V48Z" fill="{acc}"/>'
)
E6_SMALL = (
    '<path d="M11 10H21L32 24L43 10H53C56.3 10 59 12.7 59 16V40'
    'C59 47.7 52.7 54 45 54H37V36L32 43L27 36V54H19C11.3 54 5 47.7 5 40'
    'V16C5 12.7 7.7 10 11 10Z" fill="{fg}"/>'
    '<rect x="27" y="48" width="10" height="6" rx="1.5" fill="{acc}"/>'
)

# Approved W1 Geometric Compact wordmark paths, tightened to symmetric bounds (109x39 viewBox)
# Original artwork spanned x=6..102.7, y=8..34.5; shifted dy=-1.5 so y=6.5..33.0 (6.0u x-margin, 6.0u y-margin)
W1_PATHS = (
    '<g transform="translate(0,-1.5)">'
    '<path d="M6 34V9.5C6 8.7 6.7 8 7.5 8H11.5L20 21.5L28.5 8H32.5C33.3 8 34 8.7 34 9.5V34H28.8V17.2'
    'L21.4 29C20.8 30 19.2 30 18.6 29L11.2 17.2V34H6Z" fill="{fg}"/>'
    '<path fill-rule="evenodd" clip-rule="evenodd" d="M52 15C45.9 15 41 19.3 41 24.8C41 30.3 45.9 34.5 '
    '52 34.5C58.1 34.5 63 30.3 63 24.8C63 19.3 58.1 15 52 15ZM52 19.6C48.5 19.6 45.8 21.9 45.8 24.8'
    'C45.8 27.7 48.5 30 52 30C55.5 30 58.2 27.7 58.2 24.8C58.2 21.9 55.5 19.6 52 19.6Z" fill="{fg}"/>'
    '<path d="M69 15.5L76.8 24.8L69 34H74.8L80 27.8L85.2 34H91L83.2 24.8L91 15.5H85.2L80 21.7L74.8 15.5H69Z" fill="{fg}"/>'
    '<rect x="97.5" y="15.5" width="5.2" height="18.5" rx="2.6" fill="{fg}"/>'
    '<rect x="97" y="8" width="6.2" height="4.4" rx="2.2" fill="{acc}"/>'
    '</g>'
)

def write_svg(rel_path, viewbox, width, height, inner):
    svg = (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" '
        f'viewBox="{viewbox}" fill="none">{inner}</svg>\n'
    )
    root = ET.fromstring(svg)
    assert root.attrib["viewBox"] == viewbox
    full = os.path.join(BRAND_DIR, rel_path)
    with open(full, "w", encoding="utf-8", newline="\n") as f:
        f.write(svg)
    return full

# 1. Symbols
write_svg("symbol/moxi-symbol.svg", "0 0 64 64", 64, 64, E6_MASTER.format(fg="#F7F7F5", acc="#7A97FF"))
write_svg("symbol/moxi-symbol-dark.svg", "0 0 64 64", 64, 64, E6_MASTER.format(fg="#F7F7F5", acc="#7A97FF"))
write_svg("symbol/moxi-symbol-light.svg", "0 0 64 64", 64, 64, E6_MASTER.format(fg="#07080A", acc="#4361EE"))
write_svg("symbol/moxi-symbol-app.svg", "0 0 64 64", 64, 64, E6_MASTER.format(fg="#4361EE", acc="#F7F7F5"))
write_svg("symbol/moxi-symbol-small.svg", "0 0 64 64", 16, 16, E6_SMALL.format(fg="#F7F7F5", acc="#7A97FF"))
write_svg("symbol/moxi-symbol-mono-black.svg", "0 0 64 64", 64, 64, E6_MASTER.format(fg="#000000", acc="#000000"))
write_svg("symbol/moxi-symbol-mono-white.svg", "0 0 64 64", 64, 64, E6_MASTER.format(fg="#FFFFFF", acc="#FFFFFF"))

# 2. Wordmarks (symmetric 109x39 viewBox)
write_svg("wordmark/moxi-wordmark-dark.svg", "0 0 109 39", 109, 39, W1_PATHS.format(fg="#F7F7F5", acc="#7A97FF"))
write_svg("wordmark/moxi-wordmark-light.svg", "0 0 109 39", 109, 39, W1_PATHS.format(fg="#07080A", acc="#4361EE"))
write_svg("wordmark/moxi-wordmark-mono-black.svg", "0 0 109 39", 109, 39, W1_PATHS.format(fg="#000000", acc="#000000"))
write_svg("wordmark/moxi-wordmark-mono-white.svg", "0 0 109 39", 109, 39, W1_PATHS.format(fg="#FFFFFF", acc="#FFFFFF"))

# 3. Horizontal & Stacked Lockups
def horiz_lockup(fg, acc):
    sym = E6_MASTER.format(fg=fg, acc=acc)
    wm = W1_PATHS.format(fg=fg, acc=acc)
    return f'<g transform="translate(4,5) scale(0.5625)">{sym}</g><g transform="translate(46,4)">{wm}</g>'

def stacked_lockup(fg, acc):
    sym = E6_MASTER.format(fg=fg, acc=acc)
    wm = W1_PATHS.format(fg=fg, acc=acc)
    return f'<g transform="translate(44,6) scale(0.75)">{sym}</g><g transform="translate(15.5,58)">{wm}</g>'

write_svg("lockups/moxi-lockup-horizontal-dark.svg", "0 0 162 46", 162, 46, horiz_lockup("#F7F7F5", "#7A97FF"))
write_svg("lockups/moxi-lockup-horizontal-light.svg", "0 0 162 46", 162, 46, horiz_lockup("#07080A", "#4361EE"))
write_svg("lockups/moxi-lockup-horizontal-mono-black.svg", "0 0 162 46", 162, 46, horiz_lockup("#000000", "#000000"))
write_svg("lockups/moxi-lockup-horizontal-mono-white.svg", "0 0 162 46", 162, 46, horiz_lockup("#FFFFFF", "#FFFFFF"))
write_svg("lockups/moxi-lockup-stacked-dark.svg", "0 0 136 102", 136, 102, stacked_lockup("#F7F7F5", "#7A97FF"))
write_svg("lockups/moxi-lockup-stacked-light.svg", "0 0 136 102", 136, 102, stacked_lockup("#07080A", "#4361EE"))

# 4. Transparent RGBA PNGs via headless Chrome (--default-background-color=00000000)
CHROME = r"C:\Program Files\Google\Chrome\Application\chrome.exe"
if not os.path.exists(CHROME):
    CHROME = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

def render_transparent_png(svg_inner, size, out_path, ud_dir, tmp_html):
    svg = f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 64 64">{svg_inner}</svg>'
    html = f'<!doctype html><html><body style="margin:0;padding:0;background:transparent;width:{size}px;height:{size}px;overflow:hidden;">{svg}</body></html>'
    with open(tmp_html, "w", encoding="utf-8") as f:
        f.write(html)
    url = "file:///" + tmp_html.replace("\\", "/")
    subprocess.run([
        CHROME, "--headless=new", "--disable-gpu", "--no-first-run",
        f"--user-data-dir={ud_dir}", "--hide-scrollbars",
        "--default-background-color=00000000",
        "--force-device-scale-factor=1", f"--window-size={size},{size}",
        f"--screenshot={out_path}", url
    ], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    im = Image.open(out_path).convert("RGBA")
    assert im.size == (size, size), f"Size mismatch: {im.size}"
    # Verify corners are transparent (alpha == 0)
    for pt in [(0, 0), (size - 1, 0), (0, size - 1), (size - 1, size - 1)]:
        assert im.getpixel(pt)[3] == 0, f"Corner {pt} not transparent in {out_path}: {im.getpixel(pt)}"
    im.save(out_path, "PNG")

def build_ico(png_paths_and_sizes, ico_path):
    # Official Windows ICO: 32-bit BGRA DIB for <= 128px, PNG for 256px
    entries = []
    blobs = []
    for size, p in png_paths_and_sizes:
        if size >= 256:
            with open(p, "rb") as f:
                blob = f.read()
        else:
            im = Image.open(p).convert("RGBA")
            # Bottom-up BGRA pixel data + 1bpp AND mask
            px = im.tobytes("raw", "BGRA")
            row_bytes = size * 4
            bottom_up = b"".join(px[i * row_bytes:(i + 1) * row_bytes] for i in range(size - 1, -1, -1))
            and_stride = ((size + 31) // 32) * 4
            and_mask = b"\x00" * (and_stride * size)
            bih = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, len(bottom_up) + len(and_mask), 0, 0, 0, 0)
            blob = bih + bottom_up + and_mask
        entries.append((size, len(blob)))
        blobs.append(blob)

    header = struct.pack("<HHH", 0, 1, len(entries))
    offset = 6 + 16 * len(entries)
    dir_data = bytearray()
    for (size, length) in entries:
        w_byte = 0 if size >= 256 else size
        h_byte = 0 if size >= 256 else size
        dir_data.extend(struct.pack("<BBBBHHII", w_byte, h_byte, 0, 0, 1, 32, length, offset))
        offset += length

    with open(ico_path, "wb") as f:
        f.write(header)
        f.write(dir_data)
        for b in blobs:
            f.write(b)

with tempfile.TemporaryDirectory() as tmp:
    ud = os.path.join(tmp, "ud")
    tmp_html = os.path.join(tmp, "render.html")

    # 10-frame Windows Application ICO
    app_sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    app_frames = []
    for s in app_sizes:
        inner = (E6_SMALL if s <= 24 else E6_MASTER).format(fg="#4361EE", acc="#F7F7F5")
        out_png = os.path.join(tmp, f"app-{s}.png")
        render_transparent_png(inner, s, out_png, ud, tmp_html)
        app_frames.append((s, out_png))
    ico_path = os.path.join(BRAND_DIR, "icons", "moxi.ico")
    build_ico(app_frames, ico_path)

    # Tray icon PNGs (16, 20, 24, 32) for dark taskbar (white), light taskbar (obsidian), and accent
    for variant, fg, acc in [
        ("tray-dark", "#FFFFFF", "#FFFFFF"),
        ("tray-light", "#07080A", "#07080A"),
        ("tray-accent", "#7A97FF", "#F7F7F5"),
    ]:
        for s in [16, 20, 24, 32]:
            inner = E6_SMALL.format(fg=fg, acc=acc)
            out_png = os.path.join(BRAND_DIR, "icons", f"{variant}-{s}.png")
            render_transparent_png(inner, s, out_png, ud, tmp_html)

print("Generated all production SVGs, transparent PNGs, and 10-frame moxi.ico.")
