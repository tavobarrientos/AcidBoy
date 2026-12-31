using System.Globalization;

namespace AcidBoy.Online;

/// <summary>How friends, matches and records read in both apps' menus, from this player's side.</summary>
internal static class OnlineText
{
    /// <summary>"1 player", "3 players", "2 matches".</summary>
    public static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    /// <summary>At most <paramref name="length"/> characters, ending in "..." when cut (never in half an emoji).</summary>
    public static string Shorten(string text, int length)
    {
        if (text.Length <= length) return text;
        int end = length - 3;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + "...";
    }

    // ------------------------------------------------------------------ friends

    /// <summary>Requests waiting for an answer, or how many friends are online.</summary>
    public static string FriendsSummary(IEnumerable<FriendDto> friends)
    {
        int requests = 0, online = 0;
        foreach (var friend in friends)
        {
            if (friend.Status == FriendshipStatus.Pending && friend.Incoming) requests++;
            else if (friend.Status == FriendshipStatus.Accepted && friend.Presence != PresenceStatus.Offline) online++;
        }
        return requests > 0 ? Count(requests, "request", "requests") : $"{online} online";
    }

    /// <summary>Requests to answer first, then friends (online ones first), then requests sent.</summary>
    public static IOrderedEnumerable<FriendDto> InOrder(IEnumerable<FriendDto> friends) => friends
        .OrderBy(f => f.Status == FriendshipStatus.Pending && f.Incoming ? 0 : f.Status == FriendshipStatus.Accepted ? 1 : 2)
        .ThenBy(f => f.Presence == PresenceStatus.Offline ? 1 : 0)
        .ThenBy(f => f.Account.DisplayName, StringComparer.CurrentCultureIgnoreCase);

    public static string Status(FriendDto friend) => friend.Status == FriendshipStatus.Pending
        ? (friend.Incoming ? "Wants to be friends" : "Request sent")
        : friend.Presence switch { PresenceStatus.Online => "Online", PresenceStatus.InMatch => "Linked", _ => "Offline" };

    // ------------------------------------------------------------------ matches

    /// <summary>The game a match was played in, by the results' game key when it has one.</summary>
    public static string GameName(MatchSummaryDto match) =>
        match.GameKey is { } key ? GameKeys.NameOf(key) : match.GameTitle.Length > 0 ? match.GameTitle : "no game";

    /// <summary>Who won, from this player's side.</summary>
    public static string Outcome(MatchSummaryDto match) => match.Outcome switch
    {
        MatchOutcome.Won => "You won",
        MatchOutcome.Lost => "You lost",
        MatchOutcome.Draw => "Draw",
        _ => match.Results.Count > 0 ? "No verified winner" : "No winner recorded",
    };

    /// <summary>"3-1", or empty when nothing was decided.</summary>
    public static string Score(MatchSummaryDto match) =>
        match.Outcome == MatchOutcome.Undecided && match.Wins + match.Losses + match.Draws == 0 ? "" : $"{match.Wins}-{match.Losses}";

    public static string Started(MatchSummaryDto match) =>
        match.StartedAt.ToLocalTime().ToString("MMM d HH:mm", CultureInfo.InvariantCulture);

    public static string Duration(MatchSummaryDto match)
    {
        if (match.EndedAt is not { } ended) return "in progress";
        var length = ended - match.StartedAt;
        return length.TotalHours >= 1 ? $"{(int)length.TotalHours}h {length.Minutes:D2}m" : $"{length.Minutes}m {length.Seconds:D2}s";
    }

    /// <summary>How the link ended.</summary>
    public static string Ending(MatchSummaryDto match) => match.EndReason switch
    {
        null => "Still linked",
        MatchEndReason.Clean => "Ended normally",
        MatchEndReason.Disconnect => "A connection dropped",
        MatchEndReason.Timeout => "Ended after a long pause",
        MatchEndReason.NeverConnected => "The link never connected",
        MatchEndReason.Moderated => "Ended by a moderator",
        _ => "Ended by a server problem",
    };

    /// <summary>How the link ended and, when the server knows, who ended it.</summary>
    public static string Ending(MatchDetailDto detail, Guid? me) => detail.EndedBy is { } by && detail.Summary.EndReason is not null
        ? $"{Ending(detail.Summary)} ({(by.Id == me ? "you" : by.DisplayName)})" : Ending(detail.Summary);

    // ------------------------------------------------------------------ records

    public static string Tally(int wins, int losses, int draws) => $"{wins}W {losses}L {draws}D";

    /// <summary>"4 matches, rounds 9-5, last played Dec 21".</summary>
    public static string Details(PlayerRecordDto record) =>
        $"{Count(record.Wins + record.Losses + record.Draws, "match", "matches")}, rounds {record.RoundsWon}-{record.RoundsLost}, "
        + $"last played {record.LastPlayedAt.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture)}";
}
