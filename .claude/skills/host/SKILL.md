---
name: host
description: Bring the site online on the tailnet so it can be looked at from a real browser, on this machine or another device. Use when the user says "bring it online", "put it up", "host it", "let me see it", "let me look at it on my phone/laptop", or asks to run or launch the app.
---

# Bring the site online

One command does the whole thing. Do not improvise `docker compose` invocations,
and do not hand-wire `tailscale serve` — `scripts/dev-site.sh` exists because that
sequence was error-prone enough to be worth a script, and it carries guards a
hand-typed command does not (issue #90).

```sh
./scripts/dev-site.sh up
```

It builds, restores the database seed if there is one, starts the stack, waits for
`/health`, wires the tailnet serve, and prints the URL. Takes about 40 seconds from
a cold volume, a few seconds from a warm one.

## Then

1. **Give the user the URL it printed**, on its own line, not buried in a paragraph.
   That URL is the deliverable — they are about to open it on another device.
2. **Say the site is still ingesting** if it is. `up` returns as soon as the site
   answers; ingest keeps running behind it. `./scripts/dev-site.sh status` counts it.
3. **Save the seed** with `./scripts/dev-site.sh save` once ingest has caught up and
   the session's work is done. That is what keeps the *next* stand-up at 40 seconds
   instead of an hour, and it is the step that gets forgotten.

## Taking it down

The site stays up while the user is looking at it. It is not left behind at the end of a
session: `land` stops it like any other running infrastructure, unless the user asks to
keep it.

`./scripts/dev-site.sh down` is how it goes away. It removes the tailnet serve and keeps
the database volume.

## Never

- **`docker compose down -v`** — that destroys the volume and buys back the cold
  ingest the seed exists to avoid. `dev-site.sh down` deliberately cannot do it.
- **`tailscale serve reset`** — the serve config is the machine's, not this project's.
  Homelab's root serve proxies an unrelated homepage; a reset takes it down silently.

## When it fails

`./scripts/dev-site.sh logs` (add `-f` to follow) — pinned to this repo's stack file,
so it is safe to run from any checkout. A site that comes up with an empty schedule
means there is no `./archive` on this machine, which is a fact about the machine, not
a bug.
