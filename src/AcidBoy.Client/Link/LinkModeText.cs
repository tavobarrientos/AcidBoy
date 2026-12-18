using AcidBoy.Core;

namespace AcidBoy.Client.Link;

/// <summary>How both apps name a network link's mode in their link status.</summary>
public static class LinkModeText
{
    /// <summary>
    /// "Fast link, input delay N frames" for a mirrored link, "Starting fast link... N%" while its session starts (no
    /// input delay yet; <paramref name="progress"/> from 0 to 1), "Classic link" otherwise.
    /// </summary>
    public static string Describe(LinkMode mode, int inputDelay, double progress = 0) => mode switch
    {
        LinkMode.Mirrored when inputDelay <= 0 => $"Starting fast link... {(int)(Math.Clamp(progress, 0, 1) * 100)}%",
        LinkMode.Mirrored when inputDelay == 1 => "Fast link, input delay 1 frame",
        LinkMode.Mirrored => $"Fast link, input delay {inputDelay} frames",
        _ => "Classic link",
    };

    /// <summary>
    /// The mode of a link that finished its handshake, for Game Boy Advance games (the only ones a link can mirror),
    /// or null: Game Boy links keep their status as it was. A GBA link that <paramref name="requiresMirroring"/> is never
    /// classic: until its session starts it is "Starting fast link...".
    /// </summary>
    public static string? For(ConsoleFamily? family, LinkMode mode, int inputDelay, bool linked, double progress = 0,
        bool requiresMirroring = false) =>
        !linked || family != ConsoleFamily.GameBoyAdvance && mode != LinkMode.Mirrored ? null
        : requiresMirroring && family == ConsoleFamily.GameBoyAdvance ? Describe(LinkMode.Mirrored, inputDelay, progress)
        : Describe(mode, inputDelay, progress);

    /// <summary>
    /// <see cref="For(ConsoleFamily?, LinkMode, int, bool, double, bool)"/> for a network link. Why a link closed is its
    /// <see cref="NetworkLink.Error"/> (such as <see cref="NetworkLink.NeedsSameGame"/> or
    /// <see cref="NetworkLink.MirrorDeclined"/>), already worded for the player.
    /// </summary>
    public static string? For(NetworkLink link) =>
        For(link.Family, link.Mode, link.InputDelay, link is { State: LinkState.Connected, PeerTitle: not null }, link.MirrorStartProgress,
            link.RequireMirroring);
}
