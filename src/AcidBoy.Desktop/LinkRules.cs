using AcidBoy.Core;
using AcidBoy.Online;

namespace AcidBoy.Desktop;

/// <summary>
/// Which games may use the link cable, and how. Both consoles have a link port: Game Boy games link with Game Boy
/// games and Game Boy Advance games with Game Boy Advance games, in this window or over the network. AcidBoy Online
/// (the lobby, challenges and the relay) takes both; its Game Boy Advance links are always mirrored, so both players
/// need the same game. A null family means no game is loaded.
/// </summary>
internal static class LinkRules
{
    public const string OnlineGameBoyOnly = "AcidBoy Online works with Game Boy games only for now";

    /// <summary>Why two different games can't play an online Game Boy Advance match.</summary>
    public const string OnlineSameGame = "Game Boy Advance games link online only with the same game";

    /// <summary>The link cable (in this window, host or join) can be used: no game yet, or a console with a link port.</summary>
    public static bool CableAllowed(ConsoleFamily? family) => family is null or ConsoleFamily.GameBoy or ConsoleFamily.GameBoyAdvance;

    /// <summary>The game can be shown to the lobby and play online matches: no game yet, or a console with a link port.</summary>
    public static bool OnlineAllowed(ConsoleFamily? family) => CableAllowed(family);

    /// <summary>
    /// Why this game can't play an online match with another player's game, or null when it can (as far as this side
    /// can tell: the lobby's <see cref="GameInfo"/> has no console). A Game Boy Advance game needs the same ROM on the
    /// other side, because online GBA links are mirrored; a player with no game, or another game, can't join it.
    /// </summary>
    public static string? OnlineGameProblem(ConsoleFamily? ownFamily, string? ownSha1, GameInfo? theirGame) =>
        ownFamily != ConsoleFamily.GameBoyAdvance
        || (ownSha1 is not null && theirGame?.Sha1 is { } theirs && string.Equals(ownSha1, theirs, StringComparison.OrdinalIgnoreCase))
            ? null
            : OnlineSameGame;

    /// <summary>Why a second game can't be linked with the running one in this window, or null when it can.</summary>
    public static string? PartnerProblem(ConsoleFamily game, ConsoleFamily partner) =>
        game == partner ? null : $"A {Name(game)} game links only with another {Name(game)} game, not a {Name(partner)} one";

    /// <summary>
    /// A plugged-in cable stays plugged in when another game loads only if it is for the same console (the partner
    /// still plays the old console's game) or no game was loaded before. An online match goes on only with a Game Boy
    /// game: a Game Boy Advance match is mirrored and needs the game both players started with.
    /// </summary>
    public static bool LinkSurvivesLoad(ConsoleFamily? before, ConsoleFamily after, bool online) =>
        CableAllowed(after) && (before is null || before == after) && (!online || after == ConsoleFamily.GameBoy);

    public static string Name(ConsoleFamily family) => family switch
    {
        ConsoleFamily.GameBoy => "Game Boy",
        ConsoleFamily.GameBoyAdvance => "Game Boy Advance",
        _ => family.ToString(),
    };
}
