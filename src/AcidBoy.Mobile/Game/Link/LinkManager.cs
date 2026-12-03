using AcidBoy.Client;
using AcidBoy.Client.Link;

namespace AcidBoy.Mobile.Game.Link;

/// <summary>
/// Plugs the link cable into a game's <see cref="EmulatorHost"/>: a second game on this phone. One per play page,
/// used from the main thread.
/// </summary>
public sealed class LinkManager(EmulatorHost host) : IDisposable
{
    public EmulatorHost Host => host;

    /// <summary>Links a second game on this phone (split screen, one player each).</summary>
    public void StartLocal(EmulatorSession partner)
    {
        host.AttachPartner(partner);
        Gamepads.ResetPlayers();
    }

    /// <summary>Unplugs the cable: saves and closes the second game.</summary>
    public void Disconnect()
    {
        if (!host.Linked) return;
        host.DetachLink();
        Gamepads.ResetPlayers();
    }

    /// <summary>One line for the link page and the pause menu.</summary>
    public string Status => host.Partner is { } partner ? $"Linked with {partner.DisplayName} on this phone" : "Not connected";

    /// <summary>Why the game is waiting on a network partner, for the play screen (null when it is not).</summary>
    public string? WaitText(TimeSpan stalledFor)
    {
        if (host.Network is not { State: LinkState.Connected } net) return null;
        string partner = net.PeerTitle ?? "the other player";
        if (net.PeerLagging) return $"{partner} is not responding ({(int)net.Silence.TotalSeconds}s)...";
        if (stalledFor <= TimeSpan.FromSeconds(1)) return null;
        return net.PeerActivity switch
        {
            LinkActivity.InMenu => $"{partner} is in the menu; waiting...",
            LinkActivity.Paused => $"{partner} paused the game; waiting...",
            LinkActivity.NoGame => $"{partner} has no game loaded",
            _ => $"Waiting for {partner}...",
        };
    }

    public void Dispose()
    {
        // The host owns the link and closes it when it is disposed.
    }
}
