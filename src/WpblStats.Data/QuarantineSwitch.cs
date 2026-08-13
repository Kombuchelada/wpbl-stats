using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using WpblStats.Core.Curation;

namespace WpblStats.Data;

/// <summary>One game currently holding stat lines back, as the switch reports it.</summary>
public readonly record struct QuarantinedGame(string ProviderId, string Cause);

/// <summary>
/// Told when the set of quarantined games changes, so somebody hears about it the same
/// day rather than on the site's footer whenever they next look (issue #103).
/// </summary>
public interface IQuarantineSwitch
{
    /// <summary>
    /// Reports the current state — every game holding lines back, or none. A whole state
    /// rather than the one game that changed, because a switch carries a condition: with
    /// two games quarantined and one lifting, it has to stay red and say which game it is
    /// still red about.
    /// </summary>
    /// <returns>
    /// Whether the report reached the switch — true when there is no switch to reach, so a
    /// caller that retries does not retry for ever against an unconfigured one. Callers on
    /// the ingest path ignore it: a snapshot is never worth a ping.
    /// </returns>
    Task<bool> ReportAsync(IReadOnlyList<QuarantinedGame> quarantined, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the current state out of the database, so both callers ask the same question of
/// the same place rather than each assembling a list.
/// </summary>
public static class QuarantineState
{
    public static async Task<IReadOnlyList<QuarantinedGame>> CurrentAsync(
        WpblDbContext db, CancellationToken cancellationToken = default)
    {
        // The same in-memory filter /quarantine and the footer notice use: the season is
        // ~32 games, and a list-count predicate is not worth teaching the provider.
        var games = await db.Games.AsNoTracking()
            .Select(g => new { g.ProviderId, g.QuarantineReasons })
            .ToListAsync(cancellationToken);

        return games
            .Where(g => g.QuarantineReasons.Count > 0)
            .Select(g => new QuarantinedGame(
                g.ProviderId, QuarantineCauses.Explain(g.ProviderId, g.QuarantineReasons)))
            .ToList();
    }
}

/// <summary>
/// The healthchecks.io switch for quarantine. It is the second watcher with something to
/// *say* rather than only to fall silent (deploy/MONITORING.md), and the only one that
/// lives inside the thing it watches: the transition into quarantine is a fact only the
/// ingestor holds, and silence here is already covered by capture's dead-man's switch and
/// the nightly reconciliation sweep.
///
/// Every report states the whole current set rather than the one game that changed, so the
/// switch always describes the condition it is red about.
///
/// <para>
/// <b>The trap this class exists to avoid.</b> healthchecks.io notifies on a change of
/// status, not on a ping — so a second <c>/fail</c> while the check is already down mails
/// nobody. Left there, one game quarantining on Monday would silence every game that
/// quarantined after it: the ping body would name them, and nobody would receive the body.
/// So when this process sees a game join a set that already had one in it, the switch is
/// re-armed — pinged green, then red again — which costs a pair of emails and makes the
/// second game as loud as the first. A set that only shrinks re-pings <c>/fail</c> plainly:
/// still red, nothing new to say.
/// </para>
/// </summary>
public sealed class QuarantineSwitch(
    HttpClient http, IConfiguration configuration, ILogger<QuarantineSwitch> logger) : IQuarantineSwitch
{
    private readonly SemaphoreSlim _reporting = new(1, 1);

    /// <summary>
    /// What this process last told the switch, and null until it has told it anything.
    /// In-process on purpose: the question it answers is "did a game arrive while somebody
    /// was already being alerted", and a restart genuinely does not know. Null therefore
    /// never re-arms, which is what keeps a deploy during a live quarantine silent.
    /// </summary>
    private HashSet<string>? _reported;

    /// <summary>
    /// Unset (the default) means no ping, the way <c>Capture__HeartbeatUrl</c> and the
    /// shell switches in <c>scripts/archive-lib.sh</c> treat theirs: a local run and every
    /// test has nobody watching it, and must reach no network to prove it.
    /// </summary>
    private string? Url => configuration["Monitoring:QuarantineSwitchUrl"] is { Length: > 0 } url ? url : null;

    public async Task<bool> ReportAsync(
        IReadOnlyList<QuarantinedGame> quarantined, CancellationToken cancellationToken = default)
    {
        if (Url is not { } url)
            return true;

        // Serialised so two reports cannot interleave a re-arm's green with the other's
        // red and leave the switch showing the wrong state. Ingest is sequential today;
        // this costs nothing and stops that from being load-bearing.
        await _reporting.WaitAsync(cancellationToken);
        try
        {
            var current = quarantined.Select(g => g.ProviderId).ToHashSet(StringComparer.Ordinal);
            var joined = _reported is not null && current.Any(id => !_reported.Contains(id));

            var root = url.TrimEnd('/');
            if (quarantined.Count == 0)
                return Remember(current, await PingAsync(root, Body(quarantined), cancellationToken));

            if (joined)
                await PingAsync(root, ReArmBody(quarantined), cancellationToken);

            return Remember(current, await PingAsync($"{root}/fail", Body(quarantined), cancellationToken));
        }
        finally
        {
            _reporting.Release();
        }
    }

    /// <summary>
    /// Records what the switch was successfully told, and only that: a report that did not
    /// land leaves the remembered set alone, so the game it failed to name still counts as
    /// having joined next time and re-arms the switch rather than slipping past it.
    /// </summary>
    private bool Remember(HashSet<string> current, bool landed)
    {
        if (landed)
            _reported = current;

        return landed;
    }

    private async Task<bool> PingAsync(string target, string body, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.PostAsync(target, new StringContent(body), cancellationToken);
            if (!response.IsSuccessStatusCode)
                logger.LogError("Quarantine switch ping returned HTTP {Status}", (int)response.StatusCode);

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // A missed ping is a false alarm; an ingest that threw over one is a lost
            // snapshot. Same trade as Capture's Heartbeat.
            //
            // Logged as an error rather than a warning because nothing else can catch it:
            // this switch is deliberately given no schedule, so a URL that is wrong — a
            // pasted view URL, a stray character — fails silently for the life of the box
            // and no gap-based alarm ever notices. The error log is the only signal there
            // is (ADR-0003), so it goes in the error log.
            logger.LogError(ex, "Quarantine switch ping failed");
            return false;
        }
    }

    /// <summary>
    /// What healthchecks.io quotes in the notification email. Named games with their
    /// causes and their links, in the shape <c>scripts/reconciliation-check.sh</c>
    /// already uses, so the two alerts about the same subject read alike.
    /// </summary>
    /// <summary>
    /// The body of a re-arm's green ping, which is an "is UP" email somebody will read
    /// seconds before the "is DOWN" that follows it. It says why, so the pair reads as one
    /// event rather than as a switch that flapped.
    /// </summary>
    private static string ReArmBody(IReadOnlyList<QuarantinedGame> quarantined) =>
        $"Clearing to report a new quarantine — {quarantined.Count} games are now holding stat " +
        "lines back, and the alert that follows this one names them. Nothing has been resolved.";

    private static string Body(IReadOnlyList<QuarantinedGame> quarantined)
    {
        if (quarantined.Count == 0)
            return "No quarantined games.";

        var games = string.Join("\n", quarantined.Select(g =>
            $"{g.ProviderId} — {g.Cause} https://wpblstats.com/games/{g.ProviderId}"));

        var count = quarantined.Count == 1 ? "1 game is" : $"{quarantined.Count} games are";
        return $"""
                {count} holding stat lines back from season totals and leaderboards:

                {games}

                See https://wpblstats.com/quarantine
                """;
    }
}
