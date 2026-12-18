using AcidBoy.Core;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Game.Online;

/// <summary>
/// Which lobby games can link with this one: the phone's copy of the desktop's <c>LinkRules.OnlineGameProblem</c>.
/// Online GBA links are always mirrored, and a mirrored link needs the same game on both sides.
/// </summary>
internal static class OnlineGames
{
    /// <summary>Why a challenge with that player can't link (the same text as the desktop's).</summary>
    public const string SameGame = "Game Boy Advance games link online only with the same game";

    /// <summary>
    /// Null when this game can link with <paramref name="theirs"/>, otherwise why not. A Game Boy game never has a
    /// problem here (a GBA player's side refuses it).
    /// </summary>
    public static string? Problem(ConsoleFamily family, byte[]? sha1, GameInfo? theirs)
    {
        if (family != ConsoleFamily.GameBoyAdvance) return null;
        if (sha1 is null || theirs?.Sha1 is not { } other) return SameGame;
        return string.Equals(Convert.ToHexStringLower(sha1), other, StringComparison.OrdinalIgnoreCase) ? null : SameGame;
    }
}
