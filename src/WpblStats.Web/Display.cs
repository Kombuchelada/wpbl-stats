using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using WpblStats.Core.Curation;
using WpblStats.Core.Derived;
using WpblStats.Core.Domain;

namespace WpblStats.Web;

/// <summary>Display-text fallbacks shared by the reference pages.</summary>
public static class Display
{
    /// <summary>Conventional three-decimal rate stat: .300, 1.000; "—" when undefined.</summary>
    public static string Rate3(double? value) =>
        value?.ToString("#.000", CultureInfo.InvariantCulture) ?? "—";

    /// <summary>Conventional two-decimal rate stat: 2.45, 0.00; "—" when undefined.</summary>
    public static string Fixed2(double? value) =>
        value?.ToString("0.00", CultureInfo.InvariantCulture) ?? "—";

    // Names can be blank upstream; fall back to the provider id rather than hiding the row.
    public static string TeamLabel(Team? team) =>
        team is null || team.Name.Length == 0 ? team?.ProviderId ?? "(unknown)" : team.Name;

    /// <summary>
    /// A club's logo at the one size this site shows it. The league's payload links the
    /// 300px rendition and the biggest slot here is 48px, so the CDN is asked for 96 —
    /// twice the slot for a retina screen, one URL for every placement so a page fetches
    /// one file per club however many times its mark appears (issue #74).
    /// </summary>
    /// <remarks>
    /// <c>i0.wp.com</c> is a resizing proxy, and the query is the published one with its
    /// size changed — <c>fit</c> rather than the <c>resize</c> their <c>srcset</c> uses,
    /// because <c>fit</c> scales a mark inside the box where <c>resize</c> crops it to the
    /// box. Every logo is square today; the day one is not, cropping it here would happen
    /// before the browser's <c>object-fit</c> could save it. Anywhere else, the URL is
    /// served as published: the params mean nothing off that host, and inventing a query
    /// for a URL we do not understand is how a working logo becomes a 404.
    /// </remarks>
    public static string TeamCrestUrl(Team team)
    {
        const string photonHost = "https://i0.wp.com/";
        if (!team.LogoUrl.StartsWith(photonHost, StringComparison.Ordinal))
            return team.LogoUrl;

        var query = team.LogoUrl.IndexOf('?');
        var asset = query < 0 ? team.LogoUrl : team.LogoUrl[..query];
        return $"{asset}?fit={CrestPixels}%2C{CrestPixels}&quality=80&ssl=1";
    }

    /// <summary>
    /// The rendition asked of the CDN above, and the <c>width</c>/<c>height</c> the markup
    /// reserves for it — one number, because a mismatch is a layout shift nothing tests.
    /// </summary>
    public const int CrestPixels = 96;

    /// <summary>
    /// The scoreboard plate's inline style: the club's league-published primary colour
    /// (api-recon caveat 35) as a custom property, which is data off the team record and
    /// not a stylesheet value. Only a strict <c>#rrggbb</c> is let into a style attribute
    /// — the field is the league's and open — and null (no attribute at all) leaves the
    /// shared <c>--crest-bg</c> fallback in charge.
    /// </summary>
    public static string? TeamPlate(Team? team) =>
        team is { PrimaryColor: { Length: 7 } color } && color[0] == '#'
            && color.Skip(1).All(Uri.IsHexDigit)
            ? $"--team-plate: {color}"
            : null;

    // Every player name the site renders comes through here — headings, tables, page titles
    // and OG tags alike — which is what makes both naming authorities below total.
    //
    // The league's own record wins when there is one: it is published by the people who
    // sign the players, joined on the provider's id, and it is right where the feed is
    // wrong twice over (mojibake, and plain misspellings — docs/api-recon.md caveats 7 and
    // 17). The curated corrections stay as the fallback for a player the league's
    // directory has no record of, or has not been captured for yet.
    public static string PlayerLabel(Player player) =>
        player.LeagueName.Length > 0
            ? player.LeagueName
            : player.Name.Length == 0
                ? player.ProviderId
                : PlayerNameCorrections.Name(player.ProviderId, player.Name);

    /// <summary>
    /// Where a player's page is: her canonical page (<see cref="Player.CanonicalProviderId"/>,
    /// issue #227), whichever of her ids the line in hand was recorded under. A link built
    /// from <see cref="Player.ProviderId"/> instead is a link to an alias, which is one
    /// redirect away from her page at best.
    /// </summary>
    public static string PlayerPath(Player player) => "/players/" + player.CanonicalProviderId;

    /// <summary>
    /// Where a club's page is: its canonical page (<see cref="Team.CanonicalProviderId"/>,
    /// issue #235), whichever of its rows — the regular season's or the postseason's — the
    /// game or line in hand names. <see cref="PlayerPath"/>'s rule, for a club.
    /// </summary>
    public static string TeamPath(Team team) => "/teams/" + team.CanonicalProviderId;

    /// <summary>
    /// Age in completed years on a given day — the birthday having passed decides it, so
    /// this is a subtraction and a comparison, never a division.
    /// </summary>
    public static int Age(DateOnly birthdate, DateOnly asOf)
    {
        var age = asOf.Year - birthdate.Year;
        return asOf < birthdate.AddYears(age) ? age - 1 : age;
    }

    /// <summary>
    /// Where a stadium is, as much of it as the league recorded. The street address when
    /// there is one — it already ends in the city, state and postcode, so pairing it with
    /// the separate city/state fields would say Springfield twice — and those fields alone
    /// when there is not. Same rule as <see cref="HometownLabel"/>: a stray comma reads
    /// worse than a short line.
    /// </summary>
    public static string VenueLocation(Venue venue) =>
        venue.Address.Length > 0
            ? venue.Address
            : string.Join(", ", new[] { venue.City, venue.State }.Where(part => part.Length > 0));

    /// <summary>
    /// Where she is from, as much of it as the league recorded: city, state and country
    /// are each missing for some players, and a stray comma reads worse than a short line.
    /// </summary>
    public static string HometownLabel(Player player) =>
        string.Join(", ",
            new[] { player.HometownCity, player.HometownState, player.HometownCountry }
                .Where(part => part.Length > 0));

    /// <summary>
    /// Prose the provider wrote around player names — play narratives, quarantine reasons.
    /// Names inside it are corrected too; unlike a player row there is no id to key on, so
    /// the correction matches the corrupted string itself.
    /// </summary>
    public static string Prose(string providerText) => PlayerNameCorrections.InText(providerText);

    /// <summary>
    /// A game's start as UTC, which is the only zone a server render can know: pages are
    /// output-cached on the data version, so one rendering serves every visitor
    /// (issue #63). The visitor's own zone is applied in the browser, over the instant
    /// the <c>GameTime</c> component ships alongside this text.
    ///
    /// Normalised rather than formatted as-is: the label says "UTC", so a value that
    /// arrived on some other offset has to be moved onto that one first.
    ///
    /// A 12-hour clock, zero-padded: the hour keeps its width so a schedule column stays
    /// aligned down the page the way the yyyy-MM-dd before it does, and the same shape is
    /// what <c>wwwroot/js/localtime.js</c> reassembles once the visitor's zone is known.
    /// </summary>
    public static string StartLabel(DateTimeOffset? scheduledStart) =>
        scheduledStart?.UtcDateTime.ToString("yyyy-MM-dd hh:mm tt 'UTC'", CultureInfo.InvariantCulture)
            ?? "TBD";

    /// <summary>
    /// A fielding position as a scorecard prints it — "p/cf" reads P/CF. The provider
    /// sends them lowercase and <see cref="BattingLine.Position"/> keeps that string
    /// verbatim, so the casing is applied here where it is read rather than where it is
    /// stored. Invariant: these are abbreviations, not words in anybody's locale.
    /// </summary>
    public static string PositionLabel(string position) => position.ToUpperInvariant();

    public static string HalfInningLabel(InningHalf half, int inning) =>
        $"{(half == InningHalf.Top ? "Top" : "Bottom")} {Ordinal(inning)}";

    /// <summary>
    /// A count of games, spelled out at one — "one game", "3 games". Shared because two
    /// surfaces now say how many games something is short of, and a footer that counts in
    /// words while a season line counts in digits reads as two different claims.
    /// </summary>
    public static string Games(int count) => count == 1 ? "one game" : $"{count} games";

    /// <summary>
    /// A game's status wherever the site says it. A finished game is "Final", full stop —
    /// whatever the provider hung off the end of it. Anything else is their string as it
    /// arrived, because a live game's "In Progress - Top of 3rd" is the whole point of
    /// saying the status at all.
    /// </summary>
    /// <remarks>
    /// The suffixes are the provider's own working notes, and it revises them. Going final
    /// rolls its clock one inning past the last out, so three of this season's games read
    /// "Final - 8 innings" having played seven (api-recon caveat 39) — and it will not hold
    /// even the true ones still, alternating that label with a bare "Final" from snapshot to
    /// snapshot. "Final - Weather Delay" does the same over a longer span: game
    /// 8alsgvzc90ypwphl carried it for six days and was then corrected to plain "Final"
    /// (caveat 32). So what a suffix says is partly a function of when the page was
    /// rendered, which is not a thing to put in front of a reader.
    ///
    /// A schedule could not adjudicate one even if it wanted to — it has no play-by-play
    /// loaded, and the rolled-clock game and the one that genuinely went to extras arrive as
    /// identical strings. A boxscore could, having the plays right there, and still does not:
    /// its linescore is already the better answer to "how long did this go", eight columns
    /// wide and checkable against the plays under it (issue #145). A word repeating that is
    /// at best redundant, and this provider's word is not reliably even that.
    /// </remarks>
    public static string StatusLabel(string status) =>
        GameStatus.IsFinal(status) ? "Final" : status;

    /// <summary>
    /// Whether a schedule row opens a phase the row above it was not in, which is where
    /// the <c>PhaseDivider</c> goes (ADR-0012, #216).
    /// </summary>
    /// <remarks>
    /// The first row never opens one: a divider above everything is a heading for the
    /// whole table and not a break in it, and a schedule holding only postseason games is
    /// a club eliminated before the boundary or an archive read from the middle, neither
    /// of which is a boundary a reader is looking at.
    /// <para>
    /// Stated as "differs from the row above" rather than "is the postseason" so that the
    /// exhibition ADR-0012 declared and nobody has scheduled divides when one is finally
    /// played — including a mid-season one, after which the regular season resumes and
    /// gets a break of its own. Both schedules are ordered by scheduled start, so the
    /// phases a season is actually played in come out contiguous.
    /// </para>
    /// </remarks>
    public static bool OpensAPhase(IReadOnlyList<Game> games, int index) =>
        index > 0 && games[index].Phase != games[index - 1].Phase;

    /// <summary>
    /// What a stat section's heading calls a phase — "Season batting", "Postseason
    /// batting". The regular season is "Season" and not "Regular season" because it is what
    /// the site has always called it and what the glossary's <b>Phase</b> entry contrasts a
    /// postseason line against: "a line beside her season".
    /// </summary>
    /// <remarks>
    /// Here rather than on either component because the player's three families and the
    /// club's two both head their sections with it, and two copies of a one-word decision
    /// is how the two sections come to disagree about what September is called. It is
    /// deliberately not what <c>PhaseDivider</c> says: there the word is the whole label
    /// rather than a qualifier on a family, and a schedule reading "Season" over a run of
    /// games would be naming the year instead of the part of it — that component says why,
    /// beside the exception.
    /// </remarks>
    public static string PhaseWord(GamePhase phase) =>
        phase == GamePhase.RegularSeason ? "Season" : phase.ToString();

    /// <summary>
    /// The same word in a <c>data-*</c> hook — hooks are for tests and classes are for
    /// styling, and nothing may be styled off one (docs/agents/styling.md).
    /// </summary>
    /// <remarks>
    /// <c>Exhibition</c> is spelled here rather than thrown on: ADR-0012 declares the member
    /// ahead of anything that reads it, and the league scheduling one should be a heading
    /// rather than a 500.
    /// </remarks>
    public static string PhaseSlug(GamePhase phase) => PhaseWord(phase).ToLowerInvariant();

    /// <summary>"vs X" when the given team hosted, "at X" on the road.</summary>
    public static string OpponentLabel(Game game, int teamId) =>
        teamId == game.HomeTeamId
            ? $"vs {TeamLabel(game.AwayTeam)}"
            : $"at {TeamLabel(game.HomeTeam)}";

    /// <summary>
    /// Which of a player's two lines something is about, in the glossary's own word
    /// (CONTEXT.md, "Stat family").
    /// </summary>
    public static string FamilyLabel(StatFamily family) =>
        family == StatFamily.Batting ? "batting" : "pitching";

    /// <summary>
    /// Where the page notice sends a reader: the section for the one game that explains it,
    /// or the list when several do. Shared rather than inlined at its one call site because
    /// the deep link would fail silently if it stopped matching <c>/quarantine</c>'s
    /// section ids — the page would simply open at the top — and because
    /// <c>LinkPolicyTests</c> is written against this one place.
    /// </summary>
    public static string QuarantineHref(IReadOnlyList<Game> games) =>
        games.Count == 1 ? $"/quarantine#{games[0].ProviderId}" : "/quarantine";

    /// <summary>A stat-table cell; bold marks a league lead, Baseball-Reference style.</summary>
    public static MarkupString StatCell(string text, bool isLeagueLead) =>
        new(isLeagueLead
            ? $"<strong data-league-lead>{WebUtility.HtmlEncode(text)}</strong>"
            : WebUtility.HtmlEncode(text));

    private static string Ordinal(int number) => number switch
    {
        _ when number % 100 is 11 or 12 or 13 => $"{number}th",
        _ when number % 10 == 1 => $"{number}st",
        _ when number % 10 == 2 => $"{number}nd",
        _ when number % 10 == 3 => $"{number}rd",
        _ => $"{number}th",
    };
}
