# Handoff: the reconciliation process

Written 2026-08-09. A working document for picking this up with no prior context —
delete it once #79 is closed and its contents have landed in the permanent docs.

Everything below is verified against the running system, not recalled. Where a number
came from a specific check, the check is given so you can redo it rather than trust it.

---

## 1. What the reconciliation process is

Read `CONTEXT.md` first — the glossary is short and the words are load-bearing. The two
entries added on 2026-08-09, **Reconciliation** and **Quarantine**, are what this document
is about.

The pipeline, in one line each:

- **Capture** records the provider's feed into the **Archive**, byte for byte, before
  anything parses it. Frames (websocket) have no second chance.
- **Ingest** reads the Archive and derives the database. Repeatable by definition.
- **Derivation** (`GameDerivation`) rebuilds complete batting and pitching lines from the
  play-by-play, because the official boxscore omits every zero-valued key and so is not a
  complete record (api-recon caveat 8). **The parser is the source of every aggregate on
  the site.**
- **Reconciliation** (`Reconciliation.Reconcile`) proves those derived lines against the
  official boxscore totals. They must agree exactly.
- **Quarantine** is what a disagreement causes: derived lines are dropped, the game is
  excluded from season totals and leaderboards, and the discrepancies are listed at
  `/quarantine`. The game's own boxscore page still serves the provider's official
  numbers.

⚠️ **Name collision.** "Reconciliation watch" in `CONTEXT.md` is *the provider's* late
delivery of TrackMan data — Capture still listening days after a game is final. It is
**not** the reconciliation above. Two different things, one word. Read carefully.

### Key source files

| File | What it holds |
| --- | --- |
| `src/WpblStats.Core/Derived/GameDerivation.cs` | The narrative grammar. **This is where #79 lives.** |
| `src/WpblStats.Core/Derived/Reconciliation.cs` | Derived-vs-official comparison |
| `src/WpblStats.Core/Presto/BoxscorePayload.cs` | Wire parsing; `ToTeam` holds the id-less-player rule |
| `src/WpblStats.Data/BoxscoreIngestor.cs` | `DeriveAndReconcileAsync` — sets/clears `QuarantineReasons`, logs transitions |
| `src/WpblStats.Web/Components/Pages/Quarantine.razor` | The operator page |
| `src/WpblStats.Web/Components/QuarantineNotice.razor` | The footer count on every page |
| `scripts/reconciliation-check.sh` | Nightly sweep on the droplet |
| `docs/api-recon.md` § "Data quality caveats" | The living registry. **Caveats 8, 9, 15, 20, 24 are the relevant ones.** |

---

## 2. The open investigation: #79

**This is the main thread to pull.** Three games in three days have quarantined on one
root cause, and it has been patched twice instance-by-instance instead of once as a class.

Every runner pattern in `GameDerivation` opens with a lazy `(?<name>.+?)`. When a single
narrative clause carries **two** events separated by a comma, that group spans the first
event to reach the second, and the stat lands on a player who does not exist:

| Clause | Stat credited to | Status |
| --- | --- | --- |
| `Rakyung Kim out at second p to 1b, picked off, caught stealing.` | `Rakyung Kim out at second p to 1b, picked off,` | fixed, `a40f897` |
| `Jua Park stole third, scored on an error by c, unearned.` | `Jua Park stole third,` | fixed, `ea933ee` |
| `Jaida Lee advanced to third, scored on an error by lf, unearned.` | `Jaida Lee advanced to third,` | **live** |
| `Denver Bryant out at third c to 3b, caught stealing.` | `Denver Bryant out at third c to 3b,` | **live** |
| `Samaria Benitez out at second c to 2b, caught stealing.` | `Samaria Benitez out at second c to 2b,` | **live** |

The failure is quiet in the worst way: the phantom absorbs the stat, so the real player is
short one, and the reconciliation discrepancy names *a stat* rather than the clause that
caused it. Rows 3–5 are why two games quarantined overnight on 2026-08-08.

The issue argues for the class fix — a shared name group that cannot span an action
phrase — plus a property test asserting no derived line ever carries a name containing one
of those verbs, across every archived final game. See #79 for the proposed regex and the
counter-argument (caveat 15 says extend the grammar *deliberately*; the case for the class
fix is that "a name is not an action" is an invariant the parser already assumes silently).

**Rows 3–5 are unfixed on purpose.** It was late, it is new work beyond what was asked,
and there is no clock on it — see §4.

---

## 3. Current state (verified 2026-08-09 ~04:40Z)

Three games quarantined. Deadline is when Capture stops watching, after which no provider
correction can reach the game:

| Game | Completed (UTC) | Watch ends | Reasons | Cause |
| --- | --- | --- | --- | --- |
| `qik38y6p8336rqzc` | 2026-08-08 01:56 | 2026-08-20 | 12 | **Upstream, unfixable** — caveat 24 |
| `dmgjo870o24ty4q8` | 2026-08-08 21:18 | 2026-08-20 | 6 | #79, rows 3–4 |
| `8m8qyyfytlcngh7s` | 2026-08-09 01:38 | 2026-08-21 | 2 | #79, row 5 |

### `qik38y6p8336rqzc` will not reconcile, and that is correct

This is the game that started the whole investigation (reported as "Kelsie Whitmore got a
hit but I don't see it on her player page"). It had **three independent causes**; two were
ours and are fixed. The third is not fixable:

> Peyton Coria's official line is 2.0 IP over 11 batters faced. She appears in **zero
> plays** — not as `pitcher_name`, not in any narrative, and no substitution records the
> change to her. All 11 of those batters are stamped with Kelsie Whitmore, whose official
> line is 3.0 IP over 19.

The innings are simply absent from the only complete record the feed has. No parser change
reaches them. Recorded as **api-recon caveat 24**. Reconciliation is doing its job; the gap
is upstream.

Its 12 remaining discrepancies are all Coria/Whitmore pitching. Do not try to "fix" them.

---

## 4. Why there is no urgency

The **Reconciliation watch** was raised from 5 days to 12 on 2026-08-09 (#77, closed). So
all three games are still being watched, the repair can be made any time against snapshots
already in the Archive, and the nightly sweep will alert if one is about to age out.

The evidence for 12: `8alsgvzc90ypwphl` was revised by the provider at **+5.40 days** past
completion, beyond a window that would have closed at 5. Caveats: that particular revision
was cosmetic (a diacritic repair, caveat 7), every *substantive* change to that game landed
by +3.37 days, and the only reason the late arrival was observed at all is a `capture.py`
bug. The reasoning is written up in `CaptureOptions.ReconciliationDays`.

---

## 5. Traps that will cost you an hour each

1. **`./archive` is not the Archive.** It is Homelab's own partial working copy, written
   by the legacy `tools/capture.py` (a *user* systemd unit — `systemctl --user status
   wpbl-capture`). That script has **no reconciliation watch**: it stops 30 minutes after
   `completed_at`. Production's copy routinely has snapshots this one lacks. Before
   concluding "the provider never sent X", check the live feed or the bucket.
   One distortion: `capture.py` treats `"Final - Weather Delay"` as live forever, so
   `8alsgvzc90ypwphl` has thousands of snapshots. That is a bug, not evidence.

2. **CI never deploys Capture.** It builds and publishes the image; deployment is a human
   act (`deploy/capture.sh`, as root, at an hour with no game on). So
   `CaptureOptions.ReconciliationDays` in the working tree is **not** what the droplet is
   doing. Read the running image from `docker ps`, then read the default at *that* commit.
   `RECONCILIATION_DAYS` in `/etc/wpbl/reconciliation.env` must match it — both are 12 now.

3. **The release gate is permanently red locally, by 12 cases.** `ReconciliationTests
   .EveryArchivedFinalGame_ReconcilesCleanly` scans the local archive, and 12 snapshots of
   `qik38y6p8336rqzc` (`20260808T020354Z`–`20260808T022557Z`) carry the real provider
   defect. CI is unaffected — it runs fixtures only. **A full run should show 12 failures
   and nothing else.** More than 12, or a different game, means you broke something.
   Undecided: whether the gate should carry a known-defect exclusion or gate only the
   newest snapshot per game.

4. **The ingest ledger is cached in memory.** Re-ingesting an object needs a ledger delete
   *and* a web restart.

5. **Don't share the request's `DbContext` in a layout component.** `QuarantineNotice`
   renders alongside the page component, so both `OnInitializedAsync` calls are in flight
   at once; sharing the scoped context throws intermittently with pool warmth. It uses its
   own scope, and the comment there explains why.

---

## 6. How to work on this quickly

### Reconcile any snapshot without a database

A throwaway console project referencing `WpblStats.Core` is the fastest loop — no
Postgres, no HTTP. It takes seconds per snapshot:

```csharp
var payload = BoxscorePayload.Parse(File.ReadAllText(path));
var report  = Reconciliation.Reconcile(payload);
foreach (var d in report.Discrepancies) Console.WriteLine(d);
```

Point it at `archive/rest/boxscore/<gameId>/*.json`. Remember §5.1 — for a game whose
newest local snapshot predates a provider fix, pull the live one instead:

```sh
curl -s https://stats.womensprobaseballleague.com/v1/games/<gameId>/boxscore
```

### Run the gate

```sh
dotnet test tests/WpblStats.Tests --filter "FullyQualifiedName~ReconciliationTests"
```

Expect 12 failures (§5.3). Fixtures for the two known shapes are checked in:
`boxscore-qik38y6p8336rqzc-20260808T015753Z.json` (clean, covers both fixed clauses) and
`boxscore-corrupted-coria-missing-id.json` (excluded from the gate by its `corrupted-`
prefix — the corruption is the provider's, not ours).

### See production state

```sh
curl -s https://wpblstats.com/quarantine                       # the operator page
ssh -n root@wpbl-stats-1 /opt/wpbl-stats/scripts/reconciliation-check.sh   # the sweep, safe to run by hand
```

---

## 7. What was done on 2026-08-08/09

Commits `ea933ee`, `34ede7a`, `5b60661`, `31d584a` — all pushed, CI green, deployed.

- Two parser fixes (steal-then-scored; batter thrown out stretching his own hit) and the
  id-less-player-with-stats defect, which used to make `BoxscorePayload.Parse` **throw** —
  blocking ingest of every later snapshot of that game and taking the release gate offline
  at discovery. Now carried through as a reconciliation problem instead.
- Caveats 9 and 15 extended; **caveat 24** added for the missing relief stint.
- Footer notice on every page with the live quarantine count, linking to `/quarantine`.
- Transition-only quarantine logging (it used to re-log hourly for the whole window and
  never logged a lift).
- Reconciliation watch 5 → 12 days, deployed to Capture.
- A fourth dead-man's switch, **wpbl reconciliation** — nightly sweep at 05:00Z on the
  droplet, alerting on a *finding* as well as on silence. `deploy/MONITORING.md` explains
  why it is the one watcher that earns that exception.

### Open issues

- **#79** — the parser class fix. *Start here.*
- **#78** — the about page now promises that a game the league never corrects is corrected
  by hand. There is no mechanism behind that sentence yet. Either back it or reword it;
  this repo has form on not over-promising there (`0883e6b`).
