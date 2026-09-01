# Handoff: the reconciliation process

> **Superseded 2026-08-31 by ADR-0011 and issue #171. Historical record; do not learn the
> vocabulary from it.** Everything below describes the site as it was when a disagreement
> withheld stat lines and held a game out of season totals. It no longer does: the lines a
> disagreement names publish the league's own figures, nothing is held back, and CONTEXT.md
> no longer carries the **Quarantine** or **Withheld line** entries this document is built
> on — see **Line source** and **Attribution** instead. What is still worth reading here is
> the audit method in §9 and the psql recipes in §8. Its own header has asked for its
> deletion since #79 closed; that is still the right end for it, and this note is the
> cheaper half of it.

Written 2026-08-09, audited against production the same afternoon (§9). A working document
for picking this up with no prior context — delete it once #79 is closed and its contents
have landed in the permanent docs.

Everything below is verified against the running system, not recalled. Where a number
came from a specific check, the check is given so you can redo it rather than trust it.

**If you are here to get the quarantined stats onto player pages, read §4.** Two of the
three games are ours to fix and the change is written out and measured; the third is a
provider defect that no parser change reaches, and the decision it needs is #78's.

> **2026-08-12.** #79 has landed and a fourth game has been and gone since: the
> 2026-08-09 extra-innings game `uqnlzivjhyjg4cj9`, quarantined on the placed-runner
> clause and on an advancement carrying an out, both fixed and both now api-recon
> caveat 28. The counts in §4 and the "three games" framing above are as of 2026-08-09;
> **§6.3 carries the current measurement.** This document is still owed its deletion.
>
> **2026-08-12, later the same day.** #89 overturned this document's central claim. The
> relief stint it calls upstream and unfixable — every row that says "unfixable", "category
> A", or "caveat 24", including the table in §3 — was derivable all along: the plays were
> present under the wrong pitcher's name, because the substitution row announcing Coria
> carried an empty narrative. `qik38y6p8336rqzc` reconciles. See the struck section in §3
> for what replaced the reasoning, and the rewritten caveat 24 for the mechanism.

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
and there is no clock on it — see §5.

✅ **Landed on `impl/79-name-group`** — all three changes below, plus the property test.
The local gate is 42 → 12 as predicted. What follows is kept as the reasoning, not as
outstanding work.

⚠️ **The class fix alone does not clear either game.** Verified 2026-08-09 — see §4.2.
It removes the phantom names but sends the stats nowhere instead of to a phantom, which
still quarantines. It has to be paired with the two instance fixes, not chosen instead of
them. The issue currently reads as either/or; it is both.

---

## 3. Current state (verified 2026-08-09 ~17:55Z)

Three games quarantined. Deadline is when Capture stops watching, after which no provider
correction can reach the game:

| Game | Completed (UTC) | Watch ends | Reasons | Cause |
| --- | --- | --- | --- | --- |
| `qik38y6p8336rqzc` | 2026-08-08 01:56 | 2026-08-20 | 12 | **Upstream, unfixable** — caveat 24 |
| `dmgjo870o24ty4q8` | 2026-08-08 21:18 | 2026-08-20 | 6 | #79, rows 3–4 |
| `8m8qyyfytlcngh7s` | 2026-08-09 01:38 | 2026-08-21 | 2 | #79, row 5 |

Between them they hold back **67 batting lines and 16 pitching lines** from season totals
and both leaderboards. Fixing #79 releases 43 batting and 9 pitching lines (the two lower
rows); the top row stays out for good.

Production is not behind. `IngestedSnapshots` had ingested through
`20260809T173823Z` for all three games at the time of writing, so what `/quarantine`
shows is the newest data the provider has published, not a stale read.

### Has the provider published corrections? Two of three, and neither helps

This is worth checking before any parser work, and the answer today is no. Compare the
live feed against what production holds:

| Game | Provider revised it? | What actually changed | Clears quarantine? |
| --- | --- | --- | --- |
| `qik38y6p8336rqzc` | yes, **+5m46s** (`02:01:58Z`) | `players[0].id` `""` → `vjeeaoxap16nadnw` — caveat 9's self-healing id | **No** |
| `dmgjo870o24ty4q8` | yes, **+4h56m** (`2026-08-09 02:14:34Z`) | pitcher-of-record `win`/`loss` moved between pitchers | **No** |
| `8m8qyyfytlcngh7s` | no — `source_updated_at` still equals `completed_at` | — | — |

Two details worth carrying:

- **The id repair made the discrepancy list longer, not shorter** — 7 entries became 12.
  Before it, Coria had no id, so reconciliation reported one `carries a stat line but no
  id` problem and never compared her line. After it, her six pitching categories each
  compare against zero. The game got *more* accurate and *more* quarantined; do not read
  a growing count as a regression.
- **The `win`/`loss` revision is invisible to us.** `BoxscorePayload` parses `appear`,
  `ip`, `h`, `r`, `er`, `bb`, `so`, `bf`, `hbp`, `hr` — no decision fields. Nothing on the
  site moved, and nothing would have.

~~**The missing relief stint is still missing.**~~ Checked against the live feed on
2026-08-09: Coria appears in **0 of 89 plays**, and the six pitchers the plays do name
still stamp all 11 of her batters faced on Whitmore. The first half of that is right and
the conclusion drawn from it was wrong — see the overturned section below.

### ~~`qik38y6p8336rqzc` will not reconcile, and that is correct~~ — overturned 2026-08-12

> **This section's premise is false and #89 disproved it.** The innings were never absent:
> the substitution row announcing Coria was published with an **empty narrative**, and the
> feed builds `pitcher_name` from those narratives, so the field froze on Whitmore and
> stamped Coria's eleven batters with her. The plays were all there under the wrong name.
> `GameDerivation` now tracks the pitcher of record — `Kelsie Whitmore to cf.` one row
> earlier vacates the mound, and the boxscore's `appear` order names her successor — and
> the game reconciles exactly, to the cell, for all three Firebells pitchers. Caveat 24 is
> rewritten and the curated `/quarantine` note is deleted. Everything below is kept as the
> record of what was believed on 2026-08-09; read it as history, not as fact.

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

## 4. The categories of error, and the fix for each

Every discrepancy across the three games sorts into **two** categories. The split that
matters is not which game or which stat — it is whether the play-by-play *contains* the
information at all.

| | A — the feed never carried it | B — we failed to read what it carried |
| --- | --- | --- |
| Games | `qik38y6p8336rqzc` | `dmgjo870o24ty4q8`, `8m8qyyfytlcngh7s` |
| Discrepancies | 12 | 6 + 2 |
| Registry | caveat 24 | caveat 15, issue #79 |
| Fixable by us | **no** | **yes — verified below** |
| Signature | a boxscore line that appears in no play | a derived name containing a verb |

### 4.1 Category A — the innings are not in the record

Peyton Coria's 2.0 IP over 11 batters faced exist in the official boxscore and in no play.
The parser cannot invent them, and reconciliation refusing to publish a line it cannot
prove is the system working. **There is no parser change to make here**, and a plausible
one would be worse than the quarantine: crediting Coria by subtracting Whitmore's excess
would be fabricating a stat line from an arithmetic guess about which 11 batters were hers.

So the routes out are policy, not parser:

0. **The provider fixes it and we do nothing.** Do not write this one off. As of
   2026-08-09 the game is **+1.7 days** past final and the only benchmark we have —
   `8alsgvzc90ypwphl`, reasoned out in `CaptureOptions.ReconciliationDays` — says
   substantive revisions land up to **+3.37 days**. It is early, not late. The provider has
   already repaired one real defect on this exact game (caveat 9's id, §3), which is weak
   evidence that its data is being touched rather than abandoned. Nobody has to predict
   this: Capture watches to 2026-08-20 and `reconciliation-check.sh` alerts the night the
   window closes on a still-quarantined game. **That alert is when option 0 expires**, and
   until then the honest state of this row is "waiting", not "doomed".
1. **Leave it quarantined.** Costs 24 batting and 7 pitching lines. The status quo and the
   current default, and the correct default while option 0 is still open.
2. **Publish per player instead of per game** — see #80. All 12 discrepancies in this game
   are `pitching`; every batting line reconciles and so do the team R/H totals. Quarantine
   is all-or-nothing per game only because that is how it was built, not because the
   evidence is that coarse. This is the one route that needs no human and no upstream
   change, and it is worth doing on its own merits regardless of what happens here.

   ✅ **Landed on `impl/80-per-player-quarantine`.** A discrepancy now carries its subject,
   and only a subject-less one quarantines a game whole. ⚠️ Deploying it does not release
   this game by itself: the ingest ledger never re-reads a snapshot it has already
   ingested (#72), so the stored lines only change when a *new* snapshot arrives or an
   operator deletes the ledger rows and restarts `web`. ✅ **No longer true since #72
   landed**: every quarantined game is re-derived from its own stored snapshot once per
   process start, so restarting `web` after the deploy is the whole procedure.

   ✅ **Disclosure landed on `impl/81-withheld-disclosure`.** Every surface built from
   derived lines now says what it is short — season lines, game logs, team totals, both
   leaderboards, the home strip — and `/quarantine` explains each game in prose above its
   discrepancies and names the players it leaves short. **This game's note is written**
   (`QuarantineCauses`, from caveat 24), so a reader who lands on
   `/quarantine#qik38y6p8336rqzc` is told the relief stint is missing upstream rather than
   being handed twelve comparison strings. Nothing here changes a number — ADR-0005.
3. **A manual override** (**#78**) — an operator-supplied correction, provenance-stamped
   and shown as such. This is what the about page used to promise and nothing implements.
   ❌ **Declined 2026-08-09.** Options 2 and #81 between them shrank what it would be for:
   after per-player quarantine the only lines still wanting a hand correction are Coria's
   two pitching lines in this one game, and `/quarantine` already explains why they are
   missing. A reviewed, provenance-carrying, separately-disclosed overlay for two lines is
   not proportionate. If the withheld set ever grows enough to be worth one, file it fresh
   against what is actually left; ADR-0005 draws the boundary it sits behind. Read that
   ADR knowing this: where it says *"correction remains #78's"* and that `CONTEXT.md`'s
   **Provenance** entry will need extending *"when #78 lands"*, #78 landed as a reword, so
   both sentences are waiting on an issue nobody has filed rather than on work in flight.
4. **Reword the about page** (**#78**) so it stops promising a mechanism that does not
   exist. ✅ **Landed on `impl/78-reword-promise`** — the page now says most withheld lines
   return by themselves or via a parser fix, and that a line the play-by-play genuinely
   cannot support may stay withheld indefinitely. No mechanism promised, no timeline.

Option 4 was free and happened regardless of 3 — the promise was live on the site. Note
that §5's deadline bites differently here than for category B: no
parser repair is waiting on a snapshot, so what 2026-08-20 actually closes is **option 0**,
not our ability to act. After it, only 1–4 remain.

### 4.2 Category B — the lazy name group (#79), and the fix that actually works

Two clause shapes, both the defect in §2:

| Shape | Clause | Stat lost | Game |
| --- | --- | --- | --- |
| B1 | `Jaida Lee advanced to third, scored on an error by lf, unearned.` | the run | `dmgjo870o24ty4q8` |
| B2 | `Denver Bryant out at third c to 3b, caught stealing.` | the caught stealing | both |

**The important finding, verified 2026-08-09:** the class fix proposed in #79 is
necessary and **not sufficient**. Applied on its own it removes the phantom names — the
`matches no rostered player` problems disappear — but the stat then lands on nobody
instead of on a phantom, and the game still quarantines. On `dmgjo870o24ty4q8` it is
actively worse: losing the run outright breaks the team total too, which the phantom at
least kept intact.

| Parser | `qik38y6p8336rqzc` | `dmgjo870o24ty4q8` | `8m8qyyfytlcngh7s` |
| --- | --- | --- | --- |
| today | 12 | 6 | 2 |
| class fix alone | 12 | **5** (one is new: team totals R) | **1** |
| class fix + B1 + B2 | 12 | **clean** | **clean** |

The reason is structural: the guarded name group stops `ScoredPattern` and
`CaughtStealingPattern` from matching those clauses *at all*, so B1 falls through to the
no-stat advancement branch and B2 falls through to `RunnerOutPattern`, which counts the out
and drops the CS. The guard says where a name ends; it does not say who gets the stat.
Something still has to route it — exactly the job `StoleAndScoredPattern` already does for
the steal shape.

The three changes together, all in `GameDerivation`:

```csharp
// 1. The class fix — a name never spans an action phrase (#79).
private const string Name =
    @"(?<name>(?:(?!\b(?:stole|advanced to|out at|picked off|caught stealing|scored)\b).)+?)";
// …then use it in ScoredPattern, StolePattern, CaughtStealingPattern,
//    RunnerOutPattern and PickedOffPattern in place of (?<name>.+?).

// 2. B2 — the pickoff clause without the "picked off," in the middle.
//    Only "(?:picked off, )?" changes; the guarded Name does the rest.
@"^" + Name + @" (?:(?:was )?caught stealing|out (?:at (?:first|second|third|home) )?attempting to steal|out at (?:first|second|third|home) .+?, (?:picked off, )?caught stealing)\b"

// 3. B1 — the advancement counterpart of StoleAndScoredPattern.
private static readonly Regex AdvancedRunnerPattern =
    new(@"^" + Name + @" advanced to (?:second|third|home)\b", RegexOptions.Compiled);
private static readonly Regex AdvancedAndScoredPattern =
    new(@"^.+? advanced to (?:second|third|home)\b.*, scored\b", RegexOptions.Compiled);
```

…with a branch in `RunnerSegments` placed **before** `ScoredPattern`, mirroring the steal
branch immediately above it:

```csharp
else if (Match(segment, AdvancedRunnerPattern) is { } advanced)
{
    var name = advanced.Groups["name"].Value;
    if (AdvancedAndScoredPattern.IsMatch(segment))
        ScoreRun(name, ResponsiblePitcher(name), unearned: segment.Contains("unearned"), fromRunnerClause: true);
}
```

Measured over the whole local archive (3,663 final snapshots, 7 games) this takes the gate
from **42 failures to 12** — the 30 that clear are every snapshot of the two category-B
games, and the 12 that remain are category A. Nothing else moves; the 3,572-snapshot
`8alsgvzc90ypwphl` stays clean. Still owed on top of this, from #79: the property test
that no derived line ever carries a name containing one of those verbs.

---

## 5. Why there is no urgency

The **Reconciliation watch** was raised from 5 days to 12 on 2026-08-09 (#77, closed). So
all three games are still being watched, the repair can be made any time against snapshots
already in the Archive, and the nightly sweep will alert if one is about to age out.

The evidence for 12: `8alsgvzc90ypwphl` was revised by the provider at **+5.40 days** past
completion, beyond a window that would have closed at 5. Caveats: that particular revision
was cosmetic (a diacritic repair, caveat 7), every *substantive* change to that game landed
by +3.37 days, and the only reason the late arrival was observed at all is a `capture.py`
bug. The reasoning is written up in `CaptureOptions.ReconciliationDays`.

---

## 6. Traps that will cost you an hour each

1. **`./archive` is not the Archive.** It is Homelab's own partial working copy, written
   by the legacy `tools/capture.py`. That script has **no reconciliation watch**: it stops
   30 minutes after `completed_at`. Production's copy routinely has snapshots this one
   lacks. Before concluding "the provider never sent X", check the live feed or the bucket.
   One distortion: `capture.py` treats `"Final - Weather Delay"` as live forever, so
   `8alsgvzc90ypwphl` has thousands of snapshots. That is a bug, not evidence.

   **It stopped growing on 2026-08-14** (#54): the user unit is retired and nothing writes
   here any more. So the trap has a second half now — this copy is not merely partial, it
   is *frozen*, and it ends mid-season. Everything after `oxmfgfm084vlisfi`
   (2026-08-13T23:30Z) exists only in the Archive and its second copy.

2. **CI never deploys Capture.** It builds and publishes the image; deployment is a human
   act (`deploy/capture.sh`, as root, at an hour with no game on). So
   `CaptureOptions.ReconciliationDays` in the working tree is **not** what the droplet is
   doing. Read the running image from `docker ps`, then read the default at *that* commit.
   `RECONCILIATION_DAYS` in `/etc/wpbl/reconciliation.env` must match it — both are 12 now.

3. **The release gate is permanently red locally, and the number is not 12.**
   `ReconciliationTests.EveryArchivedFinalGame_HasNoDisagreementThisSiteIsResponsibleFor`
   scans the local archive,
   and CI is unaffected — it runs fixtures only. As of 2026-08-09 a full run is
   **42 failures out of 3,663** final snapshots before #79 and **12 after it** (measured on
   `impl/79-name-group`), and it sorts exactly by §4:

   | Game | Failing snapshots | Category |
   | --- | --- | --- |
   | `qik38y6p8336rqzc` (`20260808T020354Z`–`20260808T022557Z`) | 12 of 15 | A — provider defect, permanent |
   | `dmgjo870o24ty4q8` | 15 of 15 | B — clears with the #79 fix |
   | `8m8qyyfytlcngh7s` | 15 of 15 | B — clears with the #79 fix |

   An earlier draft of this document said the run should show "12 failures and nothing
   else". That was only ever true of category A; the two category-B games were already in
   the archive and already failing. **The floor is 12 once #79 lands, and 42 until then.**
   Anything outside these three games means you broke something.
   Undecided: whether the gate should carry a known-defect exclusion or gate only the
   newest snapshot per game. §4.1 is the argument that it needs one either way — category
   A never goes green, so the gate cannot be a pass/fail signal without it.

   **Measured again 2026-08-12, after the caveat-28 fix: the floor is 20 of 7,681, and it
   is entirely category A.** 13 on `qik38y6p8336rqzc` (12 + 1, two discrepancy shapes on
   the same game) and **7 new ones on `uqnlzivjhyjg4cj9`** that the caveat-28 fix did not
   create so much as uncover: for the first seven minutes after that game went final the
   feed served Paloma Benach's stat line with `id: ""` — the same transient corruption as
   Coria's, and it healed itself at 02:43. Those seven snapshots were already failing on
   the parser problems in front of them, and clearing those left the provider's defect
   showing. So category A now has two members, and one of them **is green on its own
   newest snapshot** — which is the case for gating on the newest snapshot per game rather
   than on an exclusion list, and the closest thing to a decision this open question has
   had. Until it is decided: 20 is the floor, and anything outside these two games means
   you broke something.

4. **The ingest ledger is cached in memory.** Re-ingesting an object by hand needs a ledger
   delete *and* a web restart. Two supported routes replace that dance (#72): a fix to how
   a boxscore is parsed or reconciled needs only a restart, because startup re-derives every
   quarantined game from the snapshot it is holding; a change that has to see snapshots the
   ledger already covers — a new column, a field the old parser dropped — bumps
   `IngestedSnapshot.CurrentVersion`, and every row below it is read as not-ingested.

5. **Don't share the request's `DbContext` in a layout component.** `QuarantineNotice`
   renders alongside the page component, so both `OnInitializedAsync` calls are in flight
   at once; sharing the scoped context throws intermittently with pool warmth. It uses its
   own scope, and the comment there explains why.

---

## 7. How to work on this quickly

### Reconcile any snapshot without a database

A throwaway console project referencing `WpblStats.Core` is the fastest loop — no
Postgres, no HTTP. It takes seconds per snapshot:

```csharp
var payload = BoxscorePayload.Parse(File.ReadAllText(path));
var report  = Reconciliation.Reconcile(payload);
foreach (var d in report.Discrepancies) Console.WriteLine(d);
```

Point it at `archive/rest/boxscore/<gameId>/*.json`. Remember §6.1 — for a game whose
newest local snapshot predates a provider fix, pull the live one instead:

```sh
curl -s https://stats.womensprobaseballleague.com/v1/games/<gameId>/boxscore
```

### Run the gate

```sh
dotnet test tests/WpblStats.Tests --filter "FullyQualifiedName~ReconciliationTests"
```

Since #89 (2026-08-12) expect **22 local failures, none in CI**: 15 superseded snapshots of
`qik38y6p8336rqzc` — 12 carrying the provider's 22-minute id-less Coria line (caveat 9) and
3 taken before it published her at all — plus 7 of `uqnlzivjhyjg4cj9` carrying the same
id-less shape for Paloma Benach. All are snapshots the newest one has replaced; the last
snapshot of both games reconciles. Before #89 it was 20, and before #79, 42. Fixtures for
the known shapes are checked in — `boxscore-qik38y6p8336rqzc-20260810T132354Z.json`
(the steal-then-scored and out-stretching clauses, and the unnamed relief stint of #89),
`boxscore-dmgjo870o24ty4q8-20260808T214749Z.json`
(advanced-then-scored, and the pickoff clause without `picked off,`) and
`boxscore-8m8qyyfytlcngh7s-20260809T020737Z.json` (the same pickoff clause a night later).
All three reconcile clean, so CI covers the fix on fixtures alone. `boxscore-corrupted-coria-missing-id.json`
is excluded from the gate by its `corrupted-` prefix — the corruption is the provider's,
not ours.

**One fixture is hand-touched, and its name says so.**
`boxscore-ppkwakaltuvio20t-as-the-site-read-it.json` (#147) is that game's last archived
snapshot with one narrative put back to the version the site ingested and still renders:
`… Raine Padgham advanced to third, out at home c to p; …`. The provider settled eight of
the game's plays after it went final (caveat 30), this among them, so the Archive's own last
word is the corrected `out at third lf to 3b to c` and reconciles even against the parser
that quarantined the game — there was no unedited snapshot to check in. Every other byte is
the provider's, and the swap moves no figure: both tellings derive the same hit, the same
out and the same run. It stays inside the archive-wide gate rather than behind the
`corrupted-` prefix because nothing about it is corrupt.

Worth knowing on its own account: **the Archive could not reproduce this defect.** The
payload production ingested is not in the bucket — 77 of the game's 85 rendered plays match
the final snapshot and 8 do not — so a quarantine investigation working from the mirror
alone will find a game that reconciles and no sign of what went wrong. Read the site's own
rendering of the play-by-play (`/games/<id>`) alongside it.

### See production state

```sh
curl -s https://wpblstats.com/quarantine                       # the operator page
ssh -n root@wpbl-stats-1 /opt/wpbl-stats/scripts/reconciliation-check.sh   # the sweep, safe to run by hand
```

The page is rendered from the database, so it is only as fresh as the last ingest. To
prove production is not simply behind — do this before believing any discrepancy list:

```sh
ssh -n root@wpbl-stats-1 'docker exec -i wpbl-postgres-1 psql -U wpbl -d wpbl -c \
  "select \"ProviderId\", \"CompletedAt\", \"BoxscoreUpdatedAt\", \"BoxscoreSnapshotKey\" \
   from \"Games\" where cardinality(\"QuarantineReasons\") > 0 order by \"CompletedAt\";"'
```

`BoxscoreSnapshotKey` is the snapshot the current lines came from; if its timestamp is
recent, production has the provider's latest word. Note the table and column names are
quoted PascalCase — unquoted `games` gets you `relation "games" does not exist`.

### Ask whether the provider has corrected a game

`BoxscoreUpdatedAt` above is the provider's `source_updated_at`, so a value later than
`CompletedAt` means it published a revision. To see *what* it changed, diff the live feed
against a snapshot, ignoring `fetched_at` (which moves on every capture):

```sh
curl -s https://stats.womensprobaseballleague.com/v1/games/<gameId>/boxscore > live.json
python3 -c "import json,sys; a,b=[json.load(open(p))['boxscore'] for p in sys.argv[1:]]; \
  [x.pop('fetched_at',None) for x in (a,b)]; print(a==b)" live.json <snapshot>.json
```

A revision is not the same as a fix — both revisions in §3 were real and neither touched a
quarantine reason. Always re-reconcile the live payload rather than assuming.

---

## 8. What was done on 2026-08-08/09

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

## 9. What was done on 2026-08-09 (afternoon)

No code changed. The quarantine was audited against production and the live feed, and the
findings are folded into §3, §4 and §6.3 above:

- Confirmed all three games against the running database and the live provider feed, not
  the local archive. Production is current — nothing is quarantined for want of an ingest.
- **Answered the corrections question**: two of the three games *have* been revised
  upstream, production has both, and neither revision touches a quarantine reason (§3).
  Caveat 24 re-verified against today's live feed.
- **Sorted every discrepancy into two categories** and established that only one of them
  is ours to fix (§4).
- **Established that #79's class fix alone does not clear either game** (§4.2). The
  complete change is written out there and measured: 42 → 12 gate failures, no
  regressions across 3,663 snapshots.
- Corrected the stale "expect 12 failures" claim in §6.3 — the real baseline is 42.
- Added **caveat 25** for post-final revision of the pitcher of record.
- Walked back an overstatement. An earlier pass through §4.1 listed only the routes that
  need *us* to act, which read as a claim that the provider will never fix
  `qik38y6p8336rqzc`. There is no evidence for that: at +1.7 days it is early by the only
  benchmark we have (+3.37 days), and the provider has already repaired one defect on that
  game. §4.1 now opens with option 0 and says where the answer comes from.
- Opened **#80** for per-player quarantine, which came out of §4.1 — the discrepancies
  partition cleanly, and the game we cannot fix is the one it releases.

### Open issues

- **#79** — the parser fix. *Start here.* Read §4.2 first: the issue as written proposes
  the class fix *or* two instance fixes, and the measurement says it needs all three.
  Clears `dmgjo870o24ty4q8` and `8m8qyyfytlcngh7s`.
- **#80** — quarantine the players a discrepancy names, not the whole game. Clears the
  batting side of `qik38y6p8336rqzc`, which #79 cannot reach. The two do not overlap and
  can land in either order. The design work is the marker, not the filter: publishing per
  player leaves a season pitching line silently short a start unless something says so.
  That marker was grilled out on 2026-08-09 (see the issue comment): #80 keeps
  `WithheldLines` and one call site, **#81** does the rest.
- **#81** — the disclosure layer. Tells a reader when the numbers in front of them are
  short a game, and rewrites `/quarantine` as reader-facing prose over the raw
  discrepancies. Lands **after** #80. Carries the surface-by-surface map of what is and is
  not affected — note that the boxscore page and the standings never are.
- **#82** — `Qualification` measures against team games, and `TeamGames.CountAsync` counts
  games a player's line was withheld from. Her bar rises while her numerator does not.
  Pre-existing and live; parked out of both #80 and #81 because fixing it changes published
  numbers.
- **#78** — the about page promised that a game the league never corrects is corrected by
  hand, with no mechanism behind the sentence. **Settled by rewording** on
  `impl/78-reword-promise`, not by building the mechanism — see §4.1 options 3 and 4 for
  why. §4.1 still notes the 2026-08-20 deadline, which now closes option 0 and nothing
  else.
