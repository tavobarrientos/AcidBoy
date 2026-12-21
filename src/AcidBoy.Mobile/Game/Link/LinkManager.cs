using System.Net.Sockets;
using AcidBoy.Client;
using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;
using AcidBoy.Online.Games;

namespace AcidBoy.Mobile.Game.Link;

/// <summary>
/// Plugs the link cable into a game's <see cref="EmulatorHost"/>: a second game on this phone, Wi-Fi (host or join,
/// with LAN discovery) or Bluetooth LE. One per play page, used from the main thread. Every network kind ends up as a
/// <see cref="NetworkLink"/> the host runs in lockstep, exactly as on the desktop, so a phone can link with a PC.
/// </summary>
public sealed class LinkManager(EmulatorHost host) : IDisposable
{
    private const string HostingBluetooth = "Hosting over Bluetooth";

    /// <summary>How an AcidBoy Online link's description starts ("Online with &lt;player&gt;").</summary>
    internal const string OnlinePrefix = "Online with ";
    private LinkDiscoveryResponder? _responder;
    private IDisposable? _multicast;
    private IBleLink? _ble;
    private Hosting _hosting;
    private NetworkLink? _hosted;
    private OnlineMatch? _match;

    private enum Hosting { None, WiFi, Bluetooth }

    public EmulatorHost Host => host;

    /// <summary>The Bluetooth LE transport for this platform (created on first use).</summary>
    public IBleLink Ble => _ble ??= BleLinks.Create();

    private string Title => host.Session.DisplayName;
    private byte[] RomHash => host.Session.RomSha1;
    private ConsoleFamily Family => host.Session.Emulator.Family;

    /// <summary>Links a second game on this phone (split screen, one player each).</summary>
    public void StartLocal(EmulatorSession partner)
    {
        StopDiscovery();
        _hosting = Hosting.None;
        _hosted = null;
        host.AttachPartner(partner);
        Gamepads.ResetPlayers();
    }

    /// <summary>Waits for a player over Wi-Fi on <see cref="MobileSettings.LinkPort"/>. Returns an error, or null.</summary>
    public string? HostWifi()
    {
        int port = MobileSettings.LinkPort;
        Disconnect();
        NetworkLink link;
        try
        {
            link = NetworkLink.Host(port, Title, romHash: RomHash, family: Family);
        }
        catch (SocketException ex)
        {
            return $"Could not host on port {port}: {ex.Message}";
        }
        Attach(link);
        _hosting = Hosting.WiFi;
        _hosted = link;
        _multicast = LinkPlatform.AcquireMulticast();
        try
        {
            _responder = LinkDiscovery.Respond(link.Port, Title, RomHash);
        }
        catch (SocketException ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: LAN discovery unavailable: {ex.Message}"); // joining by address works
        }
        return null;
    }

    /// <summary>Joins a player hosting over Wi-Fi (or a forwarded port). Returns an error, or null.</summary>
    public string? JoinWifi(string address)
    {
        try
        {
            NetworkLink.ParseAddress(address);
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
        Disconnect();
        MobileSettings.LinkAddress = address.Trim();
        Attach(NetworkLink.Join(address, Title, RomHash, Family));
        return null;
    }

    /// <summary>Players hosting on this Wi-Fi network (empty if broadcasts are blocked, e.g. iOS without the entitlement).</summary>
    public async Task<IReadOnlyList<DiscoveredHost>> SearchWifiAsync(CancellationToken ct)
    {
        using var multicast = LinkPlatform.AcquireMulticast();
        try
        {
            return await LinkDiscovery.SearchAsync(TimeSpan.FromSeconds(1.5), RomHash, ct: ct);
        }
        catch (SocketException)
        {
            return [];
        }
    }

    /// <summary>Advertises over Bluetooth and waits for a player. Call <see cref="IBleLink.PrepareAsync"/> first.</summary>
    public void HostBluetooth()
    {
        Disconnect();
        string name = BleUuids.AdvertisedName(Title);
        var link = NetworkLink.Connect(ct => Ble.HostAsync(name, ct), Title, RomHash, isHost: true, HostingBluetooth, Family);
        Attach(link, requireMirroring: true);
        _hosting = Hosting.Bluetooth;
        _hosted = link;
    }

    /// <summary>
    /// Both players accepted an AcidBoy Online challenge: plugs the cable into the server's relay at once (its ticket
    /// lasts 30 seconds) and watches the game for results to report.
    /// </summary>
    internal void StartOnline(MatchReadyDto ready, OnlineClient client)
    {
        Disconnect();
        var match = new OnlineMatch(ready, host.Session.Media is Cartridge cartridge ? GameResultTrackers.For(cartridge.Header, ready.IsHost) : null);
        Attach(NetworkLink.Connect(ct => client.OpenRelayAsync(ready, ct), Title, RomHash, ready.IsHost, OnlinePrefix + ready.Opponent.DisplayName, Family),
            match.FrameDone, requireMirroring: true);
        _match = match;
    }

    /// <summary>The AcidBoy Online match on the cable, or null.</summary>
    internal OnlineMatch? Match => _match;

    /// <summary>The online match's link closed: no more results to report.</summary>
    internal void EndMatch() => _match = null;

    /// <summary>Connects to a phone hosting over Bluetooth.</summary>
    public void JoinBluetooth(BleHost peer)
    {
        Disconnect();
        Attach(NetworkLink.Connect(ct => Ble.ConnectAsync(peer, ct), Title, RomHash, isHost: false, $"Bluetooth with {peer.Name}", Family),
            requireMirroring: true);
    }

    /// <summary>
    /// A phone always uses the loose (4-frame) sync. A Wi-Fi round trip takes 5-30 ms and Bluetooth LE's a connection
    /// interval or two, while the LAN sync lets a console run only half a frame (8 ms) ahead: both games would stall on
    /// every frame. Both sides run with the larger lead, so a desktop on the LAN setting follows the phone's.
    /// Online and Bluetooth links require a mirrored link for GBA games (<paramref name="requireMirroring"/>): a classic
    /// one would crawl there, so the link closes with the reason instead. Game Boy links ignore it.
    /// </summary>
    private void Attach(NetworkLink link, Action<IEmulator>? frameDone = null, bool requireMirroring = false)
    {
        link.RequireMirroring = requireMirroring; // before AllowMirroring, which announces this side's offer
        link.AllowMirroring = MobileSettings.FastNetworkLink;
        link.MaxLead = LinkStepping.MaxLead(internet: true, (host.Session.Emulator as ILinkPort)?.CyclesPerFrame ?? Ppu.DotsPerFrame);
        host.AttachNetwork(link, frameDone);
        Gamepads.ResetPlayers();
    }

    /// <summary>Unplugs the cable: tells a network partner goodbye, or saves and closes the second game.</summary>
    public void Disconnect()
    {
        StopDiscovery();
        _hosting = Hosting.None;
        _hosted = null;
        _match = null;
        if (host.Linked)
        {
            host.DetachLink();
            Gamepads.ResetPlayers();
        }
    }

    /// <summary>
    /// After the network link closed: if this phone hosted and somebody had joined, hosts again the same way, so the
    /// other player can rejoin. Returns an error if hosting again failed, or null (also when there is nothing to do).
    /// </summary>
    public string? HostAgain(out bool hosting)
    {
        hosting = false;
        Hosting mode = _hosting;
        bool hadGuest = _hosted?.PeerTitle is not null;
        _hosting = Hosting.None;
        _hosted = null;
        if (mode == Hosting.None || !hadGuest || host.Linked) return null;
        if (mode == Hosting.Bluetooth) HostBluetooth(); // permissions were granted the first time
        else if (HostWifi() is { } error) return error;
        hosting = true;
        return null;
    }

    /// <summary>Called every tick: stops answering LAN searches once somebody joined (or the link closed).</summary>
    public void Poll()
    {
        if (_responder is not null && host.Network is not { State: LinkState.Connecting }) StopDiscovery();
    }

    private void StopDiscovery()
    {
        _responder?.Dispose();
        _responder = null;
        _multicast?.Dispose();
        _multicast = null;
    }

    /// <summary>One line for the link page and the pause menu; a GBA network link adds its mode and input delay.</summary>
    public string Status
    {
        get
        {
            if (host.Partner is { } partner) return $"Linked with {partner.DisplayName} on this phone";
            if (host.Network is not { } net) return "Not connected";
            return net.State switch
            {
                LinkState.Connected when net.PeerTitle is null => "Connected; saying hello...",
                // Only the first letter goes lower case: the description may end with a player's or a phone's name.
                LinkState.Connected => $"Linked with {net.PeerTitle} ({LowerFirst(net.Description)})"
                    + (LinkModeText.For(net) is { } mode ? $"; {mode}" : ""),
                LinkState.Connecting when net.Description == HostingBluetooth => "Waiting for a player over Bluetooth...",
                LinkState.Connecting when net.IsHost =>
                    $"Waiting for a player on port {net.Port}" + (NetworkLink.LocalAddresses() is { Count: > 0 } ips ? $" (this phone: {string.Join(", ", ips)})" : ""),
                LinkState.Connecting => net.Description + "...",
                _ => "Not connected",
            };
        }
    }

    private static string LowerFirst(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

    /// <summary>Why the game is waiting on the network partner, for the play screen (null when it is not).</summary>
    public string? WaitText(TimeSpan stalledFor)
    {
        if (host.Network is not { State: LinkState.Connected } net) return null;
        string partner = net.PeerTitle ?? "the other player";
        // A mirrored link's start sends the consoles' states first: seconds over Bluetooth, so the progress shows at once.
        if (net is { Mode: LinkMode.Mirrored, MirrorStartProgress: < 1 } && LinkModeText.For(net) is { } starting) return starting;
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
        StopDiscovery();
        // The host owns the link and says goodbye when it is disposed.
    }
}
