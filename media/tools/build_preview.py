#!/usr/bin/env python3
"""Build the self-contained favicon preview page.

No JavaScript anywhere: the light and dark treatments are rendered side by side
as static panels rather than behind a toggle, because sandboxed file viewers
(the Claude mobile app among them) strip inline scripts. Everything is inlined
as data: URIs so the page works from file:// with no server and no network.
"""
import base64
import html
import os

HERE = os.path.dirname(os.path.abspath(__file__))

CANDIDATES = [
    ("diamond-s23", "Infield diamond", "Green infield seen from above. The most distinctive shape in the set — nothing else on a tab bar looks like it, and the green/tan contrast survives both themes."),
    ("wmono-s42", "W on a baseball", "Reads as branding, not decoration: the W ties the mark to WPBL. Strongest 'this is a specific league's site' signal."),
    ("batball-s88", "Bat and ball crossed", "The classic sports-reference emblem. Instantly legible as baseball; least distinctive as *this* site."),
    ("ball-s23", "Plain baseball", "Cleanest silhouette in the set and the safest at 16px. Also the most generic."),
    ("ballbars-s11", "Ball on bar chart", "The only mark that says *stats* rather than *baseball*. Uses the site's own blue accent — the closest fit to the reference/leaderboard positioning."),
    ("diamond-s88", "Infield, tan", "Same idea as the green diamond but warmer and busier; the home-plate point is weaker at small sizes."),
    ("bats-s42", "Crossed bats", "Clean X. Thin strokes start to break up below 24px."),
    ("batbars-s88", "Bats as bars", "Three bats standing as a rising chart. Concept is good; at 16px it reads as three sticks."),
    ("batball-s42", "Bat and ball, alt", "Looser composition than s88, ball reads larger."),
    ("wmono-s23", "W on a baseball, alt", "Thinner W than s42 — more elegant, less legible small."),
    ("scoreboard-s23", "Scoreboard", "Great as a section header, wrong as a favicon: the numerals turn to noise at 16px."),
]

SIZES = (16, 20, 24, 32, 48)


def data_uri(path, mime):
    with open(path, "rb") as f:
        return f"data:{mime};base64," + base64.b64encode(f.read()).decode()


def panel(theme, png, svg):
    """One themed treatment: favicon sizes, a mock tab strip, the site header."""
    sizes = "".join(
        f'<figure class="sz"><img src="{png}" width="{s}" height="{s}" alt="">'
        f"<figcaption>{s}</figcaption></figure>"
        for s in SIZES
    )
    label = "Light theme" if theme == "light" else "Dark theme"
    return f"""
    <section class="panel {theme}">
      <h4>{label}</h4>
      <div class="sizes">{sizes}</div>
      <div class="tabstrip">
        <div class="tab"><img src="{png}" width="16" height="16" alt=""><span>WPBL Stats</span><i>&times;</i></div>
        <div class="tab dim"><img src="{png}" width="16" height="16" alt=""><span>Batting</span><i>&times;</i></div>
      </div>
      <div class="hdrmock">
        <img src="{svg}" width="22" height="22" alt="">
        <a>WPBL Stats</a><a class="mut">Batting leaders</a>
      </div>
    </section>"""


cards = []
for slug, title, note in CANDIDATES:
    png = data_uri(os.path.join(HERE, "finalists", f"{slug}.png"), "image/png")
    svg = data_uri(os.path.join(HERE, "finalists", f"{slug}.svg"), "image/svg+xml")
    cards.append(f"""
<article class="card">
  <header class="card-head">
    <img class="hero" src="{svg}" alt="{html.escape(title)}">
    <div>
      <h3>{html.escape(title)}</h3>
      <code>{slug}</code>
      <p class="note">{html.escape(note)}</p>
    </div>
  </header>
  <div class="panels">{panel('light', png, svg)}{panel('dark', png, svg)}</div>
  <div class="scaling">
    <figure><img class="big pix" src="{svg}" alt=""><figcaption>SVG scaled up &mdash; crisp edges</figcaption></figure>
    <figure><img class="big smooth" src="{png}" alt=""><figcaption>Same art, smoothed &mdash; for comparison</figcaption></figure>
  </div>
</article>""")

page = f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>WPBL Stats — favicon candidates</title>
<style>
  * {{ box-sizing:border-box; }}
  body {{ margin:0; padding:1.5rem 1rem 4rem; background:#fff; color:#18181b;
         font:16px/1.55 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;
         -webkit-text-size-adjust:100%; }}
  .wrap {{ max-width:1000px; margin:0 auto; }}
  h1 {{ font-size:1.6rem; margin:0 0 .35rem; }}
  .lede {{ color:#52525b; max-width:62ch; margin:0 0 1.75rem; }}
  .card {{ border:1px solid #e4e4e7; border-radius:10px; padding:1.1rem;
           margin-bottom:1.25rem; }}
  .card-head {{ display:flex; gap:1rem; align-items:flex-start; margin-bottom:1rem; }}
  .hero {{ width:64px; height:64px; image-rendering:pixelated; flex:none;
           background:#f4f4f5; border-radius:8px; padding:4px; }}
  .card h3 {{ margin:0 0 .15rem; font-size:1.1rem; }}
  .card code {{ font-size:.75rem; color:#71717a; }}
  .note {{ margin:.45rem 0 0; color:#52525b; font-size:.9rem; }}

  .panels {{ display:grid; gap:.75rem; grid-template-columns:1fr; }}
  @media (min-width:760px) {{ .panels {{ grid-template-columns:1fr 1fr; }} }}
  .panel {{ border-radius:9px; padding:.85rem .95rem 1rem; border:1px solid transparent; }}
  .panel.light {{ background:#ffffff; border-color:#e4e4e7; color:#18181b; }}
  .panel.dark  {{ background:#09090b; color:#f4f4f5; }}
  h4 {{ font-size:.7rem; text-transform:uppercase; letter-spacing:.06em;
        margin:0 0 .7rem; font-weight:600; opacity:.65; }}

  .sizes {{ display:flex; gap:.95rem; align-items:flex-end; flex-wrap:wrap;
            margin-bottom:.9rem; }}
  .sz {{ margin:0; text-align:center; }}
  .sz img {{ image-rendering:pixelated; display:block; margin:0 auto .25rem; }}
  .sz figcaption {{ font-size:.65rem; opacity:.6; }}

  .tabstrip {{ display:flex; gap:2px; padding:6px 6px 0; border-radius:8px 8px 0 0;
               margin-bottom:.9rem; }}
  .light .tabstrip {{ background:#dee1e6; }}
  .dark  .tabstrip {{ background:#202124; }}
  .tab {{ display:flex; align-items:center; gap:.45rem; padding:.4rem .6rem;
          border-radius:7px 7px 0 0; font-size:.75rem; max-width:190px; }}
  .light .tab {{ background:#fff; color:#18181b; }}
  .dark  .tab {{ background:#35363a; color:#f4f4f5; }}
  .tab.dim {{ background:transparent; opacity:.6; }}
  .tab img {{ image-rendering:pixelated; flex:none; }}
  .tab span {{ overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }}
  .tab i {{ font-style:normal; opacity:.55; }}

  .hdrmock {{ display:flex; align-items:center; gap:.75rem; padding:.6rem .75rem;
              border-radius:8px; font-size:.82rem; }}
  .light .hdrmock {{ border:1px solid #e4e4e7; }}
  .dark  .hdrmock {{ border:1px solid #27272a; }}
  .hdrmock img {{ image-rendering:pixelated; flex:none; }}
  .light .hdrmock a {{ color:#1d4ed8; }}
  .dark  .hdrmock a {{ color:#60a5fa; }}
  .hdrmock a.mut {{ opacity:.6; }}

  .scaling {{ display:flex; gap:1.25rem; flex-wrap:wrap; margin-top:1rem; }}
  .scaling figure {{ margin:0; }}
  .big {{ width:150px; height:150px; background:#f4f4f5; border-radius:8px; padding:8px; }}
  .big.pix {{ image-rendering:pixelated; }}
  .big.smooth {{ image-rendering:auto; }}
  .scaling figcaption {{ font-size:.7rem; color:#71717a; margin-top:.3rem;
                         max-width:150px; }}
  footer {{ color:#71717a; font-size:.85rem; margin-top:2rem;
            border-top:1px solid #e4e4e7; padding-top:1rem; }}
</style>
</head>
<body>
<div class="wrap">
  <h1>Favicon candidates — WPBL Stats</h1>
  <p class="lede">Eleven marks, generated with Pixellab (PixFlux, 32&times;32 native pixel art)
     and vectorised losslessly to SVG. Each is shown at the sizes a browser actually renders
     a favicon, in a mock tab strip, and in the site header — on both light and dark, side by
     side, because a favicon has to hold up on either tab bar. That test is what eliminated
     the black-silhouette designs, which vanished completely on dark.</p>

  {"".join(cards)}

  <footer>{len(CANDIDATES)} candidates drawn from 56 Pixellab generations
     (24 exploratory concepts, then 32 seed refinements of the 8 strongest).
     Small sizes use the native 32&times;32 PNG; the header and large renders use the SVG.</footer>
</div>
</body>
</html>
"""

out = os.path.join(HERE, "favicon-preview.html")
with open(out, "w") as f:
    f.write(page)
print(f"{out}  ({os.path.getsize(out) // 1024} KB)")
