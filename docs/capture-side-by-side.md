# Proving the capture port lost nothing

`tools/capture.py` recorded the feed first; the .NET capture service ([ADR-0003](adr/0003-capture-ingest-boundary-and-a-canonical-bucket.md))
replaces it. The only claim worth making about that port is **it lost nothing**, and that
is a claim about bytes — so it is checked by running both recorders and diffing what they
wrote, not by reading the two implementations side by side.

The check comes in two halves, because they need different things:

| Half | Needs | Where |
| --- | --- | --- |
| The recorders write the same thing from the same input | Nothing but a checkout | Here (#45) |
| They write the same thing from a real game's timing, drops and corrections | A live game day | [#52](https://github.com/Kombuchelada/wpbl-stats/issues/52) |

Only the second one decides whether `capture.py` retires ([#54](https://github.com/Kombuchelada/wpbl-stats/issues/54)).
This document is the apparatus both halves use.

## The three pieces

| | |
| --- | --- |
| `tools/replay-presto.py` | Serves one recording — a schedule body, boxscore snapshots out of the real archive, and a captured frame log — to every client that connects. |
| `tools/archive-diff.py` | Reduces an archive directory to a digest of *what the provider said*, and diffs two of them. |
| `scripts/capture-side-by-side.sh` | Runs both recorders against the replay server, then diffs — twice. |

## Running it

```sh
./scripts/capture-side-by-side.sh              # ~30s, temporary directories, no credentials
./scripts/capture-side-by-side.sh --keep       # leave both archives behind to poke at
```

A pass looks like this, and both lines are load-bearing:

```
payload: identical (8 line(s))
AGREE: same bodies, same frames, same order.
...
the seeded difference was flagged
PASS: the two recorders agree, and the diff can tell when they do not
```

**The second run is not decoration.** An empty diff is equally the signature of a tool that
compared nothing, so the script copies one archive, deletes a single frame from the middle
of a frame log, and requires the diff to fail on it. A run that agrees but does not flag the
seeded frame is a failed run, and the script exits non-zero on it.

Both recorders run with `--all` / `Capture:CaptureAll=true`, which takes *which games to
capture* out of the comparison — the two implementations genuinely disagree there
(api-recon quirk 16), and a diff mixing that with a recording difference says nothing about
either. **`--all` is for this experiment only**: in production it holds a socket on games
that finished days ago, and those look exactly like healthy quiet ones to the dead-man's
switch.

## Reading a diff

The digest has two sections and they mean different things.

**`payload` — what the provider said.** Every response body, deduplicated per prefix, and
every frame's `raw` text in arrival order. This is the irreplaceable half, and a difference
here is a difference in what the season's archive will contain. It decides the exit status.

**`notes` — each recorder's own bookkeeping.** Snapshot counts, connection events, type
hints. These differ routinely without either recorder being wrong:

- **Poll and snapshot cadence.** Configured separately on each side and never in step. It
  decides how many copies of an unchanged body land, not which bodies.
- **Connection vocabulary.** The port emits `disconnected` for a clean remote close;
  `capture.py` has no equivalent (it has `open`, `error`, `close` only).
- **Reconnects.** Two processes drop and retry at their own moments.

`--strict` fails on the notes too. It is the right flag when both recorders are pointed at
one replay server and nothing should differ at all; it is the wrong flag against the live
feed, where the notes differ by construction.

What the digest deliberately ignores: filenames (every snapshot is named for the instant it
was taken, so no two ever match), `received_at`, and the number of times an unchanged body
was archived.

## What replay cannot prove

Replay settles the recorders and nothing else. It serves the same bytes to both, from a
server that never drops a socket, in an order chosen by a file. A real game brings the
things that actually broke `capture.py` in the past: sockets dropped mid-inning, a status
that lags reality, late corrections, a `Final - Weather Delay` that reads as live forever.
That is why the go/no-go on retiring `capture.py` sits in #52 and not here.

## On a live game day (#52)

The two recorders run on different machines, writing to different places — `capture.py` on
Homelab into its own `archive/`, syncing nowhere, and the capture service on the droplet
into the working copy it syncs to the bucket. Two captures on *one* machine would stomp each
other in one `archive/`; that has no exception.

Bring the droplet's side down to Homelab through the bucket, which is canonical anyway:

```sh
./scripts/archive-pull.sh                    # the nightly pull, run by hand
python3 tools/archive-diff.py "$ARCHIVE_PULL_DEST" archive \
    --game <game-id> --day <first-pitch-date> --day <next-date> --frames-only
```

**Pass both dates for a night game, and nearly every game here is a night game.** First
pitch is 22:30Z or 23:30Z, so a session runs past midnight UTC and the Archive splits it
across two logs — one subscription, two files. `rr37bu1ieptkbzhp` ran 22:31:31Z to 23:59:54Z
in `2026-08-12.jsonl` and picked up at 00:00:01Z in `2026-08-13.jsonl`. Scoped to the second
date alone, the diff compares 263 frames and never looks at the first 44, and a run checking
a suspected loss would report agreement over a scope that excludes the innings in question.

Three flags, for three reasons:

- **`--game`** because both archives hold history the other never saw — Homelab's goes back
  to the start of the season, the droplet's begins when capture was deployed. Unscoped, the
  diff is one enormous one-sided block, and the day being examined is invisible inside it.
- **`--day`** because `--game` is not enough on its own, which is not obvious and cost a
  run to find out. The port stays subscribed to a finished game for twelve days
  (`Capture__ReconciliationDays`) to hear late corrections, so one game id owns a fortnight
  of frame logs — and a reconciliation day is a few hundred resubscribe frames the other
  recorder was never there for. Scoped to the game but not the day, the Aug 6 comparison
  below was 350 lines against 3,238; scoped to both, it is 289 aligned frames and six
  trailing ones. Repeatable, so give it every date the session touched — see above.
- **`--frames-only`** because each recorder polls REST on its own clock, and during a live
  game every poll returns something different. Both are right, and comparing them measures
  only the offset between two timers. Frames are the half that cannot be re-fetched.

A scope that matches nothing in either archive — a mistyped id, a date with no games —
exits non-zero and says so rather than reporting agreement. Two empty digests compare equal,
and that is the one shape this tool must never call a pass.

Expect one-sided lines around each connection: the provider replays current state to
whoever has just subscribed, so each archive holds its own `subscribed` and `*_snapshot`
frames, and whichever recorder connected first holds frames the other was not there for.
**The finding to look for is a frame in one archive and not the other while both were
connected** — that, and not a mismatched line count, is what "the port lost something"
looks like.

## What it found (#52, closed 2026-08-14)

Eight games between 2026-08-05 and 2026-08-14, every one of them with both recorders running
unattended. The verdict was **go**, and these are the numbers it rests on. Each row is a
whole session, both of its UTC dates where it ran past midnight — which is seven of the
eight.

| Session (UTC) | Game | Port | `capture.py` | Content frames only `capture.py` had |
| --- | --- | --- | --- | --- |
| 08-05 + 08-06 | `v7zr9elz0xc5lqbw` | 365 | 344 | none |
| 08-06 + 08-07 | `tcvtrxvuqrl488nu` | 526 | 439 | none |
| 08-07 + 08-08 | `qik38y6p8336rqzc` | 718 | 309 | none |
| 08-08 | `dmgjo870o24ty4q8` | 472 | 400 | none |
| 08-08 + 08-09 | `8m8qyyfytlcngh7s` | 716 | 302 | none |
| 08-09 + 08-10 | `uqnlzivjhyjg4cj9` | 804 | 47 | none |
| 08-12 + 08-13 | `rr37bu1ieptkbzhp` | 682 | 263 | none |
| 08-13 + 08-14 | `oxmfgfm084vlisfi` | 568 | 385 | none |

Across all eight, `capture.py` holds exactly nine frames the port does not, and every one is
a `subscribed` frame from one of its own reconnects. Not one is a frame of what the provider
said about a game. The port's surplus is likewise mostly boundary frames — it resubscribes on
a reconciliation cadence and `capture.py` does not resubscribe at all — with the content
exceptions called out below.

**`capture.py` lost a whole game.** Row `uqnlzivjhyjg4cj9`, Aug 9 23:30Z–Aug 10 02:28Z: it
holds 44 pre-game frames and then three more from a reconnect eleven hours after the final
out. Forty-seven frames for a game the port recorded in 804. The 322 `boxscore_updated`, 9
`score_changed` and 15 `status_changed` frames of the game itself exist in one archive only,
and it is not the Python's. That is the fact that decided this: the backstop is less reliable
than the thing it was backing up, and a second recorder that misses a game while looking
healthy is worse than no second recorder, because it is believed.

It also missed content the port caught on `rr37bu1ieptkbzhp` (2 `boxscore_updated`),
`oxmfgfm084vlisfi` (2 `status_changed`, 1 `boxscore_updated`) and `qik38y6p8336rqzc`
(1 `boxscore_updated`).

### The one frame the port lost, and why it is not a no-go

Game `8alsgvzc90ypwphl` was corrected from `Final - Weather Delay` to `Final` at
2026-08-08T15:34:22Z. `capture.py` was still subscribed and archived the `status_changed`
and `boxscore_updated` frames; the port was not, and did not.

It is a closed bug, not a live one. The reconciliation watch (1324cf8) shipped on Aug 7 with
a five-day window; that game had completed 2026-08-02T12:29:47Z, putting it 5.3 days past
and just outside. 34ede7a widened the window to the twelve days it is now, and the droplet
resubscribed to the game at 2026-08-09T04:38:22Z — after the correction.

Both fixes were live before the last three game days in the table (08-10, 08-13, 08-14; the
08-09 row's game had finished by 01:38Z, before the 04:38Z resubscribe), and those three lost
nothing. The dates are worth keeping straight rather than rounding to "it was fixed": the
window went to twelve days on the strength of *this* game arriving at +5.40 days (the
reasoning for the number is written up in `CaptureOptions.ReconciliationDays`), so the gap
and the fix are the same story told from two ends.

The correction itself was never lost. It is in the port's REST boxscore snapshots
(`rest/boxscore/8alsgvzc90ypwphl/20260809T043822.476120Z.json`, `source_updated_at`
2026-08-08T15:34:22Z), and the port had already recorded the `Final` status two days
earlier. The frame announcing the change went missing; the change did not.

### What became of Homelab's `./archive`

`capture.py` wrote into `~/Projects/wpbl-stats/archive`, a working copy that synced nowhere.
It is **kept in place and frozen** — nothing writes to it now, and it is deliberately not
deleted, because it is not quite redundant.

Comparing every frame in it against the second copy, across the whole season: 52 frames exist
in Homelab's copy alone, and 47 of them are `subscribed` / `game_snapshot` /
`boxscore_snapshot` boundary frames from its own connections — the provider replaying state
to a client that just subscribed, which is not news at any price. The other five are real:
four `boxscore_updated` (08-05, 08-06, 08-08) and one `status_changed` (08-09), all on
`8alsgvzc90ypwphl`, all inside the five-day-window gap described above.

Five frames that exist in exactly one place, and that place is a laptop with an encrypted
home directory, is the shape this whole project exists to avoid. The decision on what to do
about it — [#123](https://github.com/Kombuchelada/wpbl-stats/issues/123) — was made on
2026-08-17: **record and leave**, not fold in. The five carry nothing downstream needs (the
corrected body reaches the Archive by REST regardless), and hand-writing keys into the
canonical bucket would spend a larger property — "the Archive is what Capture wrote" — than
five frames are worth. They are declared a known, dated gap in
[ADR-0008](adr/0008-a-recorded-gap-beats-hand-writing-the-archive.md) and are discoverable
from the game itself in `docs/api-recon.md` caveat 32. The consequence for this directory is
the one already stated above with new weight: it is **frozen and not to be deleted**, because
it is now the sole witness to those five frames.

### Where the run deviated from what #52 asked for

#52 specified `--all` on both sides to take game selection out of the comparison. It ran
without it, on both: `Capture__CaptureAll` is forbidden in production for good reason
(`deploy/capture.env.example`), and turning it on for a fortnight to make a diff tidier
would have meant holding sockets on dead games in the one deployment that matters.
`--game` with `--day` does the same job after the fact and costs the provider nothing.
