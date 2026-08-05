#!/usr/bin/env python3
"""Pixellab batch generator + exact pixel-art vectorizer for wpbl-stats media.

Usage:
    python3 pxl.py gen <batch.json>      generate every spec in a batch file
    python3 pxl.py svg <png> [out.svg]   vectorize a pixel-art PNG exactly
    python3 pxl.py balance
"""
import base64
import json
import os
import sys
import time
import urllib.error
import urllib.request
from concurrent.futures import ThreadPoolExecutor

API = "https://api.pixellab.ai/v1"
KEY = os.environ["PIXELLAB_API_KEY"]
OUT = os.path.dirname(os.path.abspath(__file__))
USAGE_LOG = os.path.join(OUT, "usage.jsonl")


def post(path, payload, timeout=300):
    req = urllib.request.Request(
        f"{API}{path}",
        data=json.dumps(payload).encode(),
        headers={"Authorization": f"Bearer {KEY}", "Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.load(r)


def b64_of(path):
    with open(path, "rb") as f:
        return {"type": "base64", "base64": base64.b64encode(f.read()).decode()}


def one(spec, outdir):
    """Run a single spec. Returns (name, ok, generations_used, note)."""
    name = spec["name"]
    dest = os.path.join(outdir, f"{name}.png")
    if os.path.exists(dest):
        return (name, True, 0.0, "cached")

    endpoint = spec.get("endpoint", "/generate-image-pixflux")
    # Any "<field>_file" key is a path sidecar: it is read off disk and sent as
    # the base64 "<field>" the API wants. Paths resolve against the scratchpad
    # root so a batch can point at the palette swatch or at an earlier wave.
    payload = {k: v for k, v in spec.items()
               if k not in ("name", "endpoint") and not k.endswith("_file")}
    for k, ref in spec.items():
        if k.endswith("_file") and ref:
            payload[k[:-5]] = b64_of(ref if os.path.isabs(ref) else os.path.join(OUT, ref))

    for attempt in range(4):
        try:
            r = post(endpoint, payload)
            break
        except urllib.error.HTTPError as e:
            body = e.read().decode()[:200]
            if e.code in (429, 500, 502, 503, 504) and attempt < 3:
                time.sleep(5 * (attempt + 1))
                continue
            return (name, False, 0.0, f"HTTP {e.code}: {body}")
        except Exception as e:  # noqa: BLE001 - network flakiness
            if attempt < 3:
                time.sleep(5 * (attempt + 1))
                continue
            return (name, False, 0.0, f"{type(e).__name__}: {e}")
    else:
        return (name, False, 0.0, "retries exhausted")

    # Single image, or a list of frames for the animation endpoints.
    imgs = r.get("images") or [r["image"]]
    for i, img in enumerate(imgs):
        p = dest if len(imgs) == 1 else os.path.join(outdir, f"{name}_f{i:02d}.png")
        with open(p, "wb") as f:
            f.write(base64.b64decode(img["base64"]))

    used = float(r.get("usage", {}).get("generations") or 0)
    with open(USAGE_LOG, "a") as f:
        f.write(json.dumps({"name": name, "usage": r.get("usage"), "frames": len(imgs)}) + "\n")
    with open(os.path.join(outdir, f"{name}.json"), "w") as f:
        json.dump({k: v for k, v in spec.items() if not k.startswith("_")
                   and k not in ("style_image", "init_image", "color_image")}, f, indent=2)
    return (name, True, used, f"{len(imgs)} frame(s)")


def gen(batch_path):
    batch = json.load(open(batch_path))
    outdir = os.path.join(OUT, batch["outdir"])
    os.makedirs(outdir, exist_ok=True)
    specs = batch["specs"]
    defaults = batch.get("defaults", {})
    specs = [{**defaults, **s} for s in specs]

    total = 0.0
    fails = []
    # Serialised waves keep style-reference dependencies honest; within a wave,
    # requests are independent so a small pool is safe.
    with ThreadPoolExecutor(max_workers=batch.get("concurrency", 4)) as ex:
        for name, ok, used, note in ex.map(lambda s: one(s, outdir), specs):
            total += used
            status = "ok " if ok else "FAIL"
            print(f"  {status} {name:<34} {note}", flush=True)
            if not ok:
                fails.append(name)
    print(f"\n{len(specs) - len(fails)}/{len(specs)} generated. Generations spent this batch: {total:g}")
    if fails:
        print("Failed: " + ", ".join(fails))


# --- exact pixel-art vectorisation -------------------------------------------
# Pixellab emits genuine pixel art: one image pixel = one art pixel. So the SVG
# is not a trace but a lossless restatement — merge runs of identical colour into
# rects, and the result scales to any size with perfectly hard edges.

def svg(png_path, out_path=None):
    from PIL import Image

    im = Image.open(png_path).convert("RGBA")
    w, h = im.size
    px = im.load()

    rects = []
    for y in range(h):
        x = 0
        while x < w:
            r, g, b, a = px[x, y]
            if a == 0:
                x += 1
                continue
            run = 1
            while x + run < w and px[x + run, y] == (r, g, b, a):
                run += 1
            rects.append((x, y, run, (r, g, b, a)))
            x += run

    # Vertically coalesce identical horizontal runs into taller rects.
    merged = {}
    order = []
    for x, y, run, c in rects:
        key = (x, run, c)
        prev = merged.get(key)
        if prev is not None and prev[1] + prev[2] == y:
            prev[2] += 1
        else:
            box = [x, y, 1, run, c]
            merged[key] = box
            order.append(box)

    parts = [
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" '
        f'shape-rendering="crispEdges" width="{w}" height="{h}">'
    ]
    for x, y, rh, run, (r, g, b, a) in order:
        col = f"#{r:02x}{g:02x}{b:02x}"
        op = "" if a == 255 else f' fill-opacity="{a / 255:.3f}"'
        parts.append(f'<rect x="{x}" y="{y}" width="{run}" height="{rh}" fill="{col}"{op}/>')
    parts.append("</svg>")

    out_path = out_path or os.path.splitext(png_path)[0] + ".svg"
    with open(out_path, "w") as f:
        f.write("".join(parts))
    return out_path, len(order)


if __name__ == "__main__":
    cmd = sys.argv[1]
    if cmd == "gen":
        gen(sys.argv[2])
    elif cmd == "svg":
        p, n = svg(sys.argv[2], sys.argv[3] if len(sys.argv) > 3 else None)
        print(f"{p} ({n} rects, {os.path.getsize(p)} bytes)")
    elif cmd == "balance":
        req = urllib.request.Request(f"{API}/balance", headers={"Authorization": f"Bearer {KEY}"})
        print(json.load(urllib.request.urlopen(req)))
