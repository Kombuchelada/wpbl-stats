#!/usr/bin/env python3
"""Build media/catalog.html — an index of every asset in the backlog.

References files relatively rather than inlining them, so the page stays a few
KB in git. Open it from disk; no server needed. No JavaScript, so it renders in
sandboxed file viewers too.
"""
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def listing(subdir, exts=(".png",)):
    d = os.path.join(ROOT, subdir)
    return sorted(f for f in os.listdir(d) if f.endswith(exts))


def tiles(subdir, files, cls, label=lambda f: f.rsplit(".", 1)[0]):
    return "".join(
        f'<figure class="{cls}"><img src="{subdir}/{f}" alt="" loading="lazy">'
        f"<figcaption>{label(f)}</figcaption></figure>"
        for f in files
    )


icons = listing("icons")
# The symbol set was generated at two seeds; show them paired.
stems = sorted({f.rsplit("-s", 1)[0] for f in icons})
icon_rows = "".join(
    f'<figure class="ico"><span>'
    + "".join(f'<img src="icons/{s}-s{seed}.png" alt="" loading="lazy">'
              for seed in (5, 61) if f"{s}-s{seed}.png" in icons)
    + f"</span><figcaption>{s}</figcaption></figure>"
    for s in stems
)

scenes = tiles("scenes", listing("scenes"), "scene")
sprites = tiles("sprites", listing("sprites"), "sprite")
gifs = tiles("animations", listing("animations", (".gif",)), "gif")
cards_action = tiles("cards/action", listing("cards/action"), "card")
cards_portrait = tiles("cards/portrait", listing("cards/portrait"), "card")
alt_first = tiles("cards/alternates/first-pass", listing("cards/alternates/first-pass"), "card")
alt_unpicked = tiles("cards/alternates/unpicked", listing("cards/alternates/unpicked"), "card")
bitforge = tiles("icons/alternates/bitforge-failed",
                 listing("icons/alternates/bitforge-failed"), "ico")
scene_alt = tiles("scenes/alternates", listing("scenes/alternates"), "scene")
fav_r1 = tiles("favicon/explorations/round-1", listing("favicon/explorations/round-1"), "fav")
fav_r2 = tiles("favicon/explorations/round-2", listing("favicon/explorations/round-2"), "fav")
favs = tiles("favicon", [f for f in listing("favicon") if not f.startswith("alt-")], "fav")

html = f"""<!doctype html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>WPBL Stats — pixel art media backlog</title>
<style>
  body {{ margin:0; padding:1.5rem 1rem 4rem; background:#fff; color:#18181b;
         font:16px/1.55 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif; }}
  .wrap {{ max-width:1080px; margin:0 auto; }}
  h1 {{ font-size:1.6rem; margin:0 0 .3rem; }}
  h3 {{ font-size:.95rem; margin:1.8rem 0 .2rem; }}
  h2 {{ font-size:1.15rem; margin:2.5rem 0 .3rem; padding-top:1rem;
        border-top:1px solid #e4e4e7; }}
  p.lede, p.sub {{ color:#52525b; max-width:68ch; }}
  p.sub {{ margin:.2rem 0 1rem; font-size:.9rem; }}
  .grid {{ display:flex; flex-wrap:wrap; gap:1rem; }}
  figure {{ margin:0; text-align:center; }}
  figcaption {{ font-size:.68rem; color:#71717a; margin-top:.3rem;
                word-break:break-word; }}
  img {{ image-rendering:pixelated; display:block; }}
  .ico span {{ display:flex; gap:.35rem; background:#f4f4f5; border-radius:6px;
               padding:.4rem; }}
  .ico img {{ width:48px; height:48px; }}
  .ico {{ width:116px; }}
  .fav img {{ width:72px; height:72px; background:#f4f4f5; border-radius:6px;
              padding:4px; }}
  .fav {{ width:88px; }}
  .sprite img {{ width:96px; height:96px; background:#f4f4f5; border-radius:6px; }}
  .sprite {{ width:104px; }}
  .gif img {{ width:128px; background:#f4f4f5; border-radius:6px; }}
  .gif {{ width:136px; }}
  .scene img {{ max-width:100%; border-radius:6px; }}
  .scene {{ width:264px; }}
  .card img {{ width:136px; border-radius:4px; }}
  .card {{ width:144px; }}
  .scene img[src*="banner"] {{ width:100%; }}
  code {{ background:#f4f4f5; padding:.1rem .3rem; border-radius:3px;
          font-size:.85em; }}
</style></head><body><div class="wrap">
<h1>Pixel art media backlog</h1>
<p class="lede">Everything generated with Pixellab for wpblstats.com. The infield
mark in <em>Favicon candidates</em> is the one that shipped; the rest is unused
stock to draw on later. Regenerate or extend any of it with
<code>media/tools/pxl.py</code> — see <code>media/README.md</code>.</p>

<h2>Favicon candidates</h2>
<p class="sub">32&times;32 PixFlux art, vectorised losslessly to SVG.
<code>diamond-s88</code> shipped.</p>
<div class="grid">{favs}</div>

<h2>Section symbols &mdash; {len(stems)} subjects, two seeds each</h2>
<p class="sub">One coherent set for navigation, stat sections, and empty/error
states. Style parameters were held identical across every prompt; only the
subject changed.</p>
<div class="grid">{icon_rows}</div>

<h2>Scenes and textures</h2>
<p class="sub">Larger decorative art for headers and empty states. Every scene
with people in it was generated with women players and deliberately plain,
logo-free uniforms.</p>
<div class="grid">{scenes}</div>

<h2>Character sprites &mdash; 64&times;64</h2>
<p class="sub">Animation reference frames, also usable as standalone art.</p>
<div class="grid">{sprites}</div>

<h2>Trading cards &mdash; portraits</h2>
<p class="sub">Blank nameplates on purpose: that is where a real player name would be
composited. Caps are deliberately blank too &mdash; the first pass put letter monograms on
them that read as real club marks. Those originals are under <em>Alternates</em>.</p>
<div class="grid">{cards_portrait}</div>

<h2>Trading cards &mdash; action</h2>
<p class="sub">22 cards &mdash; 8 Black, 6 Asian, 5 white, 3 Latina. The first pass was uniformly white because the prompts described a pose and never a person.</p>
<div class="grid">{cards_action}</div>

<h2>Animations</h2>
<p class="sub">The spinning ball came from <code>/rotate</code> (8 directions)
and is the only one that is genuinely production-ready. The rest came from
<code>/animate-with-text</code>, which caps at 4 frames per call and handles
simple motion far better than a human swing.</p>
<div class="grid">{gifs}</div>

<h2>Alternates &mdash; kept, not picked</h2>
<p class="sub">Nothing generated in the session was thrown away. Everything below lost on
one detail while still being usable art, and most of it is fixable by overpainting a few
pixels &mdash; a monogram off a cap, a nameplate wiped back to blank.</p>

<h3>Cards not picked</h3>
<p class="sub">Rejected for a cap monogram, stadium signage, gibberish on the nameplate, or
a pose that came out static. The art itself is fine.</p>
<div class="grid">{alt_unpicked}</div>

<h3>Cards, first pass</h3>
<p class="sub">The originals. Uniformly white players, and the portraits carry the cap
monograms &mdash; an NY, a B, a P &mdash; that prompted the reshoot.</p>
<div class="grid">{alt_first}</div>

<h3>Scenes, first pass</h3>
<p class="sub">Male players in MLB-adjacent uniforms. Superseded by the hero2 scenes.</p>
<div class="grid">{scene_alt}</div>

<h3>Bitforge run</h3>
<p class="sub">42 generations trying to lock a house style from the favicon as a style
anchor. It copied the diamond's silhouette instead of its rendering. Kept as the evidence
for why the README says not to retry it this way.</p>
<div class="grid">{bitforge}</div>

<h3>Favicon exploration</h3>
<p class="sub">The 24 opening concepts and the 32 seed refinements the shipped mark
came out of.</p>
<div class="grid">{fav_r1}{fav_r2}</div>
</div></body></html>
"""

out = os.path.join(ROOT, "catalog.html")
with open(out, "w") as f:
    f.write(html)
print(f"{out} ({os.path.getsize(out) // 1024} KB)")
