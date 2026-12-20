#!/usr/bin/env python3
"""Generate Kumoa app icons (PNG, ICO, ICNS) from code. Requires Pillow."""
from __future__ import annotations

import os
import shutil
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src" / "Kumoa" / "Assets"
ASSETS.mkdir(parents=True, exist_ok=True)
S = 2048  # supersampled canvas (2x of 1024)


def lerp(a: tuple[int, int, int], b: tuple[int, int, int], t: float) -> tuple[int, int, int]:
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))


def make_icon() -> Image.Image:
    # Diagonal indigo gradient background.
    top = (91, 124, 250)
    bottom = (38, 56, 178)
    bg = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    gradient = Image.new("RGBA", (S, S))
    pixels = gradient.load()
    for y in range(S):
        for x in range(S):
            t = min(1.0, max(0.0, (x * 0.35 + y * 0.65) / S))
            r, g, b = lerp(top, bottom, t)
            pixels[x, y] = (r, g, b, 255)

    # Rounded-square mask.
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((64, 64, S - 64, S - 64), radius=430, fill=255)
    bg.paste(gradient, (0, 0), mask)

    # Soft diagonal sheen in the upper-left.
    sheen = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    sd = ImageDraw.Draw(sheen)
    sd.ellipse((-600, -900, 1500, 900), fill=(255, 255, 255, 28))
    sheen = sheen.filter(ImageFilter.GaussianBlur(140))
    sheen.putalpha(Image.composite(sheen.getchannel("A"), Image.new("L", (S, S), 0), mask))
    bg = Image.alpha_composite(bg, sheen)

    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    white = (250, 249, 243, 255)
    amber = (247, 189, 86, 255)

    def sc(v: float) -> int:
        return int(round(v * S / 1024))

    def rounded_line(p1: tuple[float, float], p2: tuple[float, float], width: float, fill: tuple[int, int, int, int]) -> None:
        x1, y1 = sc(p1[0]), sc(p1[1])
        x2, y2 = sc(p2[0]), sc(p2[1])
        w = sc(width)
        d.line((x1, y1, x2, y2), fill=fill, width=w)
        r = w // 2
        for cx, cy in ((x1, y1), (x2, y2)):
            d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=fill)

    # Geometric "K" built from rounded strokes.
    rounded_line((336, 286), (336, 738), 96, white)
    rounded_line((360, 522), (666, 286), 96, white)
    rounded_line((360, 502), (692, 738), 96, white)

    # Amber bookmark spark.
    cx, cy, r = sc(756), sc(742), sc(50)
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=amber)
    # Small four-point sparkle above the dot.
    sx, sy, sr = sc(774), sc(292), sc(66)
    d.polygon(
        [
            (sx, sy - sr),
            (sx + sr * 0.28, sy - sr * 0.28),
            (sx + sr, sy),
            (sx + sr * 0.28, sy + sr * 0.28),
            (sx, sy + sr),
            (sx - sr * 0.28, sy + sr * 0.28),
            (sx - sr, sy),
            (sx - sr * 0.28, sy - sr * 0.28),
        ],
        fill=(255, 214, 128, 255),
    )

    # Clip the foreground to the rounded square and composite.
    layer.putalpha(Image.composite(layer.getchannel("A"), Image.new("L", (S, S), 0), mask))
    bg = Image.alpha_composite(bg, layer)

    # Subtle inner border.
    border = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    bd = ImageDraw.Draw(border)
    bd.rounded_rectangle((70, 70, S - 70, S - 70), radius=425, outline=(255, 255, 255, 40), width=10)
    bg = Image.alpha_composite(bg, border)

    return bg.resize((1024, 1024), Image.LANCZOS)


def main() -> int:
    icon = make_icon()
    icon.save(ASSETS / "icon.png")

    sizes = [16, 24, 32, 48, 64, 128, 256, 512]
    pngs = {}
    for size in sizes:
        image = icon.resize((size, size), Image.LANCZOS)
        pngs[size] = image
    pngs[256].save(ASSETS / "icon.ico", format="ICO", sizes=[(s, s) for s in sizes])

    # macOS .icns via iconutil.
    iconset = ASSETS / "_icon.iconset"
    if iconset.exists():
        shutil.rmtree(iconset)
    iconset.mkdir()
    mapping = {
        "icon_16x16.png": 16, "icon_16x16@2x.png": 32,
        "icon_32x32.png": 32, "icon_32x32@2x.png": 64,
        "icon_128x128.png": 128, "icon_128x128@2x.png": 256,
        "icon_256x256.png": 256, "icon_256x256@2x.png": 512,
        "icon_512x512.png": 512, "icon_512x512@2x.png": 1024,
    }
    for name, size in mapping.items():
        (icon.resize((size, size), Image.LANCZOS) if size != 1024 else icon).save(iconset / name)
    try:
        subprocess.run(["iconutil", "-c", "icns", str(iconset), "-o", str(ASSETS / "icon.icns")], check=True)
    except (OSError, subprocess.CalledProcessError) as exc:
        print(f"warning: could not build .icns: {exc}", file=sys.stderr)
    finally:
        shutil.rmtree(iconset, ignore_errors=True)

    # Extra export sizes used by the macOS bundle builder.
    icon.save(ASSETS / "icon-1024.png")
    print(f"Icons written to {ASSETS}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
