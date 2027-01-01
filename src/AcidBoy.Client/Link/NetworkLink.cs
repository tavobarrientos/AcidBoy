using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using AcidBoy.Core;
using AcidBoy.GB;

namespace AcidBoy.Client.Link;

public enum LinkState { Connecting, Connected, Closed }

/// <summary>
/// How a network link runs. <see cref="Classic"/>: each side runs its own console and the link carries the cable's
/// words in lockstep (every word waits for a round trip). <see cref="Mirrored"/>: each side runs both consoles on a
/// local link and the network carries only buttons, a few frames ahead (<see cref="NetworkLink.InputDelay"/>).
/// </summary>
public enum LinkMode { Classic, Mirrored }

/// <summary>Why a side is not emulating, so its partner can say more than "waiting".</summary>
public enum LinkActivity : byte { Running = 0, Paused = 1, InMenu = 2, NoGame = 3 }

/// <summary>
/// Link cable between two AcidBoy instances over any byte stream: direct TCP (same PC, LAN, or
/// internet with a forwarded port) or a server relay (<see cref="Connect"/>).
/// <para>
/// <b>Free running:</b> each game runs at its own pace until both use the cable (<see cref="Synced"/>), as two
/// Game Boys would. A game uses the cable when it touched its serial port within <see cref="IdleCycles"/>; each side
/// tells the other when that starts and stops.
/// </para>
/// <para>
/// <b>Lockstep:</b> each side counts the cycles (Game Boy dots) it has emulated since the cable was plugged in
/// (<see cref="LocalTime"/>) and reports it to the partner after every slice. While both games use the cable, a side
/// may only run while it is less than <see cref="Lead"/> ahead of the partner. Until then the partner's clock is
/// taken as level with ours (an offset that follows it), so lockstep starts with nobody behind.
/// </para>
/// <para>
/// <b>Transfers:</b> the master's word is sent with the emulated time its transfer started. The
/// partner applies it (<see cref="ILinkPort.Receive"/>) when its own console reaches that
/// time, never earlier: a byte that arrived "early" would find the partner's game not yet waiting
/// for it and be lost, which hangs games such as Pokemon in the Cable Club. If the partner is
/// already past that time it applies the byte at once and answers with its own; if the answer is
/// not back when the master's bits are done, the master pauses (<see cref="ILinkPort.WaitingForLink"/>).
/// </para>
/// <para>
/// <b>Any console:</b> the link drives an <see cref="ILinkPort"/>. Times, leads and slices are in that console's own
/// cycles, taken from its <see cref="ILinkPort.CyclesPerFrame"/> and <see cref="ILinkPort.CyclesPerSecond"/> (Game Boy
/// values until a console is attached), so both ends must be the same console family.
/// </para>
/// <para>
/// <b>Latency:</b> games exchange hundreds of bytes one at a time, each needing an answer. So that
/// answers do not wait for the next frame, the network thread applies transfers and replies itself
/// whenever the console is not emulating (<see cref="_emulation"/> guards the console's link port
/// and the link's clock).
/// </para>
/// Public methods are called from one thread: the desktop's main thread, or <c>EmulatorHost</c>'s emulation thread.
/// </summary>
public sealed partial class NetworkLink : ILinkCable, IDisposable
{
    public const int DefaultPort = 5738;
    /// <summary>
    /// 2: <c>Hello</c> carries the ROM's SHA-1 after the title.
    /// 3: <c>Activity</c> (why a side stopped) and <c>Ping</c> (heartbeat while nothing else is sent).
    /// 4: <c>Transfer</c> carries the emulated time the transfer started.
    /// 5: <c>Lead</c> (the lead each side asks for) and <c>InUse</c> (games run freely until both use the cable).
    /// 6: any console. <c>Hello</c> carries the console family after the version (a side refuses the other family);
    /// <c>Transfer</c> and <c>Reply</c> carry a <see cref="LinkWord"/> (u32 data, u8 bits: 8, 16 or 32) instead of a
    /// byte; <c>Time</c> and <c>Lead</c> count the console's own cycles (Game Boy dots as before). <c>Hello</c> is sent
    /// again when a console of a family not announced yet is attached.
    /// 7: mirrored links. <c>Hello</c> carries a flags byte after the family (bit 0: this side offers a mirrored link)
    /// and is sent again whenever the flags change. <c>State</c> carries a mirrored link's start in chunks, <c>Input</c>
    /// a player's buttons for a frame and <c>Hash</c> both consoles' state hashes after a frame.
    /// 8: the input delay goes up to 12 frames (a <c>Delay</c> above 8 would leave a protocol 7 joiner waiting);
    /// <c>Hello</c>'s flags bit 1: a console is attached.
    /// <para>
    /// Messages (little-endian; the type byte first): Hello <c>[1][u16 version][u8 family][u8 flags][u8 n][n bytes UTF-8
    /// title][20 bytes ROM SHA-1]</c>, family 0 Game Boy, 1 Game Boy Advance, 0xFF not known yet (no game); Time
    /// <c>[2][i64 cycles]</c>; Transfer <c>[3][i64 cycles][u32 data][u8 bits]</c>; Reply <c>[4][u32 data][u8 bits]</c>;
    /// Bye <c>[5]</c> alone (the server's relay looks for it); Activity <c>[6][u8]</c>; Ping <c>[7]</c>; Lead
    /// <c>[8][i64 cycles]</c>; InUse <c>[9][u8 0/1]</c>; State <c>[10][u32 total][u32 offset][u16 n][n bytes]</c>, the
    /// chunks of one payload in order, each message at most <see cref="MaxStateMessage"/> bytes; Input <c>[11][i32
    /// frame][u16 buttons][i8 advantage]</c>, one bit per <see cref="Button"/>, and how many frames the sender seems
    /// ahead of its partner (time sync); Hash <c>[12][i32 frame][u64 player 0][u64 player 1]</c>;
    /// Probe <c>[13][i64 stamp]</c>, answered by ProbeReply <c>[14][i64 stamp]</c> (round trips); Delay <c>[15][u8
    /// frames]</c>, the input delay the host chose; Decline <c>[16]</c>, this side won't run the mirrored session (both
    /// stay classic).
    /// </para>
    /// </summary>
    public const int ProtocolVersion = 8;

    /// <summary>The family byte of a <c>Hello</c> sent before a game is attached: it links with either family.</summary>
    private const byte UnknownFamily = 0xFF;

    /// <summary>Bit 0 of <c>Hello</c>'s flags: the side offers a mirrored link (<see cref="OffersMirroring"/>).</summary>
    private const byte OffersMirroringFlag = 1;

    /// <summary>Bit 1 of <c>Hello</c>'s flags: a console is attached (the family may be known before one is).</summary>
    private const byte AttachedFlag = 2;

    /// <summary>A heartbeat goes out when nothing else was sent for this long.</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(1);

    /// <summary>Size of the ROM hash in <c>Hello</c>; all zeros when no game is loaded.</summary>
    public const int RomHashSize = 20;


    private enum Message : byte { Hello = 1, Time = 2, Transfer = 3, Reply = 4, Bye = 5, Activity = 6, Ping = 7, Lead = 8, InUse = 9, State = 10, Input = 11, Hash = 12, Probe = 13, ProbeReply = 14, Delay = 15, Decline = 16 }

    /// <summary>
    /// The largest <c>State</c> message, header included: small enough for a packet transport (Bluetooth LE through
    /// <see cref="PacketStream"/>, a relay) to carry, and for heartbeats and buttons to slip in between chunks.
    /// </summary>
    internal const int MaxStateMessage = 16 * 1024;

    private const int StateHeader = 11;

    /// <summary>The largest payload <c>State</c> messages may carry (a compressed GBA state is far smaller).</summary>
    internal const int MaxStatePayload = 32 << 20;

    // A State payload arriving (read thread only), and those complete (taken by the main thread).
    private byte[]? _stateIncoming;
    private int _stateReceived;
    private readonly ConcurrentQueue<byte[]> _statesComplete = new();
    // The partner's buttons and hashes, as they arrive (read thread), for the main thread.
    private readonly ConcurrentQueue<(int Frame, ushort Buttons)> _peerInputs = new();
    private readonly ConcurrentQueue<(int Frame, ulong Player0, ulong Player1)> _peerHashes = new();

    private readonly ConcurrentQueue<(Message Type, long Value, string? Text, byte[]? Hash)> _inbox = new();
    private readonly SemaphoreSlim _arrived = new(0);
    private readonly CancellationTokenSource _cancel = new();
    private readonly string _title;
    private readonly byte[] _romHash;
    private TcpListener? _listener;
    private Stream? _stream;
    private ILinkPort? _port;
    private volatile LinkState _state = LinkState.Connecting;
    private volatile string? _error;
    private bool _closedHandled;
    // Guards the attached link port, the link clock and the pending transfers: the main thread
    // holds it while emulating, the read thread while applying a transfer or reply between frames.
    private readonly Lock _emulation = new();
    // Filled by the read thread without taking the lock, so reading never waits on emulation.
    private readonly ConcurrentQueue<(long Time, LinkWord Word)> _pendingTransfers = new();
    private long _pendingReply = -1; // -1: none, else Pack(word)
    private readonly ConsoleFamily? _family;
    private int _portFamily = -1; // the attached emulator's family, -1 when unknown
    private volatile int _peerFamily = -1;
    private int _announcedFamily = -2; // the family byte of the last Hello sent, -2 before the first
    private int _announcedFlags = -1;  // the flags byte of the last Hello sent, -1 before the first
    private volatile int _peerFlags;   // the flags of the partner's last Hello
    private ILinkPort? _running;
    // The attached console's clock: Game Boy values until one is attached.
    private long _cyclesPerFrame = Ppu.DotsPerFrame, _cyclesPerSecond = GameBoy.CpuClockRate;
    private long _sliceStart;
    private long _localTime;
    private long _peerTime;
    // The partner's clock in ours is _peerTime - _offset. While the cable is idle the offset follows the partner, so
    // neither side waits for the other; it freezes while the games use the cable (see InUse).
    private long _offset;

    // The word being held back after a long step (its Time), and until when in this side's time.
    private long _heldWord = long.MinValue, _heldUntil;

    /// <summary>
    /// Not on the Game Boy: how long a listening console runs on after a step carried it past a partner's word, before
    /// the word is applied. An HLE BIOS call (LZ77 up to ~95,000 cycles) is one step with IRQs off, so the game hasn't
    /// taken the last word's interrupt yet; applied at once, the new word would overwrite the one it is about to read.
    /// </summary>
    private const long LateGrace = 2048;

    /// <summary>An overshoot this long past a word's time comes from one long step (a DMA or BIOS call), not an instruction.</summary>
    private const long LongStep = 1024;

    private long _lastUse = long.MinValue / 2, _seenRequests;
    private long _lastHeard;  // Stopwatch timestamps; _lastHeard is written by the read thread
    private long _lastSent;
    private LinkActivity? _sentActivity;

    private NetworkLink(string title, byte[]? romHash, string description, int port, bool isHost, ConsoleFamily? family)
    {
        _family = family;
        _title = title;
        _romHash = new byte[RomHashSize];
        romHash?.AsSpan(0, Math.Min(romHash.Length, RomHashSize)).CopyTo(_romHash);
        Description = description;
        Port = port;
        IsHost = isHost;
    }

    /// <summary>True for the side that waits for the other player.</summary>
    public bool IsHost { get; }

    /// <summary>The port hosted on or connected to.</summary>
    public int Port { get; private set; }

    public LinkState State => _state;

    /// <summary>Why the link closed (null if it was closed normally).</summary>
    public string? Error => _error;

    /// <summary>"Hosting on port 5738" / "Joining 192.168.1.5:5738".</summary>
    public string Description { get; private set; }

    /// <summary>The partner's game title, once the handshake completed.</summary>
    public string? PeerTitle { get; private set; }

    /// <summary>
    /// The console family this side announces: the attached console's, else the one given when the link was made
    /// (null while neither is known; such a side links with either family).
    /// </summary>
    public ConsoleFamily? Family => Volatile.Read(ref _portFamily) is >= 0 and var family ? (ConsoleFamily)family : _family;

    /// <summary>The partner's console family, once the handshake completed (null if it had no game then).</summary>
    public ConsoleFamily? PeerFamily => _peerFamily >= 0 ? (ConsoleFamily)_peerFamily : null;

    /// <summary>The SHA-1 of the partner's ROM (all zeros if it has none), once the handshake completed.</summary>
    public byte[]? PeerRomHash { get; private set; }

    /// <summary>
    /// How this link runs: <see cref="LinkMode.Mirrored"/> from the moment this side sends its console's state to start
    /// a mirrored session (<see cref="RunMirroredFrame"/> waits until the session is ready), else
    /// <see cref="LinkMode.Classic"/>. A session that is declined or ends goes back to classic.
    /// </summary>
    public LinkMode Mode => _mirror is not null ? LinkMode.Mirrored : LinkMode.Classic;

    /// <summary>In a mirrored link, how many frames ahead each side sends its buttons (0 until the host chose it, and in a classic link).</summary>
    public int InputDelay => _mirror?.Delay ?? 0;

    /// <summary>
    /// Whether this side offers a mirrored link (the apps' "Network link" setting). It may change until a session
    /// starts (the partner hears of it); a link is mirrored only when both sides offer it and run the same GBA game.
    /// </summary>
    public bool AllowMirroring
    {
        get => _allowMirroring;
        set
        {
            _allowMirroring = value;
            AnnounceFlags();
        }
    }

    private volatile bool _allowMirroring = true;

    /// <summary>
    /// Makes the hidden copy of the partner's console for a mirrored link: a fresh console of this side's game that
    /// never writes a file. Null: this side can't mirror.
    /// </summary>
    public Func<IEmulator>? MirrorPartnerFactory
    {
        get => _mirrorPartnerFactory;
        set
        {
            _mirrorPartnerFactory = value;
            AnnounceFlags();
        }
    }

    private volatile Func<IEmulator>? _mirrorPartnerFactory;

    /// <summary>
    /// This side offers a mirrored link now: <see cref="AllowMirroring"/> (or <see cref="RequireMirroring"/> on a GBA
    /// game; a Game Boy game follows the setting), a <see cref="MirrorPartnerFactory"/>, and an attached console that
    /// can save states. The partner learns it from <c>Hello</c>, sent again when it changes.
    /// </summary>
    internal bool OffersMirroring => (_allowMirroring || RequiresMirror) && _mirrorPartnerFactory is not null && Volatile.Read(ref _port) is ISaveStates;

    /// <summary>The partner offered a mirrored link in its last <c>Hello</c>.</summary>
    internal bool PeerOffersMirroring => (_peerFlags & OffersMirroringFlag) != 0;

    /// <summary>Sends <c>Hello</c> again if the flags it would carry changed since the last one.</summary>
    private void AnnounceFlags()
    {
        lock (_hello)
            if (_state == LinkState.Connected && _announcedFlags != Flags()) SendHello();
    }

    /// <summary>
    /// Held from reading what a <c>Hello</c> says until it is written: the link's thread sends the first one while the
    /// app's thread may attach a console and send another, and the partner keeps the last it gets.
    /// </summary>
    private readonly Lock _hello = new();

    private byte Flags() => (byte)((OffersMirroring ? OffersMirroringFlag : 0) | (Volatile.Read(ref _port) is not null ? AttachedFlag : 0));

    /// <summary>True once the handshake completed and both sides run the exact same ROM.</summary>
    public bool SameRom => PeerRomHash is not null && PeerRomHash.AsSpan().SequenceEqual(_romHash) && _romHash.AsSpan().ContainsAnyExcept((byte)0);

    /// <summary>
    /// How far ahead of the partner this side would like to run, in cycles. Unless set, half a frame of the attached
    /// console. Both sides tell each other theirs and run with
    /// the larger (<see cref="Lead"/>): a lead shorter than a round trip makes both games wait on every frame, and a
    /// side that needs more (a phone on Wi-Fi) must not be held back by a partner that asked for less.
    /// </summary>
    public long MaxLead
    {
        get => Interlocked.Read(ref _maxLead) is >= 0 and var lead ? lead : Interlocked.Read(ref _cyclesPerFrame) / 2;
        set
        {
            Interlocked.Exchange(ref _maxLead, value);
            if (_state == LinkState.Connected) Send(Message.Lead, value);
        }
    }

    private long _maxLead = -1, _peerLead; // -1: not set

    /// <summary>Emulated time between sync messages: an eighth of the attached console's frame.</summary>
    public long SliceCycles => Interlocked.Read(ref _cyclesPerFrame) / 8;

    /// <summary>The lead the partner asked for (0 until it said).</summary>
    public long PeerMaxLead => Interlocked.Read(ref _peerLead);

    /// <summary>The lead both sides run with: the larger of the two.</summary>
    public long Lead => Math.Max(MaxLead, PeerMaxLead);

    /// <summary>
    /// How far ahead of the partner this side may run while its game listens for the partner's
    /// clock (armed with the external clock). Games treat a long silence as "nobody is sending" and
    /// change roles (Pokemon's Cable Club handshake does), so a listening side must not get ahead
    /// of what the partner may still send: running ahead, it would give up on a byte the partner
    /// sent "in time". A little lead is kept so two listening sides can still take turns. Unless set, half of <see cref="SliceCycles"/>.
    /// </summary>
    public long ListeningLead
    {
        get => _listeningLead >= 0 ? _listeningLead : SliceCycles / 2;
        set => _listeningLead = value;
    }

    private long _listeningLead = -1;

    /// <summary>
    /// How long after the games last used the cable the two consoles stop being kept in step: one second of the
    /// attached console.
    /// </summary>
    public long IdleCycles => Interlocked.Read(ref _cyclesPerSecond);

    /// <summary>True while this side's game uses the cable, or did within <see cref="IdleCycles"/>.</summary>
    public bool InUse { get; private set; }

    /// <summary>True while the partner's game uses the cable, as it last said.</summary>
    public bool PeerInUse => Volatile.Read(ref _peerInUse);

    private bool _peerInUse;

    /// <summary>
    /// True while both games use the cable: the consoles then run in lockstep. Otherwise each runs freely at its own
    /// pace, as two Game Boys with a cable nobody uses would (a game listening for a partner that does not send, like a
    /// title screen waiting for a second player, has nothing to wait for).
    /// </summary>
    public bool Synced => InUse && PeerInUse;

    /// <summary>Cycles emulated by this side since the connection was made.</summary>
    public long LocalTime
    {
        get
        {
            lock (_emulation) return _localTime;
        }
    }

    /// <summary>The partner's last reported <see cref="LocalTime"/>.</summary>
    public long PeerTime => Interlocked.Read(ref _peerTime);

    /// <summary>True if the last <see cref="Run"/> (or <see cref="RunMirroredFrame"/>) could not finish because it waited for the partner.</summary>
    public bool Stalled { get; private set; }

    /// <summary>What the partner last said it is doing (in the menu, paused, ...).</summary>
    public LinkActivity PeerActivity { get; private set; }

    /// <summary>Time since anything arrived from the partner (heartbeats arrive every second while it is alive).</summary>
    public TimeSpan Silence => _state == LinkState.Connected ? Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastHeard)) : TimeSpan.Zero;

    /// <summary>The partner counts as gone, and the link closes, after this much silence.</summary>
    public TimeSpan UnresponsiveTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Whether the partner has been silent long enough to warn the player.</summary>
    public bool PeerLagging => Silence > HeartbeatInterval * 4;

    /// <summary>Raised once, on the main thread (from <see cref="Poll"/>), when the connection ends.</summary>
    public event Action<NetworkLink>? Closed;

    /// <summary>Waits for a player to connect on <paramref name="port"/> (all interfaces, IPv4 and IPv6).</summary>
    /// <param name="family">The game's console; null takes it from the console attached when the connection is made.</param>
    public static NetworkLink Host(int port, string title, IPAddress? bindAddress = null, byte[]? romHash = null, ConsoleFamily? family = null)
    {
        var link = new NetworkLink(title, romHash, $"Hosting on port {port}", port, isHost: true, family);
        TcpListener listener;
        if (bindAddress is not null)
        {
            listener = new TcpListener(bindAddress, port);
            listener.Start();
        }
        else try
        {
            listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
            listener.Start();
        }
        catch (SocketException)
        {
            listener = new TcpListener(IPAddress.Any, port); // no IPv6 on this machine
            listener.Start();
        }
        link._listener = listener;
        link.Port = ((IPEndPoint)listener.LocalEndpoint).Port; // resolves port 0 (tests)
        link.Description = $"Hosting on port {link.Port}";
        // Started here, while it surely listens: cancelled before the thread runs, accepting there would throw "Not listening".
        var accepting = listener.AcceptTcpClientAsync(link._cancel.Token);
        link.Start(async _ =>
        {
            var client = await accepting;
            listener.Stop();
            return OwnedStream(client);
        });
        return link;
    }

    /// <summary>Connects to a host given as "name", "name:port", "1.2.3.4:port" or "[::1]:port".</summary>
    /// <param name="family">The game's console; null takes it from the console attached when the connection is made.</param>
    public static NetworkLink Join(string address, string title, byte[]? romHash = null, ConsoleFamily? family = null)
    {
        var (host, port) = ParseAddress(address);
        var link = new NetworkLink(title, romHash, $"Joining {host}:{port}", port, isHost: false, family);
        link.Start(async ct =>
        {
            var client = new TcpClient(); // picks IPv4 or IPv6 from the resolved address
            try
            {
                await client.ConnectAsync(host, port, ct);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            return OwnedStream(client);
        });
        return link;
    }

    /// <summary>
    /// Links over a stream opened by <paramref name="open"/> (e.g. a WebSocket to the AcidBoy server's
    /// relay). The stream must deliver bytes unchanged and in order; disposing it closes the connection.
    /// </summary>
    /// <param name="family">The game's console; null takes it from the console attached when the connection is made.</param>
    public static NetworkLink Connect(Func<CancellationToken, Task<Stream>> open, string title, byte[]? romHash, bool isHost, string description,
        ConsoleFamily? family = null)
    {
        var link = new NetworkLink(title, romHash, description, 0, isHost, family);
        link.Start(open);
        return link;
    }

    private static NetworkStream OwnedStream(TcpClient client)
    {
        client.NoDelay = true;
        return new NetworkStream(client.Client, ownsSocket: true);
    }

    public static (string Host, int Port) ParseAddress(string address)
    {
        address = address.Trim();
        if (address.Length == 0) throw new FormatException("Enter an address");
        if (address.StartsWith('['))
        {
            int close = address.IndexOf(']');
            if (close < 0) throw new FormatException("Missing ']' in IPv6 address");
            string host = address[1..close];
            string rest = address[(close + 1)..];
            return (host, rest.StartsWith(':') ? ParsePort(rest[1..]) : DefaultPort);
        }
        int colon = address.LastIndexOf(':');
        if (colon > 0 && address.IndexOf(':') == colon) // one colon: host:port (several = bare IPv6)
            return (address[..colon], ParsePort(address[(colon + 1)..]));
        return (address, DefaultPort);
    }

    private static int ParsePort(string text) =>
        int.TryParse(text, out int port) && port is > 0 and < 65536 ? port : throw new FormatException($"Invalid port '{text}'");

    /// <summary>This machine's IPv4 addresses, to tell the other player where to connect.</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                        list.Add(address.Address.ToString());
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    private void Start(Func<CancellationToken, Task<Stream>> connect)
    {
        // The connection's own thread: the read loop blocks for the link's whole life, which on a pool thread would
        // starve the pool (and delay other links' readers) while several links are open.
        new Thread(() =>
        {
            try
            {
                var stream = connect(_cancel.Token).GetAwaiter().GetResult();
                _stream = stream;
                if (_cancel.IsCancellationRequested) // disposed while connecting
                {
                    stream.Dispose();
                    return;
                }
                Interlocked.Exchange(ref _lastHeard, Stopwatch.GetTimestamp());
                _state = LinkState.Connected;
                SendHello();
                Send(Message.Lead, MaxLead);
                ReadLoop(stream);
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException
                                           or InvalidDataException or System.Net.WebSockets.WebSocketException or HttpRequestException)
            {
                if (!_cancel.IsCancellationRequested)
                    _error = ex switch
                    {
                        SocketException se => Describe(se),
                        EndOfStreamException => "The other player's connection was lost",
                        _ => ex.Message,
                    };
            }
            finally
            {
                _state = LinkState.Closed;
                _arrived.Release();
            }
        }) { IsBackground = true, Name = "Network link" }.Start();
    }

    private static string Describe(SocketException ex) => ex.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => "Connection refused (is the other player hosting?)",
        SocketError.TimedOut => "Connection timed out",
        SocketError.HostNotFound or SocketError.NoData => "Host not found",
        SocketError.AddressAlreadyInUse => "That port is already in use",
        _ => ex.Message,
    };

    private void ReadLoop(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[256];
        while (true)
        {
            ReadExactly(stream, buffer[..1]);
            Interlocked.Exchange(ref _lastHeard, Stopwatch.GetTimestamp());
            var type = (Message)buffer[0];
            switch (type)
            {
                case Message.Hello:
                {
                    // The version comes first so an older or newer peer is rejected before its
                    // differently shaped payload is parsed.
                    ReadExactly(stream, buffer[..2]);
                    int version = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
                    if (version != ProtocolVersion)
                        throw new InvalidDataException($"The other player runs an incompatible AcidBoy (link protocol {version}, need {ProtocolVersion})");
                    ReadExactly(stream, buffer[..1]);
                    int peerFamily = buffer[0] == UnknownFamily ? -1
                        : Enum.IsDefined((ConsoleFamily)buffer[0]) ? buffer[0]
                        : throw new InvalidDataException("The other player's game is for a console this AcidBoy doesn't know");
                    _peerFamily = peerFamily;
                    if (peerFamily >= 0 && Family is { } own && (int)own != peerFamily)
                        throw new InvalidDataException(FamilyMismatch((ConsoleFamily)peerFamily));
                    ReadExactly(stream, buffer[..2]);
                    _peerFlags = buffer[0];
                    int length = buffer[1];
                    ReadExactly(stream, buffer[..length]);
                    string title = Encoding.UTF8.GetString(buffer[..length]);
                    ReadExactly(stream, buffer[..RomHashSize]);
                    Enqueue(type, (peerFamily + 1) << 8 | _peerFlags, title, buffer[..RomHashSize].ToArray());
                    break;
                }
                case Message.Time:
                    ReadExactly(stream, buffer[..8]);
                    Enqueue(type, BinaryPrimitives.ReadInt64LittleEndian(buffer));
                    break;
                case Message.Transfer:
                {
                    ReadExactly(stream, buffer[..13]);
                    long time = BinaryPrimitives.ReadInt64LittleEndian(buffer);
                    _pendingTransfers.Enqueue((time, ReadWord(buffer[8..])));
                    _transfersRead++;
                    UpdatePeerTime(time);
                    ApplyBetweenFrames();
                    _arrived.Release();
                    break;
                }
                case Message.Reply:
                    ReadExactly(stream, buffer[..5]);
                    Interlocked.Exchange(ref _pendingReply, Pack(ReadWord(buffer)));
                    ApplyBetweenFrames();
                    _arrived.Release();
                    break;
                case Message.Activity:
                    ReadExactly(stream, buffer[..1]);
                    Enqueue(type, buffer[0]);
                    break;
                case Message.InUse:
                    ReadExactly(stream, buffer[..1]);
                    Volatile.Write(ref _peerInUse, buffer[0] != 0);
                    _arrived.Release();
                    break;
                case Message.Lead:
                    ReadExactly(stream, buffer[..8]);
                    Interlocked.Exchange(ref _peerLead, Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(buffer)));
                    _arrived.Release(); // a longer lead may let a waiting side run
                    break;
                case Message.Ping:
                    _arrived.Release(); // nothing to apply; it only proves the partner is alive
                    break;
                case Message.State:
                    ReadStateChunk(stream, buffer);
                    break;
                case Message.Input:
                    ReadExactly(stream, buffer[..7]);
                    _peerInputs.Enqueue((BinaryPrimitives.ReadInt32LittleEndian(buffer), BinaryPrimitives.ReadUInt16LittleEndian(buffer[4..])));
                    Volatile.Write(ref _peerAdvantage, (sbyte)buffer[6]);
                    _arrived.Release(); // a side waiting for these buttons may run
                    break;
                case Message.Probe or Message.ProbeReply:
                    ReadExactly(stream, buffer[..8]);
                    (type == Message.Probe ? _probes : _probeReplies).Enqueue(BinaryPrimitives.ReadInt64LittleEndian(buffer));
                    _arrived.Release();
                    break;
                case Message.Delay:
                    ReadExactly(stream, buffer[..1]);
                    Volatile.Write(ref _peerDelay, buffer[0]);
                    _arrived.Release();
                    break;
                case Message.Decline:
                    _transfersBeforeDecline = _transfersRead; // published by the flag
                    Volatile.Write(ref _peerDeclined, true);
                    _arrived.Release();
                    break;
                case Message.Hash:
                    ReadExactly(stream, buffer[..20]);
                    _peerHashes.Enqueue((BinaryPrimitives.ReadInt32LittleEndian(buffer), BinaryPrimitives.ReadUInt64LittleEndian(buffer[4..]),
                        BinaryPrimitives.ReadUInt64LittleEndian(buffer[12..])));
                    break;
                case Message.Bye:
                    return;
                default:
                    throw new InvalidDataException($"Unknown link message {(byte)type}");
            }
        }
    }

    /// <summary>A <see cref="LinkWord"/> on the wire: u32 data, u8 bits.</summary>
    private static LinkWord ReadWord(ReadOnlySpan<byte> bytes)
    {
        byte bits = bytes[4];
        if (bits is not (8 or 16 or 32)) throw new InvalidDataException($"The other player sent a {bits}-bit transfer");
        uint mask = bits == 32 ? uint.MaxValue : (1u << bits) - 1;
        return new LinkWord(BinaryPrimitives.ReadUInt32LittleEndian(bytes) & mask, bits);
    }

    private static void WriteWord(Span<byte> bytes, LinkWord word)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, word.Data);
        bytes[4] = word.Bits;
    }

    private static long Pack(LinkWord word) => (long)word.Bits << 32 | word.Data;
    private static LinkWord Unpack(long packed) => new((uint)packed, (byte)(packed >> 32));

    private static string FamilyName(ConsoleFamily family) => family == ConsoleFamily.GameBoyAdvance ? "Game Boy Advance" : "Game Boy";

    private string FamilyMismatch(ConsoleFamily peer) =>
        $"The other player is playing a {FamilyName(peer)} game; the link cable only joins two games of the same console" +
        (Family is { } own ? $" (this is a {FamilyName(own)} game)" : "");

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        if (buffer.Length == 0) return;
        stream.ReadExactly(buffer); // throws EndOfStreamException (an IOException) when the peer closes
    }

    /// <summary>
    /// On the read thread: applies due transfers and a reply right away if the console is idle
    /// (between frames, paused, waiting). While it is emulating, <see cref="Run"/> applies them.
    /// </summary>
    private void ApplyBetweenFrames()
    {
        if (!_emulation.TryEnter()) return;
        try
        {
            ApplyDue();
        }
        finally
        {
            _emulation.Exit();
        }
    }

    /// <summary>Applies the partner's transfers whose time has come, and its reply. Holds <see cref="_emulation"/>.</summary>
    private void ApplyDue()
    {
        if (_state != LinkState.Connected) return;
        if (_mirror is not null)
        {
            // The console runs on the mirrored session's cable: words of the classic link still in flight are dropped.
            // Not those that came after the partner's Decline: it is back on the classic link and so will this side be,
            // and its words must find this console there (or the partner waits for their answers forever). The read
            // thread marks the Decline before it queues anything later, so a word seen while no Decline is is older. One
            // queued before the Decline is dropped after it too: the partner gave up on its answer when it declined, and
            // would take a late one for the next word's.
            while (_pendingTransfers.TryPeek(out _) && (!Volatile.Read(ref _peerDeclined) || _transfersTaken < _transfersBeforeDecline))
            {
                _pendingTransfers.TryDequeue(out _);
                _transfersTaken++;
            }
            Interlocked.Exchange(ref _pendingReply, -1);
            return;
        }
        while (_pendingTransfers.TryPeek(out var transfer) &&
               (_port is null || transfer.Time - _offset <= _localTime || _port is not GameBoy && _port.WaitingForLink))
        {
            if (_port is not null and not GameBoy && _port.Listening)
            {
                // Found far past its time: a long step ran over it with IRQs off. Let the game take the last word's
                // interrupt before this one overwrites the data (LateGrace).
                if (transfer.Time != _heldWord && _localTime - (transfer.Time - _offset) >= LongStep)
                {
                    _heldWord = transfer.Time;
                    _heldUntil = _localTime + LateGrace;
                }
                if (transfer.Time == _heldWord && _localTime < _heldUntil) break;
            }
            _pendingTransfers.TryDequeue(out _);
            _transfersTaken++;
            _lastUse = _localTime;
            // A word that finds this console past its time (a long DMA or BIOS call is one step) arrives late. On every
            // console but the Game Boy the partner's clock is then taken to be that much later, as LocalLink does, so the
            // next word keeps the sender's spacing instead of landing before the game read this one (Emerald's
            // Multiplayer words are ~18,700 cycles apart). Only a listening port (a Multiplayer child, an armed external
            // clock) counts, and it follows the partner's clock with no lead (see Run), so only real overshoot moves it.
            // A master waiting for its own reply is late only because it stopped, and takes the word at once since its
            // clock can't move until it does.
            long late = _localTime - (transfer.Time - _offset);
            if (late > 0 && _port is not null and not GameBoy && _port.Listening) _offset -= late;
            // Not attached (no game): an unplugged port reads all ones.
            SendReply(_port?.Receive(transfer.Word) ?? LinkWord.Idle(transfer.Word.Bits));
        }
        long pendingReply = Interlocked.Exchange(ref _pendingReply, -1);
        if (pendingReply >= 0)
        {
            _awaitingReply = 0;
            _port?.SetReply(Unpack(pendingReply));
        }
    }

    /// <summary>Raises the partner's clock; it only moves forward.</summary>
    private void UpdatePeerTime(long time)
    {
        long seen = Interlocked.Read(ref _peerTime);
        while (time > seen)
        {
            long previous = Interlocked.CompareExchange(ref _peerTime, time, seen);
            if (previous == seen) break;
            seen = previous;
        }
    }

    private void Enqueue(Message type, long value, string? text = null, byte[]? hash = null)
    {
        _inbox.Enqueue((type, value, text, hash));
        _arrived.Release();
    }

    // ------------------------------------------------------------------ main thread

    /// <summary>
    /// Plugs the cable into a console (call again after a reset or a new game); null unplugs it. The host is player 0
    /// (the parent), the guest player 1.
    /// </summary>
    public void Attach(ILinkPort? port)
    {
        bool leadChanged = false;
        lock (_emulation)
        {
            if (_mirror is { } mirror)
            {
                if (ReferenceEquals(port, mirror.Own)) return; // the same console: nothing changes
                // A reset or another game: the partner's copy of this console is no longer this console.
                _error ??= "The game was reset or changed, which ends the fast link";
                EndMirror();
                Close();
            }
            _port?.Disconnect(this);
            _port = port;
            if (port is null)
            {
                AnnounceFlags(); // no console: no longer offers a mirrored link
                return;
            }
            if (port is IEmulator emulator)
            {
                Volatile.Write(ref _portFamily, (int)emulator.Family);
                // A Hello may go out again: the partner learns a family it didn't know (or a changed one) and refuses
                // it if it is the other one, so neither side links two families even when both connected with no game.
                lock (_hello)
                    if (_state == LinkState.Connected && (_announcedFamily != (int)emulator.Family || _announcedFlags != Flags())) SendHello();
                if (PeerFamily is { } peer && peer != emulator.Family)
                {
                    // The other family's clock and words mean nothing to this console: unplug rather than link them.
                    _port = null;
                    _error ??= FamilyMismatch(peer);
                    Close();
                    return;
                }
            }
            port.PlayerId = IsHost ? 0 : 1;
            leadChanged = Interlocked.Exchange(ref _cyclesPerFrame, port.CyclesPerFrame) != port.CyclesPerFrame && Interlocked.Read(ref _maxLead) < 0;
            Interlocked.Exchange(ref _cyclesPerSecond, port.CyclesPerSecond);
            // Only plugged in once connected: while connecting, the game runs as if unplugged.
            if (_state == LinkState.Connected) port.Cable = this;
        }
        if (leadChanged && _state == LinkState.Connected) Send(Message.Lead, MaxLead); // the default lead follows the console
    }

    /// <summary>Called from inside <see cref="Run"/>'s emulation: stamps the byte with the exact emulated time.</summary>
    void ILinkCable.TransferStarted(LinkWord data)
    {
        long time = _localTime + (_running is { } port ? port.Cycles - _sliceStart : 0);
        _lastUse = time;
        _awaitingReply = data.Bits;
        Span<byte> message = stackalloc byte[14];
        message[0] = (byte)Message.Transfer;
        BinaryPrimitives.WriteInt64LittleEndian(message[1..], time);
        WriteWord(message[9..], data);
        Write(message);
    }

    /// <summary>Applies everything the partner sent. Call every frame, even while paused or in the menu.</summary>
    public void Poll()
    {
        while (_inbox.TryDequeue(out var message))
        {
            switch (message.Type)
            {
                case Message.Hello:
                    PeerTitle = message.Text;
                    PeerRomHash = message.Hash;
                    _helloFamily = (int)(message.Value >> 8) - 1;
                    _helloFlags = (byte)message.Value;
                    break;
                case Message.Time:
                    UpdatePeerTime(message.Value);
                    break;
                case Message.Activity:
                    PeerActivity = Enum.IsDefined((LinkActivity)message.Value) ? (LinkActivity)message.Value : LinkActivity.Running;
                    break;
            }
        }

        lock (_emulation) ApplyDue();
        PollMirror();

        if (_state == LinkState.Connected)
        {
            if (Stopwatch.GetElapsedTime(_lastSent) >= HeartbeatInterval) Send(Message.Ping, 0);
            if (Silence > UnresponsiveTimeout)
            {
                _error ??= "The other player stopped responding";
                Close();
            }
        }

        lock (_emulation)
            if (_state == LinkState.Connected && _port is not null && _mirror is null && _port.Cable != this)
                _port.Cable = this;

        if (_state == LinkState.Closed && !_closedHandled)
        {
            _closedHandled = true;
            CheckLastHashes();
            ExplainRequiredClose();
            EndMirror();
            lock (_emulation) _port?.Disconnect(this);
            Closed?.Invoke(this);
        }
    }

    /// <summary>Tells the partner why this side is (not) emulating; sent only when it changes.</summary>
    public void SetActivity(LinkActivity activity)
    {
        if (_state != LinkState.Connected || _sentActivity == activity) return;
        _sentActivity = activity;
        Send(Message.Activity, (byte)activity);
    }

    /// <summary>
    /// Emulates up to <paramref name="cycles"/> in lockstep with the partner, waiting at most
    /// <paramref name="waitMs"/> for it. Returns the cycles actually run.
    /// </summary>
    public long Run(ILinkPort port, long cycles, int waitMs)
    {
        var clock = Stopwatch.StartNew();
        long done = 0;
        Stalled = false;
        if (_mirror is not null || RequiresMirror)
        {
            // A mirrored session runs the console through RunMirroredFrame only, and a link that requires one never runs
            // the classic lockstep: the console waits until the session starts (or the link closes).
            Poll();
            if (_mirror is null && _state == LinkState.Connected)
            {
                _arrived.Wait(Math.Min(waitMs, MirrorWaitMs));
                Poll();
            }
            Stalled = true;
            return 0;
        }
        while (done < cycles)
        {
            Poll();
            if (_state != LinkState.Connected) break;
            if (_mirror is not null)
            {
                Stalled = true; // a mirrored session started in Poll: the console stays where its state was taken
                break;
            }

            long allowed, untilTransfer;
            lock (_emulation)
            {
                ApplyDue();
                long peer = Interlocked.Read(ref _peerTime);
                bool inUse = UpdateInUse(port);
                if (inUse != InUse)
                {
                    InUse = inUse;
                    Send(Message.InUse, inUse ? 1 : 0);
                }
                if (!Synced)
                {
                    _offset = peer - _localTime; // the cable is idle on a side: the partner counts as level with us
                }
                long full = Lead;
                // A GBA child (or a player 1 armed with the external clock) follows the parent's clock while the cable is
                // in use, as on a local cable: running ahead, every word would find it a different amount past its
                // time, and Emerald gives up on words that come unevenly ("Communication error"). Player 0 keeps the
                // listening lead, so two listening sides still take turns.
                long lead = !port.Listening ? full
                    : port is not GameBoy && port.PlayerId != 0 && Synced ? 0
                    : Math.Min(full, ListeningLead);
                allowed = peer - _offset + lead - _localTime;
                // Stop exactly where the partner's next byte is due, so it is applied on time.
                untilTransfer = !_pendingTransfers.TryPeek(out var next) ? long.MaxValue
                    : next.Time == _heldWord ? Math.Max(_heldUntil, next.Time - _offset) - _localTime
                    : next.Time - _offset - _localTime;
                // A word already here may always be run to: nothing the partner sends can be due before it.
                if (port is not GameBoy && untilTransfer != long.MaxValue) allowed = Math.Max(allowed, untilTransfer);
            }
            if (port.WaitingForLink || allowed <= 0)
            {
                int left = waitMs - (int)clock.ElapsedMilliseconds;
                if (left <= 0)
                {
                    Stalled = true;
                    break;
                }
                _arrived.Wait(left);
                continue;
            }

            // Short slices: a game that starts listening mid-slice must not run far past that point.
            long slice = Math.Min(Math.Min(ListeningLead, cycles - done), Math.Min(allowed, Math.Max(1, untilTransfer)));
            long ran, now;
            lock (_emulation)
            {
                _running = port;
                _sliceStart = port.Cycles;
                ran = port.RunCycles(slice);
                _localTime += ran;
                _running = null;
                now = _localTime;
                ApplyDue(); // a byte due inside this slice: answer it before sending our time
            }
            done += ran;
            Send(Message.Time, now);
        }
        return done;
    }

    /// <summary>Whether the game uses the cable now or did within <see cref="IdleCycles"/>. Holds <see cref="_emulation"/>.</summary>
    private bool UpdateInUse(ILinkPort port)
    {
        if (port.TransferRequested || port.WaitingForLink || !_pendingTransfers.IsEmpty || port.TransferRequests != _seenRequests)
        {
            _seenRequests = port.TransferRequests;
            _lastUse = _localTime;
        }
        return _localTime - _lastUse < IdleCycles;
    }

    private void SendHello()
    {
        using var _ = _hello.EnterScope();
        byte[] title = Encoding.UTF8.GetBytes(_title);
        if (title.Length > 255) title = title[..255];
        var message = new byte[6 + title.Length + RomHashSize];
        message[0] = (byte)Message.Hello;
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(1), ProtocolVersion);
        message[3] = Family is { } family ? (byte)family : UnknownFamily;
        Volatile.Write(ref _announcedFamily, message[3] == UnknownFamily ? -1 : message[3]);
        message[4] = Flags();
        Volatile.Write(ref _announcedFlags, message[4]);
        message[5] = (byte)title.Length;
        title.CopyTo(message, 6);
        _romHash.CopyTo(message, 6 + title.Length);
        Write(message);
    }

    private void Send(Message type, long value)
    {
        Span<byte> message = stackalloc byte[9];
        message[0] = (byte)type;
        int length = 1;
        if (type is Message.Time or Message.Lead)
        {
            BinaryPrimitives.WriteInt64LittleEndian(message[1..], value);
            length = 9;
        }
        else if (type is Message.Activity or Message.InUse)
        {
            message[1] = (byte)value;
            length = 2;
        }
        Write(message[..length]);
    }

    /// <summary>On the read thread: one chunk of a <c>State</c> payload; a complete payload waits in <see cref="TakeState"/>.</summary>
    private void ReadStateChunk(Stream stream, Span<byte> buffer)
    {
        ReadExactly(stream, buffer[..10]);
        uint total = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(buffer[8..]);
        if (total is 0 or > MaxStatePayload || length > MaxStateMessage - StateHeader)
            throw new InvalidDataException("The other player sent a state that is too large");
        if (offset == 0)
        {
            (_stateIncoming, _stateReceived) = (new byte[total], 0);
            Interlocked.Exchange(ref _stateReceivedBytes, 0);
            Interlocked.Exchange(ref _stateReceiveTotal, total);
        }
        Volatile.Write(ref _peerStateStarted, true);
        if (_stateIncoming is null || _stateIncoming.Length != total || offset != _stateReceived || length > total - offset)
            throw new InvalidDataException("The other player's state arrived out of order");
        ReadExactly(stream, _stateIncoming.AsSpan(_stateReceived, length));
        _stateReceived += length;
        Interlocked.Exchange(ref _stateReceivedBytes, _stateReceived);
        if (_stateReceived < total) return;
        _statesComplete.Enqueue(_stateIncoming);
        _stateIncoming = null;
        _arrived.Release();
    }

    /// <summary>The next <c>State</c> payload that arrived whole, in order (null if none).</summary>
    internal byte[]? TakeState() => _statesComplete.TryDequeue(out var state) ? state : null;

    /// <summary>
    /// Sends <paramref name="payload"/> as <c>State</c> chunks of at most <paramref name="chunk"/> bytes, until
    /// <paramref name="keepGoing"/> says stop. Never call it from the read thread: a large write could wait for the
    /// partner's read thread while it waits on ours.
    /// </summary>
    internal void SendState(ReadOnlySpan<byte> payload, int chunk = MaxStateMessage - StateHeader, Func<bool>? keepGoing = null)
    {
        if (payload.Length is 0 or > MaxStatePayload) throw new ArgumentOutOfRangeException(nameof(payload));
        var message = new byte[MaxStateMessage];
        message[0] = (byte)Message.State;
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(1), (uint)payload.Length);
        Interlocked.Exchange(ref _stateSent, 0);
        Interlocked.Exchange(ref _stateSendTotal, payload.Length);
        for (int offset = 0; offset < payload.Length && _state == LinkState.Connected && (keepGoing?.Invoke() ?? true);)
        {
            int length = Math.Min(payload.Length - offset, Math.Min(chunk, MaxStateMessage - StateHeader));
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(5), (uint)offset);
            BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(9), (ushort)length);
            payload.Slice(offset, length).CopyTo(message.AsSpan(StateHeader));
            Write(message.AsSpan(0, StateHeader + length));
            offset += length;
            Interlocked.Exchange(ref _stateSent, offset);
        }
    }

    /// <summary>Sends this player's buttons for <paramref name="frame"/>, and how far ahead this side seems.</summary>
    internal void SendInput(int frame, ushort buttons, int advantage = 0)
    {
        Span<byte> message = stackalloc byte[8];
        message[0] = (byte)Message.Input;
        BinaryPrimitives.WriteInt32LittleEndian(message[1..], frame);
        BinaryPrimitives.WriteUInt16LittleEndian(message[5..], buttons);
        message[7] = (byte)(sbyte)Math.Clamp(advantage, -127, 127);
        Write(message);
    }

    /// <summary>Sends the state hashes of both consoles after <paramref name="frame"/>.</summary>
    internal void SendHash(int frame, ulong player0, ulong player1)
    {
        Span<byte> message = stackalloc byte[21];
        message[0] = (byte)Message.Hash;
        BinaryPrimitives.WriteInt32LittleEndian(message[1..], frame);
        BinaryPrimitives.WriteUInt64LittleEndian(message[5..], player0);
        BinaryPrimitives.WriteUInt64LittleEndian(message[13..], player1);
        Write(message);
    }

    /// <summary>The partner's next <c>Input</c>, in the order sent.</summary>
    internal bool TakeInput(out (int Frame, ushort Buttons) input) => _peerInputs.TryDequeue(out input);

    /// <summary>The partner's next <c>Hash</c>, in the order sent.</summary>
    internal bool TakeHash(out (int Frame, ulong Player0, ulong Player1) hash) => _peerHashes.TryDequeue(out hash);

    private void SendReply(LinkWord reply)
    {
        Span<byte> message = stackalloc byte[6];
        message[0] = (byte)Message.Reply;
        WriteWord(message[1..], reply);
        Write(message);
    }

    private void Write(ReadOnlySpan<byte> message)
    {
        var stream = _stream;
        if (stream is null || _state != LinkState.Connected) return;
        try
        {
            lock (stream) stream.Write(message);
            _lastSent = Stopwatch.GetTimestamp();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.WebSockets.WebSocketException or InvalidOperationException)
        {
            _error ??= ex.Message;
            Close();
        }
    }

    private void Close()
    {
        _state = LinkState.Closed;
        _cancel.Cancel();
        _listener?.Stop();
        // Closing a WebSocket waits for the server's answer, so it must not hold up the main thread.
        if (Interlocked.Exchange(ref _stream, null) is { } stream)
            _ = Task.Run(() =>
            {
                try
                {
                    stream.Dispose();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException
                                               or System.Net.WebSockets.WebSocketException) { }
            });
        _arrived.Release();
    }

    /// <summary>Says goodbye to the partner and closes the connection.</summary>
    public void Dispose()
    {
        if (_state == LinkState.Connected)
        {
            Send(Message.Bye, 0);
            _cancel.Cancel(); // a normal close is not an error
        }
        Close();
        EndMirror();
        _port?.Disconnect(this);
        _port = null;
    }
}
