# Homelab-only data leaves Homelab encrypted

## Status

Accepted — 2026-08-17. Decided in the #114 grilling; #114 builds it.

## Context

Two things have Homelab as their only durable home. The origin access log's long copy
(`$WPBL_DATA_ROOT/backups/wpbl-access`) is the only record of the site's traffic history older
than the droplet's 30 days and Cloudflare's 8 — indefinite retention on Homelab is the
stated point of the pull (`deploy/ANALYTICS.md`). And the frozen legacy working copy
(`~/Projects/wpbl-stats/archive`) is the sole witness to the Archive's one recorded gap,
a role ADR-0008 made load-bearing. `deploy/RECOVERY.md` has a paragraph for "the bucket
is gone" and one for "the droplet is gone", and nothing for "Homelab is gone" — so both
of these would simply end with the machine.

The obvious destination is closed, deliberately. The access log holds visitor IP
addresses, and `ANALYTICS.md` decides that those have no business in the league's public
record — the Spaces bucket is pulled to a second machine and read by the site itself.
\#114 requires any answer to deal with that decision rather than around it, and asks for
the general method: whatever else ends up Homelab-only should be covered by the same
answer, not by a fresh debate each time.

## Decision

**Homelab-only data is a place, and that place leaves Homelab encrypted, nightly, to a
bucket Homelab can add to but never destroy. The off-site copy is the Vault.**

- **The category is a directory, not a list.** `$WPBL_DATA_ROOT/wpbl-only/` is the contract:
  being under it is what enrolls a thing in the Vault, and "is X covered?" is answered
  by `ls`. The access-log copy moves into it; the frozen working copy moves into it as
  `frozen-capture/`, with a symlink left at the old path ADR-0008 names. The next
  Homelab-only thing is enrolled by being put there — and durable data parked anywhere
  else on Homelab is thereby a *decision* to leave it mortal, not a default.
- **It leaves encrypted, by the house tool.** A nightly `rclone copy` — never `sync`,
  the standing rule — through an `rclone crypt` remote, so names and contents are
  encrypted before any byte leaves the machine. This is what *deals with* the IP
  decision rather than dodging it: the objection is addresses sitting readable in the
  league's record, and the Vault is neither readable nor the league's — a private
  bucket in a **Backblaze B2** account, a different provider from everything else the
  project touches.
- **A hostile Homelab cannot destroy it.** Homelab holds only a B2 application key
  without the delete capability; an overwrite creates a prior version rather than
  replacing bytes, and a lifecycle rule expires prior versions at **90 days**. Current
  versions are kept for ever. The worst a compromised Homelab can do is upload garbage
  and hope nobody looks for 90 days.
- **Success means verified.** The nightly job runs `rclone cryptcheck` after the copy
  and pings its dead-man's switch only when the check passes, so the success ping means
  "the remote provably matches local" — which is also the mechanism that notices the
  garbage-overwrite inside the 90-day window, since a compromised script uploading junk
  on schedule would otherwise ping green every night.
- **Restore must survive Homelab.** The crypt password lives in the private repo and
  the password manager; the B2 master credentials live in the password manager *only*
  and never touch Homelab or its repo checkout — on Homelab they would hand a
  compromise the very delete capability the application key withholds. The crypt
  password in the repo costs nothing against a Homelab compromise, which owns the
  plaintext anyway; it protects the Vault from its storage provider, not from Homelab.

## Considered options

**Mask addresses at the source** (`ip_mask` in the Caddyfile, the `ANALYTICS.md` escape
hatch). Simplest, and rejected: it permanently spends the same-visitor join everywhere,
which is the reason the long copy exists at all.

**Mask only the off-site copy.** Keeps Homelab's copy whole, and rejected for the sharper
flaw: the copy that survives the disaster is the crippled one, so the case the Vault
exists for restores degraded data.

**Ship unencrypted to a private non-league bucket.** Deals *around* the decision — it
answers "not in the league's record" on a technicality while resting the addresses'
privacy entirely on one bucket's ACL.

**restic instead of rclone.** Encryption, snapshots and verification in one tool, and
rejected: a second tool and an opaque repo format in a codebase that is uniformly rclone,
and its prune model wants the delete rights the key deliberately lacks. B2's native
versioning supplies the point-in-time safety snapshots would have added.

**A second DigitalOcean Spaces bucket.** Least new infrastructure, and rejected on the
threat model: Spaces has no object versioning and no key that can write but not delete,
so a hostile Homelab could destroy the Vault — and it couples the copy to the account
the droplet already lives in.

**Accept mortality.** The status quo #114 rejects: the same unacceptable shape ADR-0008
named, where irreplaceable data relies on one machine by default rather than by
decision.

## Consequences

- `RECOVERY.md` gains the missing paragraph: bare machine → repo checkout → password
  manager → decrypt. The Vault is only as real as that paragraph and the secrets it
  depends on; the manual restore drill is documented there, deliberately unscheduled.
- The 90-day prior-version window is load-bearing: it is the time allowed to *notice* a
  compromise before the good bytes expire. Shortening the lifecycle rule, or letting
  the ping drift ahead of the cryptcheck, spends that guarantee silently.
- ADR-0008's bleakest consequence is softened without reopening its decision. The five
  frames' witness is no longer single: the Archive is still not hand-written, the frozen
  copy is still *the* witness, but an encrypted copy of it now exists off-site.
- The word "backup" stays where CONTEXT.md put it: the Dump keeps its exclusive claim,
  and this thing is the Vault. Three sanctioned meanings of "backup" and the word would
  mean nothing again.
- The Vault becomes the project's one keep-forever store — the Dump expires at fourteen
  days, the droplet's log at thirty, and the Vault's current versions deliberately
  never. Revisit only if its size ever becomes a number worth reading.

## Note on one path, added when this was built (2026-09-01)

The Decision above names `~/Projects/wpbl-stats/archive` as the frozen working copy and
says a symlink is left at that path. That was true on 2026-08-17 and is not now: on
2026-08-31 `./archive` was repointed at the bucket's second copy and the frozen tree was
parked at `./archive.local-capture` (#160). So what enrols is `archive.local-capture`, and
the symlink goes back to *that* name — one at `./archive` would clobber a live symlink to
a different thing. Nothing about the decision changes; the tree ADR-0008 calls the witness
is the tree that moves.
