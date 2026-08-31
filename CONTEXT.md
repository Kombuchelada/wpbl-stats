# wpbl-stats

A stats reference site for the Women's Pro Baseball League, built from the league's own
feed. This glossary pins the terms the project uses for itself; it is language only, and
carries no implementation detail. Decisions live in [`docs/adr/`](./docs/adr/).

## Language

### The pipeline

**Archive**:
The canonical record of everything the provider ever said — raw responses and websocket
frames, verbatim. It is append-only: nothing in it is rewritten or discarded, and every
earlier state of it remains recoverable. A response byte-identical to the one before it in
the same Series is not a state of its own, so it is not a second thing to record — what the
Archive holds is each distinct thing the provider said and the moment it first said it. It
is the project's irreplaceable asset; everything else is derived from it.
_Avoid_: backup, dump, raw store, `archive/` (the directory is one copy of the Archive, not the Archive)

**Capture**:
Recording the provider's feed into the Archive, byte for byte, before anything parses it.
Capture is unrepeatable: what it misses while it is not listening is gone.
_Avoid_: scrape, poll, fetch, archiver

**Reconciliation watch**:
Capture still listening to a game that is over, because the provider is not finished
telling us about it — TrackMan measurements arrive in a burst days after finality. It is
Capture on a slower footing, and it is bounded: a game is watched for a few days and then
let go.
_Avoid_: backfill (nothing is being fetched again), post-game capture

**Ingest**:
Reading the Archive and deriving the database from it. Ingest is repeatable by definition —
any run can be redone over the same bytes and must reach the same result.
_Avoid_: import, sync, load, ETL

**Reconciliation**:
Proving a game's derived lines against the official boxscore totals for the same game.
The two must agree exactly; anything the derivation could not interpret counts as a
disagreement. It is a proof, not a repair — it never adjusts a number, it only decides
whether the numbers may be published. Note the collision with **Reconciliation watch**
above, which is the provider's word for something else entirely: their late delivery of
TrackMan measurements. One is our check, the other is their burst.
_Avoid_: validation, verification, checksum

**Quarantine**:
What happens to a game whose Reconciliation disagreement names no player — a clause the
derivation could not read, a stat line with no id to key on, a team total that will not
add up. The narrative itself was not understood, so no line in the game is trustworthy:
every one of them is withheld and the game is held out of season totals and leaderboards
until a later Snapshot reconciles. It is the game-scoped case, not the only one — a
disagreement that names a player costs only her line (see **Withheld line**) and the rest
of the game publishes. A quarantined game is not hidden: its boxscore still serves the
provider's official numbers, and the disagreement is listed for anyone to read. It is a
statement about our confidence, not about the game: the site would rather say nothing
than say something wrong.
_Avoid_: rejected, invalid, failed, excluded (a game is quarantined; its lines are
withheld)

**Withheld line**:
A derived stat line Reconciliation could not prove, so it is not published. The atom is one
player's batting or pitching in one game — a player's batting may be published while her
pitching is withheld. A withheld line is not absent data: the official line for it exists
and the game's boxscore still serves it. What is withheld is our own reconstruction, and
the site says so wherever a total is short because of one.
_Avoid_: dropped, suppressed, hidden, missing

**Reattribution**:
A plate appearance the official box score credits to a different player than the
play-by-play named, moved to the player the box score names. It happens where the feed goes
on naming a batter who was substituted out of her spot (caveat 47), and only where a team's
disagreement is exactly a swap between two players a substitution row of the same game links
— any residue and the game is quarantined instead. Nothing about the play changes and no
figure is invented: what the box score supplies is the name on events that are still every
one of them derived from the narrative. It is the one place the site's stat lines do not
follow the play-by-play, so the game's own page says so (ADR-0010). Not a **Correction**,
which supplies a value we could not derive and is still #78's.
_Avoid_: correction, fix, override (the box score decides a name, not a number)

**Superseded entry**:
A schedule entry the provider abandoned and replaced. Shortly before first pitch it stops
updating the entry a fixture was scheduled under, mints a new game id for the game that is
actually played, and never touches the original again — so it reads `Not Started` for ever.
The site works out which of the two is the game, marks the other as superseded, and stops
rendering it; the row itself stays, because it is a real thing the provider said and the
derived state is a reading of the Archive rather than an edit of it. Before the fork the
abandoned entry *is* the game, and is rendered as one: there is nothing else to be. Note
that this is not a **ghost**, which is the provider's other habit of serving an entry with
its team fields blanked — the two coincide on one entry of the inaugural season and are
otherwise unrelated.
_Avoid_: ghost, duplicate, phantom (that is a name the parser invented), deleted

**Phantom name**:
A player the derivation invented by reading a narrative clause wrong — "Jaida Lee advanced
to third," credited with a run. It happens when a name group spans the **action phrase**
in front of it: one of the verbs a real name never contains (`stole`, `advanced to`,
`out at`, `picked off`, `caught stealing`, `scored`). The parser now forbids that
structurally, and the phrase is worth keeping because the failure is usually quiet — the
phantom absorbs the stat, so the real player is short one and the resulting disagreement
names a stat rather than the clause that caused it. A phantom read out of a *substitution*
clause is the loud exception: nobody may take the mound who is on no roster, so she is
refused there and named outright (#147).
_Avoid_: bad name, bogus player, parse error

**Roster move**:
A play that announces who is taking a position — `Jacqui Reynolds to p for Rakyung Kim.`,
`Katherine Murphy to lf.` It carries no stats and is the only record of a pitching change,
which is why the parser reads it at all. It is always a play's *whole* narrative and never
a trailing clause of a batter's play; that is not a stylistic observation but the only
thing that tells it apart from a fielding credit, whose last token comes from the same
vocabulary of positions (`… out at home c to p`). Read off a clause instead, one becomes a
**phantom name** taking the mound.
_Avoid_: substitution (that is one kind of it — a pitching change), lineup move, roster
change

### The site

**Reference page**:
A page whose subject is a category — the overview, a leaderboard. A reader can arrive at
one not knowing what the category contains, so a reference page opens with a line of
orientation.
_Avoid_: listing page, index page

**Entity page**:
A page whose subject is one named thing — a team, a player, a game. The name is the
heading and the data is the description, so an entity page carries no orientation copy.
_Avoid_: detail page, profile page

**Stat family**:
One of the two halves every *derived* stat on the site belongs to — batting or pitching.
The axis is permanent: two leaderboards, two kinds of derived line, two family hues, and
the atom a **Withheld line** is measured in. It is not a shelf for every kind of statistic:
a **Fielding line** is a third kind of stat and deliberately not a third family, because
every one of those five things is a consequence of deriving a number, and fielding is
taken. A page may therefore show three sections while the axis still has two ends.
_Avoid_: category, side

**Fielding line**:
One player's fielding in one game, as the official box score reports it — putouts,
assists, errors, and the four the provider sends only when they happen. It is **taken, not
derived**: the play narratives name a fielder loosely and often not at all, so a putout
cannot be rebuilt from them, which makes it the second thing on the site that is taken
rather than rebuilt (see **Standings**). Everything else about it follows from that.
There is nothing for **Reconciliation** to prove, so no fielding line is ever a **Withheld
line**; a **Quarantine** does not reach it, because what quarantine doubts is our own
reconstruction and this is not one; and it is not a **Stat family**, so it has no
leaderboard and no **Family hue**.
_Avoid_: defence, defensive stats, third family, derived fielding

**Qualified player**:
A player with enough playing time to be ranked on a rate-stat leaderboard — 3.1 plate
appearances or 1 inning per game she is **measured against**. That count is her team's
completed games less the games the site withheld her line of that family from, so two
players on one team can face different bars. Deliberate: a game she sat out is hers and
still counts, a game we could not prove is ours and does not. See **Withheld line**.
_Avoid_: eligible, ranked, active

**Standings**:
The league's own published table, ingested from the feed and shown in the order the
provider ranks it — not a table this site computes from the games it holds. It is the one
place on the site where a number is taken rather than rebuilt, which is why it is absent
until a standings snapshot has been captured: an invented ordering is worse than no table.
Where two teams are level the provider says so (`tied`) and repeats the rank; the league
has published no tiebreaker to settle them, and neither does this site.
_Avoid_: league table, records

**Settled**:
Of a game, that its result can no longer change; of anything derived from games — a player's
season line, a leaderboard — that every game it draws on is settled. It is a claim about the
league's business being finished, not about the site having finished reading: a game the site
has not yet ingested is still settled if it is over. The whole of a completed season is
settled; a season in progress settles one game at a time, and a leaderboard not at all. Note
that settling is **revocable** — a suspended game can be finished on a later date, and a
fixture can turn out to have been two games — so nothing may treat it as permanent.
_Avoid_: final (that is the provider's status string for one game, not this), closed, archived, historic

**Freshness**:
How long a page may be reused, which the page itself declares — the minimum over everything
it draws on, so a box score follows its own game and a leaderboard follows the whole league.
It is stated as a tier rather than a number of seconds, because what a tier is worth is a
tuning decision and what tier a page is on is a fact about the league (ADR-0007). The
browser's share of it never scales with the tier: settling is revocable, and that cache
cannot be reached to correct it.
_Avoid_: TTL (that is one tier's value, not the thing), cache lifetime, staleness

**Family hue**:
The colour that codes one stat family wherever that family appears. A family hue exists
to orient, not decorate — it never paints the data itself, which stays neutral.
_Avoid_: team colour, accent (that is the interactive one)

### The audience

**Page view**:
One reader loading one page, including a navigation within the site that patches the page
rather than replacing the document. It is counted in the reader's browser and never at the
origin: a page served from the edge is a page view the origin has no way to know happened.
_Avoid_: hit, visit, request

**Origin request**:
One request that reached the site's own machine. Since the edge began holding pages it is a
cache miss, a health probe, or something uncacheable — a measure of what the origin did, and
not of what was read. A quiet week and a well-cached week are the same number here.
_Avoid_: page view, traffic, load

**Readership**:
What was read, by whom, over how long — the question, not a quantity. No single record
answers it: the origin sees only what the edge did not hold, and the edge forgets in eight
days. Naming it separately is what stops whichever number is nearest to hand from being
quietly promoted into the answer.
_Avoid_: traffic, audience, analytics (that is the machinery, not the question)

### Adjacent terms

**Capture-first**:
The rule that no byte is parsed before it is written to the Archive. It is what makes
Capture and Ingest different kinds of thing rather than two halves of one job.

**Snapshot**:
One captured response, addressed in the Archive by a key that carries the moment it was
captured. Later snapshots of the same subject supersede earlier ones.
_Avoid_: payload, record, sample

**Series**:
The succession of Snapshots of one subject — the games index, one game's boxscore, one
season's standings, one game's tracking list — filed together in the Archive and ordered
oldest to newest. It is what makes "the snapshot before this one" a question with an
answer, and so what a repeat is judged against.
_Avoid_: stream, history, feed

**Frame**:
One message received on the provider's live websocket. Frames are the part of the Archive
with no second chance — some kinds exist nowhere else, ever.
_Avoid_: event, message, tick

**Working copy**:
A machine's local copy of some or all of the Archive. Capture writes into one because a
disk is always there and a network is not; nothing about a working copy is canonical, and
losing one costs only whatever had not yet reached the Archive.
_Avoid_: local archive, cache, staging area

**Second copy**:
The Archive as held on a machine that only ever reads it — today Homelab, which pulls it
down nightly and never writes back. It exists to survive the loss of the account holding
the Archive itself, so what makes it a second copy is not the bytes but the separation:
different place, different credentials, and no way for anything upstream to order it to
change.
_Avoid_: backup, replica, off-site copy

**Dump**:
A nightly snapshot of the *database*, written to the bucket under `backups/` and deleted
after fourteen days. It is the one thing here that may be called a backup, and it backs up
nothing irreplaceable: every row in it was derived from the Archive and could be derived
again. What it buys is time — minutes to restore instead of hours to replay — which is why
a fortnight of them is enough and why losing them all is an inconvenience rather than an
incident.
_Avoid_: backup (for anything to do with the Archive), snapshot (that is one captured
response)

**Homelab-only**:
Of data, that its only durable home is Homelab — the site's traffic history once the
origin rolls it off, the frozen working copy that witnesses the Archive's one recorded
gap. The category is a place rather than a list: one directory on Homelab is the
contract, and whether a thing is covered by the Vault is answered by looking in it.
The corollary is deliberate — durable data kept anywhere else on Homelab has been
*decided* mortal, not left mortal by default.
_Avoid_: local-only, stranded, unbacked-up

**Vault**:
The copy of everything Homelab-only that survives Homelab: encrypted before any byte
leaves the machine, held somewhere Homelab can add to but never destroy, and readable
only with a key that does not live on Homelab. It is the third kind of copy and shares
a name with neither — the Second copy is the Archive's and this is not the Archive,
and the Dump keeps its exclusive claim to "backup". What the Vault holds is exactly
what the Archive must never hold, which is why it is encrypted rather than public.
_Avoid_: backup (that is the Dump), second copy (that is the Archive's), off-site
archive

**Sync**:
Copying a working copy's objects into the Archive, key for key. Sync moves bytes and
changes none of them — it is not Ingest, which derives something new, and it is never the
word for that.
_Avoid_: upload, backup, push (for the Archive→Homelab direction, say _pull_)

**Provenance**:
The Archive key of the Snapshot a derived row came from — the answer to "which captured
response produced this number". It is usually recorded per game, because one Snapshot
rewrites a game's rows wholesale, and it names the Snapshot whose values the row is
actually holding, never a superseded one that changed nothing. Where a Snapshot does
*not* rewrite the rows wholesale the key belongs on the row instead: tracking activities
accumulate across Snapshots, because the provider serves only a window of the newest
ones, so each row outlives the game's key and carries its own. Bio fields that are not
game-scoped (a player's uniform, a team's name) have none yet (#64) — and neither does
anything from the league's own records, which are a second provider whose collections
decorate a player, a team, a venue or a game rather than rewriting a game's rows. A
league game record is the near miss: it is game-scoped, but what it writes are facts
*about* the fixture — when it starts, where it is played, where to buy a ticket — that no
boxscore snapshot has ever held, so stamping it with a game's key would claim a
provenance it does not have (#76). Provenance says where a number came from, never what
the number is, so a column carrying it is marked `[Provenance]` and excluded from the data
version's change check: capture stamps a fresh key every poll, and counting that as a
change advanced the version — and flushed every cached page — once a minute whether or not
the league was playing (#94, ADR-0007).
_Avoid_: source, lineage, audit trail
