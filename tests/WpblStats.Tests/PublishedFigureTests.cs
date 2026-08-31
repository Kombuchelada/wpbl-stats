using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The readers of <c>PublishedBattingLine</c> and <c>PublishedPitchingLine</c> (ADR-0011,
/// issue #167). <c>PublishedLineTests</c> proves which record won; this proves that what
/// won is what a season total, a game log, a team table and a leaderboard are built from.
/// <para>
/// The property every test here circles is the one the ADR bought: a game the site could
/// not prove no longer removes anybody from anything. Before this it contributed to
/// fielding and to nothing else, because fielding was the one aggregate summed from the
/// league's own rows; now every aggregate is summed from a table that holds the league's
/// rows where the derivation could not be proved, and fielding's exception has become the
/// rule.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PublishedFigureTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosFinal = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // The same final with a team total tampered — Boston's hits 2 → 3. No line in
    // particular disagrees, so the disagreement names the game and every line in it
    // publishes the league's figures. Before ADR-0011 this game published nothing.
    private const string TeamHits = "boxscore-corrupted-team-hits.json";

    // The same SF@BOS final replayed a week later under a synthetic game id, with one
    // official stat tampered: Whitmore's pitching SO 1 -> 2. So the rematch holds exactly
    // one disagreement, it names her, and it is about her pitching — the per-line fallback
    // in its narrowest form.
    private const string RematchSnapshot = "games-index-rematch.json";
    private const string RematchBoxscore = "boxscore-corrupted-whitmore-rematch.json";
    private const string RematchGameId = "x2026rematchx0001";

    // 2026-08-22 SF @ BOS: the game whose feed goes on naming Ela Day-Bedard after Liz
    // Gilder replaced her, so the official line decides one at-bat and one strikeout. Its
    // index snapshot holds that game alone.
    private const string SubstitutedBatterSnapshot = "games-index-substituted-batter.json";
    private const string SubstitutedBatterBoxscore = "boxscore-swof9w8fb4z5n6yz-20260822T205836Z.json";
    private const string SubstitutedBatterGameId = "swof9w8fb4z5n6yz";

    // The same SF@BOS final, in the top of the third — index and box score both, because
    // a game's status is the index's to say.
    private const string InProgressGamesSnapshot = "games-index-20260803T004813Z.json";
    private const string SfBosInProgress = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";

    private const string SfBosGameId = "qk2oug9ikob2a1hl";
    private const string GianelloniId = "v3d0akr1chosb9hc";
    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string SanFranciscoId = "vhubhz8li07tmgq8";

    /// <summary>
    /// The aggregate reads the published table, so the count of players with a season
    /// batting line is the count the published rows name — not the count the derivation
    /// happened to prove. Asserted as an equality against the published rows rather than
    /// a hardcoded number so that it keeps meaning "everything published is aggregated"
    /// if the fixture ever changes.
    /// </summary>
    [Fact]
    public async Task AQuarantinedGame_ContributesEveryLineItPublishesToTheSeasonTotals()
    {
        await using var site = await StartAsync(TeamHits);

        var counts = await site.QueryAsync(async db => (
            PublishedBatting: await db.PublishedBattingLines.CountAsync(),
            SeasonBatting: await db.SeasonBattingLines.CountAsync(),
            PublishedPitching: await db.PublishedPitchingLines.CountAsync(),
            SeasonPitching: await db.SeasonPitchingLines.CountAsync(),
            Derived: await db.DerivedBattingLines.CountAsync()));

        // The game is quarantined: nothing in it was proved.
        Assert.Equal(0, counts.Derived);

        // One game, so one season line per published line, on both sides.
        Assert.NotEqual(0, counts.PublishedBatting);
        Assert.Equal(counts.PublishedBatting, counts.SeasonBatting);
        Assert.NotEqual(0, counts.PublishedPitching);
        Assert.Equal(counts.PublishedPitching, counts.SeasonPitching);
    }

    /// <summary>
    /// And the figures are the league's, carried through the sum unchanged. Boston's
    /// tampered team total is what quarantined the game; Gianelloni's own official line is
    /// untouched by it, which is the point — a game-scoped disagreement says the narrative
    /// was not understood, not that any particular figure in the box score is wrong.
    /// </summary>
    [Fact]
    public async Task AQuarantinedGame_CarriesTheLeaguesFiguresIntoTheSeasonTotal()
    {
        await using var site = await StartAsync(TeamHits);

        var (season, published) = await site.QueryAsync(async db => (
            await db.SeasonBattingLines.Include(l => l.Player)
                .SingleAsync(l => l.Player!.ProviderId == GianelloniId),
            await db.PublishedBattingLines.Include(l => l.Player)
                .SingleAsync(l => l.Player!.ProviderId == GianelloniId)));

        Assert.Equal(LineSource.League, published.Source);
        Assert.Equal(1, season.Games);
        Assert.Equal(published.PlateAppearances, season.PlateAppearances);
        Assert.Equal(published.AtBats, season.AtBats);
        Assert.Equal(published.Hits, season.Hits);
    }

    /// <summary>
    /// Her page, which before ADR-0011 had no season table on it at all and a note where
    /// the table would have been. The game log row is the same assertion one level down:
    /// the log is built from the published lines, so a game that publishes is a game a
    /// reader can see in it.
    /// </summary>
    [Fact]
    public async Task AQuarantinedGame_ShowsOnThePlayerPageLikeAnyOther()
    {
        await using var site = await StartAsync(TeamHits);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.Contains("data-season-batting", html);
        HtmlAssert.TableRow(HtmlAssert.Table(html, "data-batting-log"), "data-log-game-id", SfBosGameId);
    }

    /// <summary>
    /// The team table, which sums the per-game lines itself rather than reading the season
    /// ones. It is a second read site and the ADR's reason for resolving the choice once at
    /// ingest: this and the aggregate must not be able to disagree about which record won.
    /// </summary>
    [Fact]
    public async Task AQuarantinedGame_CountsInTheTeamTotals()
    {
        await using var site = await StartAsync(TeamHits);

        var plateAppearances = await site.QueryAsync(db => db.PublishedBattingLines
            .Include(l => l.Team)
            .Where(l => l.Team!.ProviderId == SanFranciscoId)
            .SumAsync(l => l.PlateAppearances));
        Assert.NotEqual(0, plateAppearances);

        // Cell 0 is the row's own header ("Total"), so PA is cell 1.
        var cells = HtmlAssert.Cells(HtmlAssert.Table(
            await site.GetPageAsync($"/teams/{SanFranciscoId}"), "data-team-batting"));
        Assert.Equal(plateAppearances.ToString(), cells[1]);
    }

    /// <summary>
    /// And the leaderboard, which is where the cost of withholding was most visible: a
    /// player whose only game was quarantined had no season line, so she was not a row on
    /// the board and could only be counted in a footnote. She is a row now.
    /// </summary>
    [Fact]
    public async Task AQuarantinedGame_PutsItsPlayersOnTheLeaderboard()
    {
        await using var site = await StartAsync(TeamHits);

        Assert.Contains(
            $"data-leaderboard-player-id=\"{GianelloniId}\"",
            await site.GetPageAsync("/leaders/batting?players=all"));
    }

    /// <summary>
    /// Nothing on the site says a line is being held back, because none is. This is the
    /// state #170 puts the page-level notice into, and until it lands a page carrying the
    /// league's figures says nothing about them — which is deliberate and is why the
    /// assertion is here rather than left implicit (issue #167).
    /// </summary>
    [Fact]
    public async Task AQuarantinedGame_LeavesNothingWithheldAnywhere()
    {
        await using var site = await StartAsync(TeamHits);

        foreach (var path in new[]
            {
                "/", "/leaders/batting?players=all", "/leaders/pitching?players=all",
                $"/players/{GianelloniId}", $"/teams/{SanFranciscoId}",
            })
        {
            // On the attribute rather than the word: the footer carries the word on every
            // page of the site, and says nothing about this game.
            Assert.DoesNotContain("-withheld", await site.GetPageAsync(path));
        }
    }

    /// <summary>
    /// The gate batting and pitching never needed. Their aggregates used to inherit
    /// finality from the derived lines, which only exist for a final game; a published line
    /// sourced from the league's box score inherits nothing, so the check has to be asked
    /// for explicitly the way <c>RecomputeFieldingAsync</c> asks for it.
    /// <para>
    /// The state below is not synthetic: <see cref="Game.Status"/> comes from the games
    /// index and the published lines come from a box score, and the two are ingested by
    /// different runs. An index refresh that puts a game back to in progress — a post-final
    /// revision, api-recon caveat 42 — leaves exactly this pairing until the box score is
    /// fetched again, and without the gate the season totals would go on counting a game
    /// the league has reopened.
    /// </para>
    /// </summary>
    [Fact]
    public async Task AGameNoLongerFinal_ContributesNoSeasonTotalWhileItsLinesStand()
    {
        await using var site = await StartAsync(SfBosFinal);

        Assert.NotEqual(0, await site.QueryAsync(db => db.SeasonBattingLines.CountAsync()));
        Assert.NotEqual(0, await site.QueryAsync(db => db.SeasonPitchingLines.CountAsync()));

        await site.ExecuteAsync(async db =>
        {
            var game = await db.Games.SingleAsync(g => g.ProviderId == SfBosGameId);
            game.Status = "In Progress - Top of 3rd";
        });
        await site.ExecuteAsync(db => new SeasonAggregator(db).RecomputeAsync());

        var after = await site.QueryAsync(async db => (
            PublishedBatting: await db.PublishedBattingLines.CountAsync(),
            SeasonBatting: await db.SeasonBattingLines.CountAsync(),
            SeasonPitching: await db.SeasonPitchingLines.CountAsync(),
            SeasonFielding: await db.SeasonFieldingLines.CountAsync()));

        // The per-game rows are untouched — it is the aggregate that waits, exactly as it
        // does for fielding.
        Assert.NotEqual(0, after.PublishedBatting);
        Assert.Equal(0, after.SeasonBatting);
        Assert.Equal(0, after.SeasonPitching);
        Assert.Equal(0, after.SeasonFielding);

        // And her page has nothing to show, rather than a total built from a game in play.
        Assert.DoesNotContain("data-season-batting", await site.GetPageAsync($"/players/{WhitmoreId}"));
    }

    /// <summary>
    /// The fallback is per line, not per game (ADR-0011). One disagreement, naming
    /// Whitmore's pitching: her arm publishes the league's tampered figure, her bat in the
    /// same game publishes the derivation, and everyone else's line is untouched.
    /// </summary>
    [Fact]
    public async Task ADisagreementNamingAPlayer_FallsBackForThatLineAlone()
    {
        await using var site = await StartWithRematchAsync();

        var game = await site.QueryAsync(db => db.Games.AsNoTracking()
            .SingleAsync(g => g.ProviderId == RematchGameId));

        var pitching = await site.QueryAsync(db => db.PublishedPitchingLines.AsNoTracking()
            .Include(l => l.Player)
            .SingleAsync(l => l.GameId == game.Id && l.Player!.ProviderId == WhitmoreId));
        Assert.Equal(LineSource.League, pitching.Source);

        // The tampered figure itself: 1 -> 2 is what the derivation could not match, and 2
        // is what the league says, so 2 is what publishes.
        Assert.Equal(2, pitching.Strikeouts);

        var batting = await site.QueryAsync(db => db.PublishedBattingLines.AsNoTracking()
            .Include(l => l.Player)
            .SingleAsync(l => l.GameId == game.Id && l.Player!.ProviderId == WhitmoreId));
        Assert.Equal(LineSource.Derived, batting.Source);

        var others = await site.QueryAsync(db => db.PublishedPitchingLines.AsNoTracking()
            .Include(l => l.Player)
            .Where(l => l.GameId == game.Id && l.Player!.ProviderId != WhitmoreId)
            .ToListAsync());
        Assert.NotEmpty(others);
        Assert.All(others, line => Assert.Equal(LineSource.Derived, line.Source));
    }

    /// <summary>
    /// And her season total counts both starts. Before ADR-0011 it counted one and the
    /// table under it said so; the total is now complete and the page says nothing, which
    /// is the state issue #170 attaches the page-level notice to.
    /// </summary>
    [Fact]
    public async Task ASeasonLine_CountsTheGameItCouldNotProve()
    {
        await using var site = await StartWithRematchAsync();

        var season = await site.QueryAsync(db => db.SeasonPitchingLines.AsNoTracking()
            .Include(l => l.Player)
            .SingleAsync(l => l.Player!.ProviderId == WhitmoreId));

        // Two starts, and the strikeouts include the league's tampered 2 from the rematch.
        Assert.Equal(2, season.Games);
        Assert.Equal(
            await site.QueryAsync(db => db.PublishedPitchingLines.AsNoTracking()
                .Include(l => l.Player)
                .Where(l => l.Player!.ProviderId == WhitmoreId)
                .SumAsync(l => l.Strikeouts)),
            season.Strikeouts);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");
        Assert.Equal("2", HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-pitching"))[0]);
    }

    /// <summary>
    /// The game log used to carry a stand-in row where a line could not be proved — dashes
    /// across, in date order, linking to the explanation. There is a line to show now, so
    /// the row is an ordinary row and the stand-in is gone.
    /// </summary>
    [Fact]
    public async Task AFallbackAppearance_IsAnOrdinaryRowInTheGameLog()
    {
        await using var site = await StartWithRematchAsync();

        var log = HtmlAssert.Table(await site.GetPageAsync($"/players/{WhitmoreId}"), "data-pitching-log");

        Assert.DoesNotContain("data-log-withheld-game-id", log);
        Assert.Equal(
            [SfBosGameId, RematchGameId],
            Regex.Matches(log, "data-log-game-id=\"([^\"]+)\"").Select(match => match.Groups[1].Value));

        // The row holds the league's figures, not dashes: her rematch strikeouts are the
        // tampered 2.
        var cells = HtmlAssert.Cells(HtmlAssert.TableRow(log, "data-log-game-id", RematchGameId));
        Assert.Equal("2", cells[^1]);
    }

    /// <summary>
    /// The module the old disclosure was built on finds nothing once every line publishes,
    /// which is what makes every surface reading it go quiet at once rather than one at a
    /// time. Read straight off <see cref="WithheldLines"/> rather than a page, because the
    /// point is the subtraction and not any one thing rendered from it (issues #170, #171).
    /// </summary>
    [Fact]
    public async Task NothingIsWithheldAnywhere_OnceEveryLinePublishes()
    {
        await using var site = await StartWithRematchAsync();

        var withheld = await site.QueryAsync(async db =>
        {
            var seasonIds = await db.Games.AsNoTracking().Select(g => g.SeasonId).Distinct().ToListAsync();
            var batting = await WithheldLines.ForSeasonsAsync(db, seasonIds, StatFamily.Batting);
            var pitching = await WithheldLines.ForSeasonsAsync(db, seasonIds, StatFamily.Pitching);
            return batting.Lines.Concat(pitching.Lines).ToList();
        });

        Assert.Empty(withheld);
    }

    /// <summary>
    /// The other side of the fallback: a game that publishes as derived, but only because
    /// the official box score settled a name the play-by-play got wrong (api-recon caveat
    /// 47, ADR-0010). It is the one place the rebuilt lines do not follow the narrative the
    /// same page renders below them, so the page has to say which trip moved and why — a
    /// reader who reads `Ela Day-Bedard struck out swinging` at seq 106 and then finds the
    /// at-bat on Liz Gilder's line must have been told first, not left to catch us.
    /// </summary>
    [Fact]
    public async Task AGameReconciledOnTheBoxScoresAuthority_SaysSoOnItsOwnPage()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(SubstitutedBatterSnapshot);
        await site.IngestBoxscoreAsync(SubstitutedBatterBoxscore);

        var html = await site.GetPageAsync($"/games/{SubstitutedBatterGameId}");

        Assert.Contains("data-reattributions=\"1\"", html);
        Assert.Contains("Liz Gilder", html);
        Assert.Contains("on the official box score&#x27;s authority", html);
        Assert.Contains("Liz Gilder to p for Ela Day-B", html);

        var game = await site.QueryAsync(db => db.Games.AsNoTracking()
            .SingleAsync(g => g.ProviderId == SubstitutedBatterGameId));
        Assert.Empty(game.QuarantineReasons);
        Assert.Single(game.Reattributions);
    }

    /// <summary>
    /// A box score lists everyone in uniform, so a substitute who never completed a plate
    /// appearance carries an explicitly all-zero official batting line (api-recon caveat
    /// 26). Publishing it would give her a game played in every season total built from
    /// these, so no row is written and no season line follows.
    /// </summary>
    [Fact]
    public async Task APlayerWhoNeverBatted_HasNoSeasonBattingLine()
    {
        await using var site = await StartAsync(SfBosFinal);

        var benched = await site.QueryAsync(async db =>
        {
            var game = await db.Games.AsNoTracking().SingleAsync(g => g.ProviderId == SfBosGameId);
            var published = await db.PublishedBattingLines.AsNoTracking()
                .Where(l => l.GameId == game.Id).Select(l => l.PlayerId).ToListAsync();

            // The players this is about: on the card, and absent from the published lines
            // because they took no part in a play. If the fixture ever stops producing any,
            // the assertion below has nothing left to prove and should fail here first.
            var ids = await db.BattingLines.AsNoTracking()
                .Where(l => l.GameId == game.Id && !published.Contains(l.PlayerId))
                .Select(l => l.PlayerId)
                .ToListAsync();
            Assert.NotEmpty(ids);

            return await db.SeasonBattingLines.AsNoTracking()
                .Where(l => ids.Contains(l.PlayerId)).ToListAsync();
        });

        Assert.Empty(benched);
    }

    /// <summary>
    /// A game still being played publishes nothing and claims nothing, on every surface.
    /// Official lines are written from its first snapshot, so without the gates it would
    /// read as a hole in a game nobody has finished.
    /// </summary>
    [Fact]
    public async Task AGameStillBeingPlayed_PublishesNothingAndClaimsNothing()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(InProgressGamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosInProgress);

        Assert.Equal(0, await site.QueryAsync(db => db.SeasonBattingLines.CountAsync()));
        Assert.Equal(0, await site.QueryAsync(db => db.SeasonPitchingLines.CountAsync()));

        foreach (var path in new[]
            {
                "/", "/leaders/batting?players=all", "/leaders/pitching?players=all",
                $"/players/{WhitmoreId}", $"/teams/{SanFranciscoId}", "/quarantine",
            })
        {
            // On the attribute rather than the word: the footer's standing sentence says
            // "withheld" on every page of the site, and says nothing about this game.
            Assert.DoesNotContain("-withheld", await site.GetPageAsync(path));
        }
    }

    /// <summary>The clean SF@BOS final, then the rematch whose one disagreement is Whitmore's pitching.</summary>
    private async Task<SiteHarness> StartWithRematchAsync()
    {
        var site = await StartAsync(SfBosFinal);
        await site.IngestGamesIndexAsync(RematchSnapshot);
        await site.IngestBoxscoreAsync(RematchBoxscore);
        return site;
    }

    private async Task<SiteHarness> StartAsync(string boxscoreFixture)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(boxscoreFixture);
        return site;
    }
}
