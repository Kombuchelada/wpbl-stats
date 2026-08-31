using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;
using WpblStats.Data;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The seam-1 suite for per-player withholding (#80): archived payloads through the real
/// ingestor into real Postgres, read back off the rendered page. What is proven here is
/// the thing the unit-level report cannot show — that a game the site quarantines can
/// still publish most of itself, and that a reader of the parts it does publish is told
/// what is missing.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class WithheldLineTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string SfBosBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // The same SF@BOS final replayed a week later under a synthetic game id, with one
    // official stat tampered: Whitmore's pitching SO 1 → 2. So the rematch holds exactly
    // one disagreement, it names her, and it is about her pitching.
    private const string RematchSnapshot = "games-index-rematch.json";
    private const string RematchBoxscore = "boxscore-corrupted-whitmore-rematch.json";
    private const string RematchGameId = "x2026rematchx0001";

    // The same final with a team total tampered instead: Boston's hits 2 → 3. Nobody's
    // line in particular disagrees, so nothing in the game may be published.
    private const string TeamTotalBoxscore = "boxscore-corrupted-team-hits.json";
    private const string SfBosGameId = "qk2oug9ikob2a1hl";

    // 2026-08-22 SF @ BOS: the game whose feed goes on naming Ela Day-Bédard after Liz
    // Gilder replaced her, so the official line decides one at-bat and one strikeout. Its
    // index snapshot holds that game alone — the season index of the other fixtures here
    // predates it by three weeks.
    private const string SubstitutedBatterSnapshot = "games-index-substituted-batter.json";
    private const string SubstitutedBatterBoxscore = "boxscore-swof9w8fb4z5n6yz-20260822T205836Z.json";
    private const string SubstitutedBatterGameId = "swof9w8fb4z5n6yz";

    private const string WhitmoreId = "5htcb87cbshse09e";
    private const string GianelloniId = "v3d0akr1chosb9hc";

    /// <summary>Whitmore's team, so a team table can be asked what her withheld start cost it.</summary>
    private const string SanFranciscoId = "vhubhz8li07tmgq8";

    /// <summary>The clean SF@BOS final, then the rematch whose one disagreement is Whitmore's pitching.</summary>
    private static async Task<SiteHarness> StartWithRematchAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);
        await site.IngestGamesIndexAsync(RematchSnapshot);
        await site.IngestBoxscoreAsync(RematchBoxscore);
        return site;
    }

    [Fact]
    public async Task ADiscrepancyThatNamesAPlayer_LeavesEveryOtherLineInTheGamePublished()
    {
        await using var site = await StartWithRematchAsync(postgres);

        // Gianelloni shares the rematch with Whitmore and reconciles exactly. Under
        // game-scoped quarantine her line went down with Whitmore's; it no longer does.
        var gianelloni = await site.GetPageAsync($"/players/{GianelloniId}");
        HtmlAssert.TableRow(gianelloni, "data-log-game-id", RematchGameId);

        // Whitmore's own batting reconciles in that game too, and the atom is one family
        // of one player's line — so her bat publishes while her arm does not.
        var whitmore = await site.GetPageAsync($"/players/{WhitmoreId}");
        Assert.Contains($"data-log-game-id=\"{RematchGameId}\"",
            HtmlAssert.Table(whitmore, "data-batting-log"));
        Assert.DoesNotContain($"data-log-game-id=\"{RematchGameId}\"",
            HtmlAssert.Table(whitmore, "data-pitching-log"));
    }

    [Fact]
    public async Task ASeasonPitchingLineShortAGame_SaysSoOnTheTableItIsShortOn()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        // One of her two starts is published, and the page says the other is missing
        // rather than leaving a reader to infer she only pitched once.
        Assert.Equal(
            ["1", "3.0", "1", "1", "0", "2", "1", "0.00", "1.00"],
            HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-pitching")));
        Assert.Contains("data-season-pitching-withheld=\"1\"", html);
        Assert.Contains("one game", html);

        // And nothing on her batting side says anything at all. It is complete across both
        // games and provably so; a marker over it would be claiming otherwise, which is the
        // asymmetry this is a per-table marker for rather than a page banner.
        Assert.DoesNotContain("data-season-batting-withheld", html);
        Assert.DoesNotContain("withheld", HtmlAssert.Table(html, "data-batting-log"));
        Assert.Equal("2", HtmlAssert.Cells(HtmlAssert.Table(html, "data-season-batting"))[0]);
    }

    [Fact]
    public async Task AWithheldAppearance_StandsInItsOwnPlaceInTheGameLog()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var log = HtmlAssert.Table(await site.GetPageAsync($"/players/{WhitmoreId}"), "data-pitching-log");
        var row = HtmlAssert.TableRow(log, "data-log-withheld-game-id", RematchGameId);
        var cells = HtmlAssert.Cells(row);

        // Date, opponent, and then nothing. We hold her official line for that game — the
        // tampered one this fixture exists for — and putting any of it here would publish
        // as rebuilt a figure the page has just said could not be rebuilt.
        Assert.All(cells.Skip(2), cell => Assert.Equal("—", cell));
        Assert.Contains("withheld", cells[1]);
        Assert.Contains($"/quarantine#{RematchGameId}", row);

        // In date order among the games it sits between, which is the whole reason it is a
        // row rather than a sentence: the gap is where a reader looks for the game.
        Assert.Equal(
            [SfBosGameId, RematchGameId],
            Regex.Matches(log, "data-log(?:-withheld)?-game-id=\"([^\"]+)\"")
                .Select(match => match.Groups[1].Value));
    }

    [Fact]
    public async Task ATeamTotalShortALine_SaysSoUnderTheTableItIsShortOn()
    {
        await using var site = await StartWithRematchAsync(postgres);

        // Whitmore pitches for San Francisco, so the rematch costs their pitching column
        // one line and their batting column nothing.
        var html = await site.GetPageAsync($"/teams/{SanFranciscoId}");

        Assert.Contains("data-team-pitching-withheld=\"1\"", html);
        Assert.Contains("one line", html);
        Assert.Contains($"/quarantine#{RematchGameId}", html);
        Assert.DoesNotContain("data-team-batting-withheld", html);
    }

    [Fact]
    public async Task ALeaderboard_MarksTheRowsThatAreShortAndCountsThePlayersItCannotShow()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var pitching = await site.GetPageAsync("/leaders/pitching?players=all");
        var row = HtmlAssert.TableRow(pitching, "data-leaderboard-player-id", WhitmoreId);

        // Her row is on the board and short one game, and the board says the order it is
        // presenting depends on that. Nobody is missing outright: her other start proved.
        Assert.Contains("data-row-withheld=\"1\"", row);
        Assert.Contains($"/quarantine#{RematchGameId}", row);
        Assert.Contains("data-leaderboard-withheld=\"1\"", pitching);
        Assert.Contains("data-leaderboard-absent=\"0\"", pitching);

        // The batting board is built from the same two games and is complete, so it claims
        // nothing — the two families are disclosed independently all the way up.
        Assert.DoesNotContain("data-leaderboard-withheld", await site.GetPageAsync("/leaders/batting?players=all"));
    }

    [Fact]
    public async Task AGameReconciledOnTheBoxScoresAuthority_SaysSoOnItsOwnPage()
    {
        // The other side of withholding: a game that publishes, but only because the
        // official box score settled a name the play-by-play got wrong (caveat 47). It is
        // the one place the site's rebuilt lines do not follow the narrative the same page
        // renders below them, so the page has to say which trip moved and why — a reader
        // who reads `Ela Day-Bédard struck out swinging` at seq 106 and then finds the at-bat
        // on Liz Gilder's line must have been told first, not left to catch us (ADR-0010).
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(SubstitutedBatterSnapshot);
        await site.IngestBoxscoreAsync(SubstitutedBatterBoxscore);

        var html = await site.GetPageAsync($"/games/{SubstitutedBatterGameId}");

        Assert.Contains("data-reattributions=\"1\"", html);
        Assert.Contains("Liz Gilder", html);
        Assert.Contains("on the official box score&#x27;s authority", html);
        Assert.Contains("Liz Gilder to p for Ela Day-B", html);

        // And it publishes: nothing is withheld, and the game is not in quarantine.
        var game = await site.QueryAsync(db => db.Games.AsNoTracking()
            .SingleAsync(g => g.ProviderId == SubstitutedBatterGameId));
        Assert.Empty(game.QuarantineReasons);
        Assert.Single(game.Reattributions);
    }

    [Fact]
    public async Task APlayerWithNoLineLeft_IsCountedByTheBoardThatCannotShowHer()
    {
        // Gianelloni's only game is the one whose tampered stat is hers, so her batting is
        // withheld in all of it: no season line, no row, and no row to mark. The count in
        // the note is the only place on the board she exists.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync("boxscore-corrupted-gianelloni-hits.json");

        var html = await site.GetPageAsync("/leaders/batting?players=all");

        Assert.DoesNotContain($"data-leaderboard-player-id=\"{GianelloniId}\"", html);
        Assert.Contains("data-leaderboard-absent=\"1\"", html);
        Assert.Contains("missing from", html);

        // The home strip counts her the same way, and in the other column: she cannot lead
        // anything and cannot be marked, so a sentence about totals built from fewer games
        // would not be true of her.
        var home = await site.GetHomePageAsync();
        Assert.Contains("data-leaders-withheld=\"0\"", home);
        Assert.Contains("data-leaders-absent=\"1\"", home);
    }

    [Fact]
    public async Task APlayerWhoseOnlyLineWasWithheld_IsToldThatOnHerOwnPage()
    {
        // The gap #81's per-section design left (#83): a player with no season line has no
        // table to hang a notice under, so the page told her reader she had no stats while
        // /quarantine — one click away, and linking her name — said the opposite.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync("boxscore-corrupted-gianelloni-hits.json");

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        // Her only game at the plate is the withheld one, so the disclosure stands where
        // the season table would have, and points at the game that explains it.
        Assert.DoesNotContain("data-season-batting", html);
        Assert.Contains("data-batting-withheld-only=\"1\"", html);
        Assert.Contains("her only time at the plate", html);
        Assert.Contains("so it is withheld", html);
        Assert.Contains($"/quarantine#{SfBosGameId}", html);

        // And neither half of the old sentence survives: she did appear, and caveat 24
        // means a withheld line need never come back (#78).
        Assert.DoesNotContain("appeared only in the field", html);
        Assert.DoesNotContain("await reconciliation", html);

        // She never pitched. One statement about the family she has something to say
        // about, and silence about the other — not a disclosure stacked on a denial.
        Assert.DoesNotContain("data-pitching-withheld-only", html);
        Assert.DoesNotContain("data-player-no-stats", html);
    }

    [Fact]
    public async Task TheLeadersStrip_SaysWhenTheTotalsBehindItAreShort()
    {
        await using var site = await StartWithRematchAsync(postgres);

        var html = await site.GetHomePageAsync();

        // One player's total is short, and the strip says so whether or not she is on it:
        // a league lead is a claim about every line, not only the six shown. She still has
        // a total to be ranked by, so she is short rather than absent — the two clauses are
        // counted apart because only one of them can be true of a given player.
        Assert.Contains("data-leaders-withheld=\"1\"", html);
        Assert.Contains("data-leaders-absent=\"0\"", html);

        // And it points at the game rather than the list, there being one game to point at.
        Assert.Contains($"/quarantine#{RematchGameId}", html);

        // Nothing is asserted about the standings here any more: they are the league's own
        // published table now (StandingsTests), not something a withheld line could reach.
    }

    [Fact]
    public async Task AGameStillBeingPlayed_IsShortOfNothingAnywhere()
    {
        // Official lines are written for every snapshot, including a game in progress, so
        // every player in one has an official line and no derived line beside it. Without
        // the finality gate the whole site would announce a hole in a game nobody has
        // finished playing.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync("games-index-20260803T004813Z.json");
        await site.IngestBoxscoreAsync("boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json");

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

        // Nobody in a game still being played has a season line, so every player page is
        // the empty state — the surface #83 added a disclosure to. The finality gate lives
        // in WithheldLines, so it holds for the new one without the page knowing.
        Assert.Contains("data-player-no-stats=\"fielding\"",
            await site.GetPageAsync($"/players/{GianelloniId}"));
    }

    [Fact]
    public async Task AProvenSeasonLine_ClaimsNothingIsMissing()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        var html = await site.GetPageAsync($"/players/{WhitmoreId}");

        Assert.Contains("data-season-pitching", html);
        Assert.DoesNotContain("data-season-pitching-withheld", html);
    }

    [Fact]
    public async Task APlayerWhoNeverBatted_IsShortNothing()
    {
        // The subtraction on its own is too eager. A boxscore lists everyone in uniform,
        // so a player who never came to the plate has an official batting line of all
        // zeros and derives none — she is "official without derived" in every game she
        // sat through, and none of it was withheld from her. Read straight off the module
        // rather than a page, because a page shows her nothing either way.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(SfBosBoxscore);

        var withheld = await site.QueryAsync(async db =>
        {
            var game = await db.Games.AsNoTracking().SingleAsync(g => g.ProviderId == SfBosGameId);
            var derived = await db.DerivedBattingLines.AsNoTracking()
                .Where(l => l.GameId == game.Id).Select(l => l.PlayerId).ToListAsync();

            // The players this is about: on the card, and absent from the rebuilt lines
            // because they took no part in a play. If the game ever stops producing any,
            // the assertion below has nothing left to prove and should fail here first.
            var benched = await db.BattingLines.AsNoTracking()
                .Where(l => l.GameId == game.Id && !derived.Contains(l.PlayerId))
                .Select(l => l.PlayerId)
                .ToListAsync();
            Assert.NotEmpty(benched);

            var found = new List<WithheldLine>();
            foreach (var playerId in benched)
                found.AddRange(
                    await WithheldLines.ForPlayerAsync(db, playerId, game.SeasonId, StatFamily.Batting));
            return found;
        });

        Assert.Empty(withheld);
    }

    [Fact]
    public async Task ADiscrepancyThatNamesNoPlayer_StillWithholdsEveryLineInTheGame()
    {
        // The safety property the whole change rests on. A team total that will not add
        // up says the narrative was not understood; there is no line to single out,
        // because any of them could be the wrong one.
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(TeamTotalBoxscore);

        var html = await site.GetPageAsync($"/players/{GianelloniId}");

        Assert.DoesNotContain("data-season-batting", html);
        Assert.DoesNotContain($"data-log-game-id=\"{SfBosGameId}\"", html);
        Assert.Contains($"data-quarantined-game-id=\"{SfBosGameId}\"", await site.GetPageAsync("/quarantine"));

        // Her fielding is not withheld with the rest, and this is the deliberate edge of
        // the property above (#127). Quarantine doubts our reconstruction of the game; the
        // fielding line is the provider's own figure, which the box score for this very
        // game still serves. There is no derivation to have failed and so nothing to hold
        // back — the same reason /quarantine can print the official numbers it disagrees
        // with. If this ever needs to become "withhold everything", it is a decision about
        // taken data, not a bug in this one.
        Assert.Contains($"data-fielding-log-game-id=\"{SfBosGameId}\"", html);
        Assert.Contains("data-season-fielding", html);
    }
}
