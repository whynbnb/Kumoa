#!/usr/bin/env python3
"""Generate Kumoa app icons (PNG, ICO, ICNS) from the cleaned pixel-art source.

Requires Pillow. The source artwork lives in ``scripts/icon-artwork.png`` (a cleaned,
transparent-background illustration); this script composes platform-appropriate rounded
tiles from it:

* generic tile (used by ``icon.png`` / ``icon-1024.png`` / ``icon.ico``): small transparent
  margin and rounded corners so it looks at home on Windows, Linux and inside the app UI;
* macOS tile (used by ``icon.icns``): follows the macOS icon grid (824px rounded square on a
  1024px canvas with a soft drop shadow) so the artwork never overflows the safe area.
"""
from __future__ import annotations

import shutil
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src" / "Kumoa" / "Assets"
SOURCE = ROOT / "scripts" / "icon-artwork.png"
ASSETS.mkdir(parents=True, exist_ok=True)

# Soft periwinkle sky gradient that complements the artwork's orange cat and blue chain.
TILE_TOP = (244, 246, 255)
TILE_BOTTOM = (214, 222, 255)
INNER_BORDER = (255, 255, 255, 170)
CORNER_RADIUS_RATIO = 0.2245
ARTWORK_PADDING = 0.105


def _round_mask(size: int, radius: float) -> Image.Image:
    scale = 4
    mask = Image.new("L", (size * scale, size * scale), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (0, 0, size * scale - 1, size * scale - 1),
        radius=int(round(size * scale * radius)),
        fill=255,
    )
    return mask.resize((size, size), Image.LANCZOS)


def _gradient_tile(size: int) -> Image.Image:
    tile = Image.new("RGBA", (size, size))
    draw = ImageDraw.Draw(tile)
    for y in range(size):
        t = y / max(1, size - 1)
        color = (
            int(round(TILE_TOP[0] + (TILE_BOTTOM[0] - TILE_TOP[0]) * t)),
            int(round(TILE_TOP[1] + (TILE_BOTTOM[1] - TILE_TOP[1]) * t)),
            int(round(TILE_TOP[2] + (TILE_BOTTOM[2] - TILE_TOP[2]) * t)),
            255,
        )
        draw.line((0, y, size, y), fill=color)
    tile.putalpha(_round_mask(size, CORNER_RADIUS_RATIO))

    # Subtle inner highlight ring for depth.
    ring = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    rd = ImageDraw.Draw(ring)
    inset = max(1, int(round(size * 0.012)))
    rd.rounded_rectangle(
        (inset, inset, size - 1 - inset, size - 1 - inset),
        radius=int(round(size * (CORNER_RADIUS_RATIO - 0.012))),
        outline=INNER_BORDER,
        width=max(1, int(round(size * 0.008))),
    )
    tile.alpha_composite(ring)
    return tile


def _compose_tile(artwork: Image.Image, tile_size: int) -> Image.Image:
    """Renders the artwork centered on a rounded tile of ``tile_size`` pixels (supersampled)."""
    scale_up = 2
    s = tile_size * scale_up
    tile = _gradient_tile(s)

    max_w = int(s * (1 - 2 * ARTWORK_PADDING))
    max_h = int(s * (1 - 2 * ARTWORK_PADDING - 0.02))
    scale = min(max_w / artwork.width, max_h / artwork.height)
    aw, ah = max(1, int(round(artwork.width * scale))), max(1, int(round(artwork.height * scale)))
    art = artwork.resize((aw, ah), Image.LANCZOS)
    ax = (s - aw) // 2
    ay = (s - ah) // 2 - int(s * 0.004)
    tile.alpha_composite(art, (ax, ay))
    return tile.resize((tile_size, tile_size), Image.LANCZOS)


def make_generic_icon(artwork: Image.Image) -> Image.Image:
    """1024px full icon with a small transparent margin (Windows/Linux/in-app usage)."""
    canvas_size = 1024
    margin = 20
    tile_size = canvas_size - margin * 2
    tile = _compose_tile(artwork, tile_size)
    canvas = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    canvas.alpha_composite(tile, (margin, margin))
    return canvas


def _full_bleed_tile(artwork: Image.Image, size: int) -> Image.Image:
    """Renders the artwork on a full-bleed square gradient (no transparent edges).

    macOS 26+ wraps legacy .icns artwork in the system glass squircle, so a square
    canvas lets the system apply the mask while the artwork stays inside the safe area.
    """
    scale_up = 2
    s = size * scale_up
    tile = Image.new("RGBA", (s, s))
    draw = ImageDraw.Draw(tile)
    for y in range(s):
        t = y / max(1, s - 1)
        draw.line(
            (0, y, s, y),
            fill=(
                int(round(TILE_TOP[0] + (TILE_BOTTOM[0] - TILE_TOP[0]) * t)),
                int(round(TILE_TOP[1] + (TILE_BOTTOM[1] - TILE_TOP[1]) * t)),
                int(round(TILE_TOP[2] + (TILE_BOTTOM[2] - TILE_TOP[2]) * t)),
                255,
            ),
        )
    max_w = int(s * (1 - 2 * ARTWORK_PADDING))
    max_h = int(s * (1 - 2 * ARTWORK_PADDING - 0.02))
    scale = min(max_w / artwork.width, max_h / artwork.height)
    aw, ah = max(1, int(round(artwork.width * scale))), max(1, int(round(artwork.height * scale)))
    art = artwork.resize((aw, ah), Image.LANCZOS)
    tile.alpha_composite(art, ((s - aw) // 2, (s - ah) // 2 - int(s * 0.004)))
    return tile.resize((size, size), Image.LANCZOS)


def make_macos_icon(artwork: Image.Image) -> Image.Image:
    """1024px macOS icon: full-bleed square whose artwork respects the macOS safe area."""
    return _full_bleed_tile(artwork, 1024)


def main() -> int:
    if not SOURCE.exists():
        print(f"error: missing artwork source {SOURCE}", file=sys.stderr)
        return 1
    artwork = Image.open(SOURCE).convert("RGBA")
    artwork = artwork.crop(artwork.getbbox())

    generic = make_generic_icon(artwork)
    macos = make_macos_icon(artwork)

    generic.save(ASSETS / "icon.png")
    generic.save(ASSETS / "icon-1024.png")

    # Windows .ico with standard sizes.
    sizes = [16, 24, 32, 48, 64, 128, 256]
    generic.save(
        ASSETS / "icon.ico",
        format="ICO",
        sizes=[(s, s) for s in sizes],
    )

    # macOS .icns via iconutil.
    iconset = ASSETS / "_icon.iconset"
    if iconset.exists():
        shutil.rmtree(iconset)
    iconset.mkdir()
    mapping = {
        "icon_16x16.png": 16,
        "icon_16x16@2x.png": 32,
        "icon_32x32.png": 32,
        "icon_32x32@2x.png": 64,
        "icon_128x128.png": 128,
        "icon_128x128@2x.png": 256,
        "icon_256x256.png": 256,
        "icon_256x256@2x.png": 512,
        "icon_512x512.png": 512,
        "icon_512x512@2x.png": 1024,
    }
    for name, size in mapping.items():
        image = macos if size == 1024 else macos.resize((size, size), Image.LANCZOS)
        image.save(iconset / name)
    try:
        subprocess.run(
            ["iconutil", "-c", "icns", str(iconset), "-o", str(ASSETS / "icon.icns")],
            check=True,
        )
    except (OSError, subprocess.CalledProcessError) as exc:
        print(f"warning: could not build .icns: {exc}", file=sys.stderr)
    finally:
        shutil.rmtree(iconset, ignore_errors=True)

    print(f"Icons written to {ASSETS}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
