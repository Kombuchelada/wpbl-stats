# Pixel art media

Source art for the site, generated with [Pixellab](https://www.pixellab.ai) in a single
session against a subscription that was about to lapse. **Nothing in here is served.**
The site's live assets live in `src/WpblStats.Web/wwwroot/`; this directory is the
backlog, and an asset only ships once it is deliberately copied across.

Open [`catalog.html`](./catalog.html) to see everything at once.

## What shipped

The favicon, and only the favicon. It is `favicon/diamond-s88.png` — a baseball infield
seen from above — installed as three files in `wwwroot/`:

| File | Why |
| --- | --- |
| `favicon.svg` | The primary icon. Crisp at any size. |
| `favicon.ico` | The request browsers make on their own, before reading any markup. |
| `apple-touch-icon.png` | iOS composites a transparent icon onto black, so this one is opaque. |

Rebuild all three from any 32×32 source with:

```bash
python3 media/tools/build_favicon.py media/favicon/diamond-s88.png src/WpblStats.Web/wwwroot
```

### The SVG is not a trace

Pixel art is already a grid of flat-coloured squares, so `pxl.py svg` restates that grid
exactly — identical horizontal runs merged into `<rect>`s, `shape-rendering="crispEdges"`.
There is no tracing and no fidelity loss, and the output scales to any size with hard
edges. It costs about 14K uncompressed and 1.4K gzipped, which `MapStaticAssets()` already
does for us.

Small sizes still use the PNG. A 32×32 grid rasterised down to 16 puts every art pixel on
a half pixel, and the ICO's purpose-built 16×16 beats it.

## Regenerating and extending

`tools/pxl.py` is a batch runner over the Pixellab REST API. A batch is a JSON file of
specs; `defaults` are merged into each one, and any `<field>_file` key is read off disk
and sent as the base64 `<field>` the API wants. Existing output is treated as a cache, so
re-running a batch only fills gaps.

```bash
export PIXELLAB_API_KEY=...
python3 media/tools/pxl.py gen media/tools/batches/batch3.json   # the symbol set
python3 media/tools/pxl.py svg some-art.png                      # vectorise
python3 media/tools/pxl.py balance
```

Every prompt used is preserved verbatim in `tools/batches/`. That is the real asset here —
the art is cheap to regenerate, the prompt tuning was not.

**Note on `balance`:** it reports a small negative USD figure on a subscription account and
that is not an error. Subscription usage is billed in `generations`, which is what the
per-response `usage` field reports.

## What worked, and what to not waste generations on again

**PixFlux (`/generate-image-pixflux`) is the workhorse.** Everything worth keeping came
from it. For icons, the settings that held up at tab size were `outline: single color black
outline`, `shading: flat shading`, `detail: low detail`, and `no_background: true`. Holding
those identical across every prompt and varying only the subject is what makes the symbol
set look like a set.

**Generate at the size you intend to use.** 32×32 art is legible at 32×32; the same design
rendered at 64 and scaled down is mush.

**Both canvas dimensions must be divisible by 4.** A 136×190 card is rejected with a 422
naming the nearest legal height. Nothing is billed for the rejection, so this costs a round
trip rather than generations.

**Prompt the subject to fill the frame.** Coverage below ~90% of the canvas is the single
biggest cause of an icon fading out at 16px, and it is invisible until you look at it small.

**Test on both themes before choosing.** Three strong candidates — a batter, a pitcher, a
home plate — were pure black silhouettes that vanished completely against a dark tab bar.

**Bitforge (`/generate-image-bitforge`) failed at what it looked perfect for.** The plan was
to lock one house style across the whole icon set by passing the favicon as `style_image`.
It does not work with a single-object anchor: at `style_strength: 55` every icon came back
as a tan ring wearing the diamond's silhouette, and at 10–25 the shapes were still wrong and
the palette still swamped. 42 generations, nothing usable, not kept. A style anchor needs to
show the *rendering* across varied subjects — a sprite sheet — not one finished icon. Until
such a sheet exists, locked PixFlux parameters are the better tool.

**`/animate-with-text` caps at 4 frames per call**, whatever `n_frames` says; the
`inpainting_images`/`mask_images` defaults are fixed 4-length arrays. `start_frame_index`
looks like the intended way to extend a sequence across calls. It handles simple motion
(a flag waving, a ball spinning) well and complex human motion badly — the batter's limbs
detach mid-swing at 64×64.

**`/rotate` produced the best animation by far.** Eight calls stepping `to_direction` around
the compass gave a clean spinning ball with the seam tracking correctly —
`animations/ball-spin-rotate.gif`, the one asset here that is production-ready as-is.

**`/animate-with-skeleton` was not attempted.** It wants hand-authored keypoints per frame,
so it is a rigging job rather than a prompt, and worth the effort only for a character
animation the site actually needs.

## Content rules for anything generated later

- **Women players.** It is a women's league. Unprompted, the model draws men — the first
  pass at dugout and home-plate scenes came back entirely male and had to be redone.
- **No logos, no lettering, no team insignia.** The first pass also invented uniform marks
  close enough to real MLB clubs to be a problem for a site whose footer says it is
  unaffiliated. Ask for plain uniforms explicitly and put logos and text in
  `negative_description`; then look at the result, because it still slips numbers in.
- **Name the cap separately.** Asking for plain uniforms is not enough on a portrait — the
  first card run put an NY, a B and a P on the caps anyway. `plain solid colour cap with a
  completely blank front, no letter on the cap` in the prompt, plus `cap logo, letter on
  cap, monogram, initials` in `negative_description`, is what actually cleared them.
- **Ask for the players you want.** Left alone the model draws one face over and over. The
  portrait set names skin tone, hair and age per prompt, which is both more representative
  of a real league and more useful as placeholder art.
- **Leave nameplates blank.** Card frames come back with an empty plate when asked, which is
  the useful form: real names get composited on later. Any text the model writes itself is
  gibberish at this resolution.
- Prefer `hero2-*` over any superseded `hero-*` scene. The three that failed both rules
  were deleted rather than kept.

## Layout

```
favicon/     11 candidate marks, PNG + losslessly vectorised SVG
             (alt-fill-green.png is the highest-contrast option at 16px, unpicked)
icons/       42 section symbols x 2 seeds — nav, stat sections, empty/error states
cards/       136x188 trading cards, blank nameplates — action/ and portrait/
scenes/      hero art, banners, and two seamless textures
sprites/     64x64 characters, also the animation reference frames
animations/  GIFs, with every source frame under frames/
tools/       the batch runner, the favicon builder, and every prompt used
```

## Cost

293 generations. 42 of them were the Bitforge dead end, and 16 were the first card
portraits, which were dropped for the cap monograms described above.
