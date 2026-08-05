#!/usr/bin/env python3
"""Turn the chosen 32x32 pixel-art mark into the site's favicon asset set."""
import os
import subprocess
import sys

from PIL import Image

SRC = sys.argv[1]
DEST = sys.argv[2]
HERE = os.path.dirname(os.path.abspath(__file__))

os.makedirs(DEST, exist_ok=True)
art = Image.open(SRC).convert("RGBA")
assert art.size == (32, 32), art.size

# 1. SVG — the primary icon. A lossless restatement of the pixel grid, so it
#    stays crisp at any rasterisation size the browser picks.
subprocess.run(
    [sys.executable, os.path.join(HERE, "pxl.py"), "svg", SRC,
     os.path.join(DEST, "favicon.svg")],
    check=True, env={**os.environ, "PIXELLAB_API_KEY": "unused"},
)

# 2. ICO — legacy fallback and the target of the browser's unprompted
#    /favicon.ico request. 32 is native; 16 is resampled.
art.save(os.path.join(DEST, "favicon.ico"), sizes=[(16, 16), (32, 32)])

# 3. Apple touch icon. iOS composites onto black if the icon is transparent, so
#    give it an opaque tile. 160 = 32x5 keeps the pixel grid exact, centred in
#    the canonical 180 canvas.
tile = Image.new("RGBA", (180, 180), (244, 244, 245, 255))  # --gray-100
scaled = art.resize((160, 160), Image.NEAREST)
tile.paste(scaled, (10, 10), scaled)
tile.convert("RGB").save(os.path.join(DEST, "apple-touch-icon.png"))

for f in ("favicon.svg", "favicon.ico", "apple-touch-icon.png"):
    p = os.path.join(DEST, f)
    print(f"  {f:<22} {os.path.getsize(p):>6} bytes")
