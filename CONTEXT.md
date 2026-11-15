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
disagreement. It is a proof, not a repair — it never adjusts a number, and since ADR-0011
it does not decide whether a number reaches a reader either: what it decides is a line's
**Line source**, and what it reports is an **Attribution**. Note the collision with
**Reconciliation watch** above, which is the provider's word for something else entirely:
their late delivery of TrackMan measurements. One is our check, the other is their burst.
_Avoid_: validation, verification, checksum

**Line source**:
Which of the two records in a game's boxscore **Snapshot** a published stat line's figures
came from: this site's derivation off the play-by-play, where **Reconciliation** proved it
against the official totals, or the league's own line beside it, where it could not
(ADR-0011). The atom is one player's batting or pitching in one game, so the same player
can publish a derived batting line and the league's pitching line out of one game, and
every line has one — which is what makes this the entry that replaced the two the glossary
carried for a line that published nothing. It is a fact about where a figure came from and
not about how good it is: the league's figure is the number the league itself publishes,
and the site's claim about it is made once per page rather than once per figure. It is not
**Provenance**, which is the other axis — provenance names the captured response, and this
names which of the two records inside it won. A **Fielding line** has no line source:
fielding is taken and never derived, so there was only ever one record for it.
_Avoid_: fallback, unproved, withheld or quarantined (the states this replaced), official
(both records reach a reader — say _the league's_), provenance

**Attribution**:
Whose reading a disagreement is laid at: this site's, the feed's, or nobody's. It is
decided from the shape of the discrepancy, so roughly half of real disagreements are
attributed to nobody — a bare `derived 9, boxscore 6` says only that the two differ. What
publishes does not depend on it (see **Line source**); what depends on it is who is told
and what is stopped. This site's own reading blocks a release and opens an investigation;
nobody's is reported by the nightly sweep and blocks nothing; the feed's is explained to a
reader and is nobody's to fix (ADR-0011). Note the near-collision with **Reattribution**
below: this is whose reading a disagreement is laid at, that is whose plate appearance a
play was. Note too that the code, the `/quarantine` URL and the healthchecks switch still
say *quarantine* — that word now names the machinery around a disagreement and no state a
game can be in, because no game is held out of anything.
_Avoid_: fault, blame, quarantine (that is the machinery's name, not a state), severity

**Reattribution**:
A plate appearance the official box score credits to a different player than the
play-by-play named, moved to the player the box score names. It happens where the feed goes
on naming a batter who was substituted out of her spot (caveat 47), and only where a team's
disagreement is exactly a swap between two players a substitution row of the same game links
— any residue and the game's lines publish from the league instead. Nothing about the play
changes and no figure is invented: what the box score supplies is the name on events that
are still every one of them derived from the narrative. It is the one place the site's stat
lines do not follow the play-by-play, so the game's own page says so (ADR-0010). It is not
a correction, which would be a figure supplied by hand that neither record holds: nothing
does that, and #78 was closed by rewording the promise rather than by building it.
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

**Player id alias**:
One of the extra player ids the provider mints for a woman — a new one when she changes
team, and another for the postseason — linked by hand to her record in the league's
player directory, which names only one of her ids (`stats_player_id`) or, for a few
signed players, none. The alias names the record by that id, or by its slug when there is
none, and the directory ingest gives every id of hers the record's name and biography.
A record that names an id itself beats an alias for that id within one directory page;
across pages only the audit catches it, by flagging the alias as redundant.
It is the site's only answer to "which ids are the same woman", and it is curated, never
inferred: the audit (`scripts/player-id-audit.sh`) suggests candidates by name, and a
person adds them. The feed still knows two players, and the site keeps both rows — every
per-game line stays under the id it was recorded with — but since #227 she has one
**canonical page** and one season line per phase.
_Avoid_: duplicate player, merge (say canonical page), name match

**Canonical page**:
The one player page a woman the feed knows by several **player id aliases** is shown
under, and the player her season lines are keyed to (`Player.CanonicalProviderId`). It is
the id her league record names, when the site holds a player under it; otherwise the id of
hers that played first, which for the four signed women whose record names none is her
regular-season id. Every link to her goes there, whichever id the line in hand was
recorded under; each of her other ids' URLs redirects there (301), and only it is in the
sitemap and the player index. Her season line per phase sums the games of all her ids under the
club of her latest game. A per-game line, a reconciliation and an attribution are still
about the id the feed used: canonical is a fact about who she is, not about what the
feed said.
_Avoid_: primary id, main player, merged player

**Team id alias**:
The extra team id the provider gives a club for the postseason, which it files under a
season of its own, linked by hand to the `stats_team_id` the club's league record names —
the regular season's, and the club's canonical team id (`Team.CanonicalProviderId`). The
league's crest, colours and post id reach the alias's rows through it. Curated in
`team-id-aliases.json` and audited beside the player ids by `scripts/player-id-audit.sh`,
never inferred from a name. The feed still knows two teams, and the site keeps both rows,
one per season. Every link to the club goes to its canonical team id's page, which holds the
club's whole year under both ids, one section per **phase**; the alias's URL
redirects there (301), and only the canonical page is in the sitemap.
_Avoid_: duplicate team, playoff team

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
the atom a **Line source** is decided for. It is not a shelf for every kind of statistic:
a **Fielding line** is a third kind of stat and deliberately not a third family, because
every one of those five things is a consequence of deriving a number, and fielding is
taken. A page may therefore show three sections while the axis still has two ends. Two
ends is a claim about this axis and not about how many axes there are: a **Phase** is
another one and it crosses this one, so a player's postseason batting is the same family
as her season batting and the page shows both.
_Avoid_: category, side

**Fielding line**:
One player's fielding in one game, as the official box score reports it — putouts,
assists, errors, and the four the provider sends only when they happen. It is **taken, not
derived**: the play narratives name a fielder loosely and often not at all, so a putout
cannot be rebuilt from them, which makes it the second thing on the site that is taken
rather than rebuilt (see **Standings**). Everything else about it follows from that.
There is nothing for **Reconciliation** to prove, so a fielding line has no **Line
source** — there is one record for it and it is the league's, in every game, which is why
that is said once on `/about` rather than counted into any page's notice. It is not a
**Stat family** either, so it has no leaderboard and no **Family hue**.
_Avoid_: defence, defensive stats, third family, derived fielding

**Phase**:
Which part of a season a game belongs to — the regular season, the postseason, or an
exhibition. Every game is in exactly one and no published total spans two, so a player's
postseason is a line beside her season rather than inside it. It is the site's own reading
of what two providers said and not a field either of them sends, the same relation a
**Superseded entry** has to the Archive — and it has to be, because neither of them says
it: the feed has called all fifty-nine of its games regular, and the league tags its own
records in a collection with no usable join to a game. So the provider's flags decide it
wherever they are set, and the game's date against the end of the regular season decides it
where they are not (ADR-0012). It is not the *round* — which series a postseason game
belongs to is a second axis, still empty, kept apart so that no total has to remember to
sum two of it.
_Avoid_: game type (that is the provider's field, and one of the inputs), season type,
postseason flag, split

**Qualified player**:
A player with enough playing time to be ranked on a rate-stat leaderboard — 3.1 plate
appearances or 1 inning for every *regular-season* game her team has completed. A game she
sat out counts against her: the bar measures opportunity, and she had it. Postseason games
are not counted, because the boards rank the regular season and a denominator that kept
growing after it ended would drop a player off in October without her batting, and would
ask more of a club that survived than of one eliminated in the semi-finals (ADR-0012). So
the bar rises through the summer and stops on the last day of the regular season. It
counted differently until ADR-0011, when a game the site could not prove came off her
denominator because it had taken her numerator with it; every game now publishes a line of
one **Line source** or the other, so one team's players face one bar again.
_Avoid_: eligible, ranked, active

**Standings**:
The league's own published table, ingested from the feed and shown in the order the
provider ranks it — not a table this site computes from the games it holds. It is the one
place on the site where a number is taken rather than rebuilt, which is why it is absent
until a standings snapshot has been captured: an invented ordering is worse than no table.
Where two teams are level the provider says so (`tied`) and repeats the rank; the league
has published no tiebreaker to settle them, and neither does this site. There is one
table and it is the regular season's — the endpoint refuses a postseason scope outright,
and the table it serves for the season the provider files the postseason under is not
shown — so once every regular-season game is **Settled** this one stops moving and the page
names it as the final regular-season table rather than leaving a stopped table reading
as a live one (ADR-0012). A series record would be the same kind of number as a rank in
it, which is why the site renders none.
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

There is a second axis, and it is deliberately not this one. A boxscore Snapshot holds two
records of the same stat line — the play-by-play the site derives from and the league's own
box score — so "which captured response produced this number" and "which of the two records
inside it" are different questions with different answers. The second is a **Line source**,
it is stored per row rather than per game, and it is disclosed to a reader while provenance
is not. Neither axis has room for a figure a person supplied: nothing on this site is one,
and #78 was closed by rewording the promise of one rather than by building it.
_Avoid_: source (that is a **Line source**, the other axis), lineage, audit trail
