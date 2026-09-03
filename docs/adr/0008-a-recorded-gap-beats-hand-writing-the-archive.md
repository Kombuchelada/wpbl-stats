# A recorded gap beats hand-writing the Archive

## Status

Accepted — 2026-08-17.

## Context

Five frames exist in exactly one place. When `capture.py` retired on 2026-08-14 its working
copy — `~/Projects/wpbl-stats/archive` on Homelab — was frozen, and comparing every frame in
it against the second copy across the whole season turned up five that live there and nowhere
else: four `boxscore_updated` (08-05, 08-06, 08-08) and one `status_changed` (08-09), all on
`8alsgvzc90ypwphl`. (The other 47 one-sided frames are `subscribed` / `game_snapshot` /
`boxscore_snapshot` boundary frames from the working copy's own connections, and are worth
nothing.) This is fallout from #54, split out as #123 because hand-writing keys into the
canonical bucket is its own decision with its own blast radius.

They exist in one place for a knowable reason. `8alsgvzc90ypwphl` completed
`2026-08-02T12:29:47Z` and was revised by the provider up to +6.13 days later (caveat 32);
the port's reconciliation watch was bounded at five days at the time (1324cf8), so it had let
the game go before these frames arrived. 34ede7a widened the window to twelve. The gap is
closed going forward; the frames it already left behind are not collected by closing it.

Frames are the part of the Archive with no second chance — "some kinds exist nowhere else,
ever" (CONTEXT.md). Five of them living on one laptop, behind an encrypted home directory, in
a directory whose own documentation calls it not-the-Archive, is the exact shape this whole
project exists to avoid.

And yet nothing downstream is wrong. The `status_changed` frame announced `Final - Weather
Delay` → `Final`, and the port's REST snapshots hold the corrected body regardless
(`rest/boxscore/8alsgvzc90ypwphl/20260809T043822.476120Z.json`); the four `boxscore_updated`
deltas are intermediate reconciliation-window states whose settled values reach the Archive
the same way. What is at stake is archival completeness of the websocket frame stream for one
game's window — not any derived number, standing, or final state.

That leaves two ways to make the Archive complete again, and they cost different things.
**Fold them in**: merge the five frames into `ws/8alsgvzc90ypwphl/` at their arrival
positions and sync. This is the first time anything but Capture would have written a key into
the canonical bucket, and it demands a written answer to what a frame log means once that is
true — because "the Archive is what Capture wrote" is a load-bearing property (provenance runs
on it), and it is worth more than five frames if the choice is between them. **Record and
leave**: declare the five a known, dated gap, note it where a reader of the game would meet
it, and keep Homelab's frozen copy as the only witness.

## Decision

**The five frames stay where they are, as a recorded gap. The Archive is not hand-written to
close it.**

The Archive's completeness claim is amended, deliberately and for the first time: it holds
every distinct thing the provider said *except gaps recorded as such*, and this is the first
such gap. The cost of that amendment — a documented, dated hole in one game's frame log — is
smaller than the cost of the alternative, which is surrendering "the Archive is what Capture
wrote" for five frames that carry nothing downstream needs.

The gap is made discoverable from the game itself, in `docs/api-recon.md` caveat 32, so a
reader working on `8alsgvzc90ypwphl` meets it without first finding this ADR. Homelab's frozen
`./archive` is the sole witness to the five frames and must not be deleted; it was already
"kept in place and frozen" (`docs/capture-side-by-side.md`), and this decision makes that
load-bearing rather than merely tidy.

## Considered options

**Fold them in.** Completes the Archive and keeps the five frames in canonical storage with a
second copy. Rejected: it opens a write path into the bucket that only Capture has ever had,
and the property it spends — a frame log means exactly what Capture recorded on the wire, in
the order it arrived — underwrites provenance for everything derived. Building and blessing a
hand-write path, and answering in writing what a mixed-authorship frame log means, is a large
price for five frames that change no number.

**Record and leave.** Chosen. Cheapest to enact and spends the smaller property, the one that
was already softened the moment a working copy outlived its capture. Its cost is honest and
bounded: a permanent, single-witness dependency on one laptop for five frames, made explicit
rather than silent.

**Do neither (the status quo #123 rejects).** Not an option. The unacceptable state is the
one where the choice has not been made and the frames rely on a laptop by default rather than
by decision.

## Consequences

- Provenance stays clean. "The Archive is what Capture wrote" holds without exception, and no
  hand-write path into the canonical bucket is built or precedented.
- The five frames remain single-witness on Homelab. If that copy is lost they are gone for
  good — accepted, because each is either superseded by a REST body already in the Archive or
  an intermediate delta whose settled value is, so nothing derived depends on them.
- Homelab's frozen copy is now load-bearing and must not be deleted. Any future proposal to
  clean up that "stale working copy" reopens #123 before it can proceed. It has moved twice
  since this was written and the path here is not where to look for it: on 2026-08-31
  `./archive` was repointed at the bucket's second copy and the frozen tree parked at
  `./archive.local-capture` (#160), and #114 moved it again to
  `$WPBL_DATA_ROOT/wpbl-only/frozen-capture` with a symlink left behind.
- **It is no longer single-witness.** [ADR-0009](0009-homelab-only-data-leaves-homelab-encrypted.md)
  copies everything Homelab-only to the Vault nightly, encrypted, so the five frames now
  survive the loss of this machine. That softens the consequence above without reopening
  this decision: the Archive is still not hand-written, and the frozen copy is still *the*
  witness — there is simply now an encrypted copy of the witness off-site.
- The Archive's completeness invariant now admits recorded exceptions. The bar for adding
  another is this ADR's reasoning: the frames must be provably non-load-bearing *and*
  folding them in must cost a larger property than recording the gap does. This is not a
  general licence to leave frames uncollected.
- The decision does not resolve the underlying tension, it ratifies living with it. If the
  single-witness risk later becomes unacceptable, folding-in (#123, option 1) is still on the
  table and this ADR would be superseded.
