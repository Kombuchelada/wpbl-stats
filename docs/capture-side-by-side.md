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
    --game <game-id> --frames-only
```

Two flags, for two reasons:

- **`--game`** because both archives hold history the other never saw — Homelab's goes back
  to the start of the season, the droplet's begins when capture was deployed. Unscoped, the
  diff is one enormous one-sided block, and the day being examined is invisible inside it.
- **`--frames-only`** because each recorder polls REST on its own clock, and during a live
  game every poll returns something different. Both are right, and comparing them measures
  only the offset between two timers. Frames are the half that cannot be re-fetched.

Expect one-sided lines around each connection: the provider replays current state to
whoever has just subscribed, so each archive holds its own `subscribed` and `*_snapshot`
frames, and whichever recorder connected first holds frames the other was not there for.
**The finding to look for is a frame in one archive and not the other while both were
connected** — that, and not a mismatched line count, is what "the port lost something"
looks like.
