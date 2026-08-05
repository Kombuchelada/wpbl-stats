using System.Net;
using WpblStats.Core.Curation;
using WpblStats.Tests.Harness;

namespace WpblStats.Tests;

/// <summary>
/// The curated fix for provider-corrupted names (docs/api-recon.md caveat 7): Boston's
/// Maïka Dumais arrives as "Ma��ka Dumais" in every payload. These tests pin both
/// halves of the contract — the corrected name reaches every rendered surface, and the
/// corrupted string stays the join key everything upstream of rendering matches on.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class NameCorrectionTests(PostgresFixture postgres)
{
    private const string GamesSnapshot = "games-index-20260803T031324Z.json";
    private const string FinalBoxscore = "boxscore-qk2oug9ikob2a1hl-20260803T025118Z.json";
    private const string GameId = "qk2oug9ikob2a1hl";
    private const string DumaisId = "lx8fhakk17z85naw";
    private const string Corrupted = "Ma��ka Dumais";
    private const string Corrected = "Maïka Dumais";

    private static async Task<SiteHarness> StartWithFinalAsync(PostgresFixture postgres)
    {
        var site = await SiteHarness.StartAsync(postgres);
        await site.IngestGamesIndexAsync(GamesSnapshot);
        await site.IngestBoxscoreAsync(FinalBoxscore);
        return site;
    }

    [Fact]
    public async Task PlayerPage_ShowsTheCorrectedName_AndNoReplacementCharacters()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = WebUtility.HtmlDecode(await site.GetPageAsync($"/players/{DumaisId}"));

        Assert.Contains($"<h1>{Corrected}</h1>", html);
        // Title and OG tags render the name too, and are the surfaces most easily missed.
        Assert.Contains($"<title>{Corrected} — WPBL stats</title>", html);
        Assert.Contains($"content=\"{Corrected}'s WPBL season stats", html);
        Assert.DoesNotContain('�', html);
    }

    [Fact]
    public async Task BoxscorePage_CorrectsTheNameInStatTablesAndPlayNarratives()
    {
        await using var site = await StartWithFinalAsync(postgres);

        var html = WebUtility.HtmlDecode(await site.GetPageAsync($"/games/{GameId}"));

        // The pitching line links her player page under the corrected name...
        Assert.Contains($"<a href=\"/players/{DumaisId}\">{Corrected}</a>", html);
        // ...and so does the prose the provider composed around the corrupted string.
        Assert.Contains($"{Corrected} flied out to rf", html);
        Assert.Contains($"Molly Paddison pinch hit for {Corrected}.", html);
        Assert.DoesNotContain('�', html);
    }

    [Fact]
    public async Task CorrectingTheDisplayName_LeavesPlayToRosterNameMatchingIntact()
    {
        // Plays carry no player ids, so derivation joins them to the roster on the provider's
        // name string. Correcting only at render keeps both sides of that join corrupted and
        // therefore equal — a derived season line proves the join still resolved.
        await using var site = await StartWithFinalAsync(postgres);

        var html = await site.GetPageAsync($"/players/{DumaisId}");

        var season = HtmlAssert.Table(html, "data-season-pitching");
        Assert.Equal(["1", "2.1", "4", "0", "0", "1", "0", "0.00", "2.14"], HtmlAssert.Cells(season));
    }

    [Fact]
    public void Corrections_KeyOnProviderId_AndLeaveEveryoneElseAlone()
    {
        Assert.Equal(Corrected, PlayerNameCorrections.Name(DumaisId, Corrupted));
        Assert.Equal("Amanda Gianelloni",
            PlayerNameCorrections.Name("v3d0akr1chosb9hc", "Amanda Gianelloni"));
    }

    [Fact]
    public void ProseCorrection_TouchesOnlyTextCarryingACorruptedName()
    {
        Assert.Equal($"{Corrected} to p for Raine Padgham.",
            PlayerNameCorrections.InText($"{Corrupted} to p for Raine Padgham."));

        const string clean = "Amanda Gianelloni struck out swinging (1-2 KFBS).";
        Assert.Same(clean, PlayerNameCorrections.InText(clean));
    }
}
