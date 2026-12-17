using AcidBoy.Core;

namespace AcidBoy.Client.Link;

/// <summary>How both apps name a network link's mode in their link status.</summary>
public static class LinkModeText
{
    /// <summary>"Fast link, input delay N frames" for a mirrored link, "Classic link" otherwise.</summary>
    public static string Describe(LinkMode mode, int inputDelay) => mode switch
    {
        LinkMode.Mirrored when inputDelay == 1 => "Fast link, input delay 1 frame",
        LinkMode.Mirrored => $"Fast link, input delay {inputDelay} frames",
        _ => "Classic link",
    };

    /// <summary>
    /// The mode of a link that finished its handshake, for Game Boy Advance games (the only ones a link can mirror),
    /// or null: Game Boy links keep their status as it was.
    /// </summary>
    public static string? For(ConsoleFamily? family, LinkMode mode, int inputDelay, bool linked) =>
        linked && (family == ConsoleFamily.GameBoyAdvance || mode == LinkMode.Mirrored) ? Describe(mode, inputDelay) : null;

    /// <summary><see cref="For(ConsoleFamily?, LinkMode, int, bool)"/> for a network link.</summary>
    public static string? For(NetworkLink link) =>
        For(link.Family, link.Mode, link.InputDelay, link is { State: LinkState.Connected, PeerTitle: not null });
}
