using System.Text.RegularExpressions;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PlayByPlayTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";

    // Real archived snapshots of GET /v1/games/qk2oug9ikob2a1hl/boxscore: mid-game
    // (top of the 3rd, 34 plays) and after the game went final (102 plays).
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string EarlyBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T004813Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";

    // A second final game, in which nobody was hit by a pitch — so its legend is one
    // code short of the first game's.
    private const string NoHitByPitchGameId = "8alsgvzc90ypwphl";
    private const string NoHitByPitchBoxscore = "boxscore-8alsgvzc90ypwphl-20260803T164856Z.json";

    [Fact]
    public async Task BoxscorePage_ShowsPlayByPlayGroupedByHalfInningInGameOrder()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Every half-inning of the seven-inning game, in game order.
        Assert.Equal(
        [
            "top-1", "bottom-1", "top-2", "bottom-2", "top-3", "bottom-3", "top-4",
            "bottom-4", "top-5", "bottom-5", "top-6", "bottom-6", "top-7", "bottom-7",
        ], HalfInnings(html));
        Assert.Contains("<h3>Top 1st</h3>", html);
        Assert.Contains("<h3>Bottom 7th</h3>", html);

        // Plays render inside their half-inning, in sequence order, with narrative text.
        var topFirst = HalfInning(html, "top-1");
        Assert.Equal([1, 2, 3, 4, 5], PlaySequences(topFirst));
        Assert.Contains("Amanda Gianelloni struck out swinging (1-2 KFBS).", topFirst);

        // All 102 plays of the final snapshot are on the page.
        Assert.Equal(102, PlaySequences(html).Count);
        Assert.Equal(PlaySequences(html).OrderBy(s => s), PlaySequences(html));
    }

    [Fact]
    public async Task PlayByPlay_RendersPitchSequencesWherePresent()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");

        // Play 1's KFBS strikeout: the codes stay terse in the sequence — six to ten of
        // them per play, expanded inline, would drown the narrative — and the legend
        // above the list is where they are spelled out (#84).
        var strikeout = Play(html, 1);
        Assert.Equal(["K", "F", "B", "S"], Pitches(strikeout));

        // A pitching change has no pitch sequence; the narrative renders alone.
        var substitution = Play(html, 34);
        Assert.Contains("to p for Raine Padgham.", substitution);
        Assert.Empty(Pitches(substitution));
    }

    [Fact]
    public async Task PitchLegend_DefinesTheCodesOnThePage_InTheProvidersOwnOrder()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        var html = await site.GetPageAsync($"/games/{GameId}");
        var legend = Legend(html);

        // This game throws all six codes. The provider's own pitch_events labels are
        // wrong for two of them (docs/api-recon.md caveat 13), so the legend carries our
        // derived meanings, not theirs.
        Assert.Equal(
        [
            ("B", "Ball"),
            ("K", "Called strike"),
            ("S", "Swinging strike"),
            ("F", "Foul"),
            ("P", "In play"),
            ("H", "Hit by pitch"),
        ], Definitions(legend));

        // The legend precedes the plays it explains: a code met halfway down a hundred
        // plays is no use if its definition is another hundred plays further on.
        Assert.True(
            html.IndexOf("data-pitch-legend", StringComparison.Ordinal)
                < html.IndexOf("data-half-inning", StringComparison.Ordinal),
            "the pitch legend must render before the first half-inning");
    }

    [Fact]
    public async Task PitchLegend_DefinesOnlyTheCodesThisGameThrew()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(NoHitByPitchBoxscore);

        var html = await site.GetPageAsync($"/games/{NoHitByPitchGameId}");

        // Nobody was hit in this one, so H is not a code on this page and is not defined.
        var definitions = Definitions(Legend(html));
        Assert.Equal(["B", "K", "S", "F", "P"], definitions.Select(d => d.Code));
        Assert.DoesNotContain("Hit by pitch", definitions.Select(d => d.Meaning));
    }

    [Fact]
    public async Task PlayByPlay_NeverHidesAPitchsMeaningInATitleAttribute()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);

        // `title` reaches nobody on a phone and nobody listening (#84); the whole point
        // of the legend is that the meaning is somewhere reachable instead.
        var html = await site.GetPageAsync($"/games/{GameId}");
        Assert.DoesNotContain("title=", Play(html, 1));
    }

    [Fact]
    public async Task ReingestingAndCorrectingBoxscores_NeverDuplicatesPlays()
    {
        await using var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);

        // Mid-game snapshot, ingested twice: same 34 plays, no duplicates.
        await site.IngestBoxscoreAsync(EarlyBoxscore);
        await site.IngestBoxscoreAsync(EarlyBoxscore);
        var midGame = await site.GetPageAsync($"/games/{GameId}");
        Assert.Equal(Enumerable.Range(1, 34), PlaySequences(midGame));

        // The final snapshot extends the same game; existing plays update in place.
        await site.IngestBoxscoreAsync(FinalBoxscore);
        var final = await site.GetPageAsync($"/games/{GameId}");
        Assert.Equal(Enumerable.Range(1, 102), PlaySequences(final));
    }

    /// <summary>The single half-inning section with the given data-half-inning value.</summary>
    private static string HalfInning(string html, string halfInning)
    {
        var match = Regex.Match(
            html, $"""<section[^>]*data-half-inning="{halfInning}".*?</section>""", RegexOptions.Singleline);
        Assert.True(match.Success, $"No half-inning section found for {halfInning}");
        return match.Value;
    }

    /// <summary>data-half-inning values in document order.</summary>
    private static List<string> HalfInnings(string html) =>
        Regex.Matches(html, "data-half-inning=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

    /// <summary>The single play item with the given data-play-sequence value.</summary>
    private static string Play(string html, int sequence)
    {
        var match = Regex.Match(
            html, $"""<li[^>]*data-play-sequence="{sequence}".*?</li>""", RegexOptions.Singleline);
        Assert.True(match.Success, $"No play found with sequence {sequence}");
        return match.Value;
    }

    /// <summary>data-play-sequence values in document order.</summary>
    private static List<int> PlaySequences(string html) =>
        Regex.Matches(html, "data-play-sequence=\"(\\d+)\"").Select(m => int.Parse(m.Groups[1].Value)).ToList();

    /// <summary>The pitch legend's markup.</summary>
    private static string Legend(string html)
    {
        var match = Regex.Match(
            html, """<details[^>]*data-pitch-legend.*?</details>""", RegexOptions.Singleline);
        Assert.True(match.Success, "No pitch legend found on the page");
        return match.Value;
    }

    /// <summary>Each (term, definition) pair of a legend, in document order.</summary>
    private static List<(string Code, string Meaning)> Definitions(string legend) =>
        Regex.Matches(legend, """<dt>([^<]+)</dt>\s*<dd>([^<]+)</dd>""")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value))
            .ToList();

    /// <summary>The rendered pitch codes of a play, in pitch order.</summary>
    private static List<string> Pitches(string play) =>
        Regex.Matches(play, """<abbr[^>]*>([^<]+)</abbr>""")
            .Select(m => m.Groups[1].Value)
            .ToList();
}
