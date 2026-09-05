namespace WpblStats.Core.Domain;

/// <summary>
/// How the league's own game records met the games the stats feed has produced, as of the
/// last reading of them: how many records the collection held, and how many of those named
/// no game this site could find. A single row, like <see cref="DataVersion"/> — the
/// collection is captured and ingested whole, so the answer is a fact about that reading of
/// it and there is nothing per-game to hang it on.
/// </summary>
/// <remarks>
/// It is stored rather than logged because the number is only worth anything by comparison
/// with the last one, and a log line is not somewhere anybody looks (ADR-0012, issue #210).
/// <para>
/// A record that joins to nothing is ordinarily nothing wrong. <c>stats_game_id</c> is the
/// strong join and the league fills it in only once a game has gone final (api-recon caveat
/// 2); before that a record is matched on its date and its two teams, and a fixture the
/// league has posted but not finished scheduling carries none of the three. The eleven
/// postseason fixtures posted in August are exactly that shape — <c>Playoffs Game 1</c> has
/// a date and nothing else — so they will sit here unmatched for weeks and mean nothing.
/// What this exists for is the twelfth: eleven expected misses in a log line are
/// indistinguishable from twelve, and the twelfth is the join having broken on a game that
/// should have matched. Hence a count on a page and not an alarm.
/// </para>
/// </remarks>
public class LeagueGameJoin
{
    public int Id { get; set; }

    /// <summary>How many game records the league's collection held when it was last read.</summary>
    public int Records { get; set; }

    /// <summary>How many of them named no game the feed has produced.</summary>
    public int Unmatched { get; set; }
}
