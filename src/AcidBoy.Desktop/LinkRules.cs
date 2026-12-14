using AcidBoy.Core;

namespace AcidBoy.Desktop;

/// <summary>
/// Which games may use the link cable, and how. Both consoles have a link port: Game Boy games link with Game Boy
/// games and Game Boy Advance games with Game Boy Advance games, in this window or over the network. AcidBoy Online
/// (the lobby, challenges and the relay) stays Game Boy only for now. A null family means no game is loaded.
/// </summary>
internal static class LinkRules
{
    public const string OnlineGameBoyOnly = "AcidBoy Online works with Game Boy games only for now";

    /// <summary>The link cable (in this window, host or join) can be used: no game yet, or a console with a link port.</summary>
    public static bool CableAllowed(ConsoleFamily? family) => family is null or ConsoleFamily.GameBoy or ConsoleFamily.GameBoyAdvance;

    /// <summary>The game can be shown to the lobby and play online matches: no game yet, or a Game Boy game.</summary>
    public static bool OnlineAllowed(ConsoleFamily? family) => family is null or ConsoleFamily.GameBoy;

    /// <summary>Why a second game can't be linked with the running one in this window, or null when it can.</summary>
    public static string? PartnerProblem(ConsoleFamily game, ConsoleFamily partner) =>
        game == partner ? null : $"A {Name(game)} game links only with another {Name(game)} game, not a {Name(partner)} one";

    /// <summary>
    /// A plugged-in cable stays plugged in when another game loads only if it is for the same console (the partner
    /// still plays the old console's game) or no game was loaded before, and an online match only if the new game can
    /// play online.
    /// </summary>
    public static bool LinkSurvivesLoad(ConsoleFamily? before, ConsoleFamily after, bool online) =>
        CableAllowed(after) && (before is null || before == after) && (!online || OnlineAllowed(after));

    public static string Name(ConsoleFamily family) => family switch
    {
        ConsoleFamily.GameBoy => "Game Boy",
        ConsoleFamily.GameBoyAdvance => "Game Boy Advance",
        _ => family.ToString(),
    };
}
