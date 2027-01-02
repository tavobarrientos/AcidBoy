using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using AcidBoy.Core;
using AcidBoy.GB.Link;

namespace AcidBoy.Client.Link;

/// <summary>
/// The mirrored mode of <see cref="NetworkLink"/>. When both sides run the same game (GBA, or Game Boy since the GB
/// core's states restore exactly), each device runs both
/// consoles on a <see cref="LocalLink"/> (the host's console is the parent on both) and the network carries only the
/// players' buttons, <see cref="InputDelay"/> frames ahead, so a round trip costs input lag instead of speed.
/// <para>
/// <b>Start:</b> each side stops its console between frames, switches it to a <see cref="SessionClock"/> starting at
/// its local time, and sends its state (<see cref="SendState"/>, from a thread of its own) with that clock's base. Each side builds the partner's
/// console with <see cref="MirrorPartnerFactory"/>, puts it on the partner's session clock, then loads the state (in
/// that order: the cartridge clock's offset in a state is relative to the clock it followed). The host measures round
/// trips with <c>Probe</c>s, chooses the input delay and sends it (<c>Delay</c>); the joiner uses the host's value. Each
/// side then sends empty buttons for the first <see cref="InputDelay"/> frames. No mirrored frame runs before the
/// partner's first buttons arrive, and a side sends them only once it loaded the partner's state, so a side that can't
/// (its <c>LoadState</c> refused the state, or it no longer offers mirroring) answers <c>Decline</c> and both go back
/// to the classic link, for good on this connection.
/// </para>
/// </summary>
public sealed partial class NetworkLink
{
    /// <summary>Version of the <c>State</c> payload a mirrored session starts with.</summary>
    private const byte MirrorStateVersion = 1;

    /// <summary>
    /// Round trips the host measures before choosing the input delay. It takes the slowest: on Wi-Fi a round trip of a
    /// few milliseconds can spike past 70, and a delay chosen from the fastest makes every spike stall the game.
    /// </summary>
    internal const int Probes = 10;

    /// <summary>The input delay's bounds, in frames.</summary>
    internal const int MinInputDelay = 1, MaxInputDelay = 12;

    /// <summary>Frames of buttons kept per player: more than the partner can be ahead (twice the largest delay).</summary>
    private const int InputRing = 64;

    /// <summary>A side found ahead of its partner holds back at most once in this many frames (time sync).</summary>
    private const int SyncInterval = 10;

    /// <summary>Both sides hash both consoles after every this many frames and compare (out-of-step check).</summary>
    internal const int HashInterval = 60;

    /// <summary>The error a link closes with when the two devices' consoles differ.</summary>
    internal const string OutOfStep = "The two games went out of step";

    /// <summary>The error a link that requires mirroring closes with when the two sides run different games.</summary>
    public const string NeedsSameGame = "Online and Bluetooth GBA links need the same game on both sides";

    /// <summary>The error a link that requires mirroring closes with when a side couldn't start the mirrored session.</summary>
    public const string MirrorDeclined = "The fast link couldn't start on one of the two devices";

    /// <summary>
    /// Whether a GBA link must be mirrored (online and Bluetooth links, where a classic link would crawl): this side
    /// always offers mirroring, the classic lockstep never runs, and the link closes with <see cref="NeedsSameGame"/> or
    /// <see cref="MirrorDeclined"/> when a mirrored session can't start. Game Boy links ignore it. Set before
    /// connecting, and before <see cref="Attach"/>. It overrides <see cref="AllowMirroring"/> ("Classic only" applies only
    /// where a classic link can run).
    /// </summary>
    public bool RequireMirroring
    {
        get => _requireMirroring;
        set
        {
            _requireMirroring = value;
            AnnounceFlags();
        }
    }

    private volatile bool _requireMirroring;

    /// <summary><see cref="RequireMirroring"/> on a GBA game: the only link it changes.</summary>
    private bool RequiresMirror => _requireMirroring && Family == ConsoleFamily.GameBoyAdvance;

    // The family (-1: no game) and flags of the partner's last Hello, taken by the main thread with its title and hash.
    private int _helloFamily = -1;
    private byte _helloFlags;

    /// <summary>
    /// Whether a mirrored session can start, from the last <c>Hello</c> each side sent with its console attached: the
    /// same ROM, and both offer mirroring. Null until both announced one (a <c>Hello</c> sent before then says nothing).
    /// Both sides read the same two <c>Hello</c>s, so they reach the same verdict.
    /// </summary>
    private bool? CanMirror()
    {
        if (Volatile.Read(ref _announcedFamily) < 0 || (Volatile.Read(ref _announcedFlags) & AttachedFlag) == 0
            || _helloFamily < 0 || (_helloFlags & AttachedFlag) == 0 || PeerRomHash is null) return null;
        return SameRom && (Volatile.Read(ref _announcedFlags) & OffersMirroringFlag) != 0 && (_helloFlags & OffersMirroringFlag) != 0;
    }

    /// <summary>
    /// A link that requires mirroring closed: the partner may have closed first on a verdict this side reaches too, so
    /// the player learns why rather than "the connection was lost".
    /// </summary>
    private void ExplainRequiredClose()
    {
        if (!RequiresMirror) return;
        if (_declineSent || Volatile.Read(ref _peerDeclined)) _error = MirrorDeclined;
        else if (_mirror is null && CanMirror() == false) _error = NeedsSameGame;
    }

    private bool _declineSent; // main thread: this side sent Decline

    /// <summary>
    /// How far a mirrored session's start has come, 0 to 1: the console states sent and received out of their total
    /// (1 once the session runs, 0 when there is none). Until the partner's state begins to arrive it counts as the size
    /// of this side's; the bytes all moved, it stays just under 1 while the host measures round trips. Any thread may
    /// read it.
    /// </summary>
    public double MirrorStartProgress
    {
        get
        {
            if (_mirror is not { } mirror) return 0;
            if (mirror is { Partner: not null, Delay: > 0 }) return 1;
            long sendTotal = Interlocked.Read(ref _stateSendTotal), receiveTotal = Interlocked.Read(ref _stateReceiveTotal);
            long total = sendTotal + (receiveTotal > 0 ? receiveTotal : sendTotal);
            if (total == 0) return 0;
            double moved = Interlocked.Read(ref _stateSent) + Interlocked.Read(ref _stateReceivedBytes);
            return Math.Min(moved / total, 0.99);
        }
    }

    // The State payload's bytes this side sent and their total (the sending thread), and those received of the
    // partner's (the read thread), for MirrorStartProgress.
    private long _stateSent, _stateSendTotal, _stateReceivedBytes, _stateReceiveTotal;

    private sealed class Mirror(ILinkPort own)
    {
        public readonly ILinkPort Own = own;
        public ILinkPort? Partner;
        public LocalLink? Cable;
        public volatile int Delay;
        /// <summary>This side's state is all written (or its sending stopped): nothing else goes out before it.</summary>
        public volatile bool StateSent;
        /// <summary>The next frame to run.</summary>
        public int Frame;
        /// <summary>The buttons of player 0 (the host) and player 1 by frame, modulo <see cref="InputRing"/>.</summary>
        public readonly ushort[][] Inputs = [new ushort[InputRing], new ushort[InputRing]];
        /// <summary>The last frame whose buttons are known, per player.</summary>
        public readonly int[] KnownThrough = [-1, -1];
        /// <summary>The last frame this side held back to let the partner catch up.</summary>
        public int LastHold = int.MinValue / 2;
        /// <summary>Hashes of both consoles after a frame, this side's and the partner's, until compared.</summary>
        public readonly Dictionary<int, (ulong, ulong)> OwnHashes = [], PeerHashes = [];
        // The host's round trip measurements.
        public long ProbeSentAt;
        public int ProbesDone;
        public long WorstRoundTrip;
    }

    private volatile Mirror? _mirror;
    private bool _mirrorDeclined; // main thread: a session was declined or ended on this connection; it stays classic
    private readonly ConcurrentQueue<long> _probes = new(), _probeReplies = new();
    private int _peerDelay;      // the Delay the host sent (joiner), 0 until then
    // The bits of a classic word this side's console sent whose answer hasn't come (0: none), under _emulation; and
    // whether the partner's State began to arrive (read thread), after which it answers no classic word.
    private byte _awaitingReply;
    private bool _peerStateStarted;
    private bool _peerDeclined;  // the partner sent Decline
    // Classic words read so far and, of those, the ones before the partner's Decline (read thread); and the ones taken
    // off the queue (under _emulation).
    private long _transfersRead, _transfersBeforeDecline, _transfersTaken;

    /// <summary>The hidden copy of the partner's console once the session's states are loaded (tests).</summary>
    internal ILinkPort? MirrorPartner => _mirror?.Partner;

    /// <summary>True once the session can run frames: the partner's console is loaded and the input delay known.</summary>
    internal bool MirrorReady => _mirror is { Partner: not null, Delay: > 0 };

    /// <summary>The player this side plays: 0 for the host (the cable's parent on both devices), 1 for the joiner.</summary>
    private int OwnPlayer => IsHost ? 0 : 1;

    /// <summary>
    /// In a mirrored link, runs one frame of both consoles once both players' buttons for it are known, with
    /// <paramref name="ownButtons"/> (one bit per <see cref="Button"/>) taking effect <see cref="InputDelay"/> frames
    /// later. Returns false when it had to wait for the partner (nothing ran); <paramref name="complete"/> is true when
    /// a whole frame ran.
    /// </summary>
    /// <exception cref="InvalidOperationException">The link isn't mirrored.</exception>
    public bool RunMirroredFrame(int ownButtons, out bool complete)
    {
        complete = false;
        if (_mirror is null) throw new InvalidOperationException("The link isn't mirrored");
        Stalled = true; // until a frame runs
        Poll();
        if (_mirror is not { Partner: not null, Delay: > 0 } mirror)
        {
            if (_mirror is not null && _state == LinkState.Connected)
            {
                _arrived.Wait(MirrorWaitMs); // the session is still starting
                Poll();
            }
            return false; // starting, or the session ended (the app sees Mode go back to classic)
        }

        int own = OwnPlayer, peer = 1 - own;
        // This side's buttons for frame + delay go out once, on the first try of each frame: a retry after waiting
        // keeps them, whatever is held now.
        int ahead = mirror.Frame + mirror.Delay;
        if (mirror.KnownThrough[own] < ahead)
        {
            mirror.Inputs[own][ahead % InputRing] = (ushort)ownButtons;
            mirror.KnownThrough[own] = ahead;
            SendInput(ahead, (ushort)ownButtons, Advantage(mirror));
        }

        // Time sync: each side tells the other how far ahead of it it seems (Advantage); both see the same when in
        // step. A side ahead by a frame or more holds back a little, now and then, before it runs into waiting on
        // every frame, so the two don't take turns stalling.
        if ((Advantage(mirror) - Volatile.Read(ref _peerAdvantage)) / 2 >= 1 && mirror.Frame - mirror.LastHold >= SyncInterval)
        {
            mirror.LastHold = mirror.Frame;
            _arrived.Wait(MirrorWaitMs);
            Poll();
            return false;
        }

        var clock = Stopwatch.StartNew();
        while (mirror.KnownThrough[peer] < mirror.Frame)
        {
            int left = MirrorWaitMs - (int)clock.ElapsedMilliseconds;
            if (left <= 0 || _state != LinkState.Connected) return false;
            _arrived.Wait(left);
            Poll();
            if (!ReferenceEquals(_mirror, mirror)) return false; // the session ended
        }

        lock (_emulation)
        {
            ILinkPort parent = mirror.Cable!.Parent, child = mirror.Cable.Child;
            ApplyButtons((IEmulator)parent, mirror.Inputs[0][mirror.Frame % InputRing]);
            ApplyButtons((IEmulator)child, mirror.Inputs[1][mirror.Frame % InputRing]);
            LinkStepping.RunLocalFrame(parent, child);
            ((IEmulator)mirror.Partner).Audio.DiscardSamples(); // only this player's console is heard
            mirror.Frame++;
            if (mirror.Frame % HashInterval == 0)
            {
                var hashes = (StateHash.Of((ISaveStates)parent), StateHash.Of((ISaveStates)child));
                mirror.OwnHashes[mirror.Frame] = hashes;
                SendHash(mirror.Frame, hashes.Item1, hashes.Item2);
            }
        }
        complete = true;
        Stalled = false;
        CompareHashes(mirror);
        return true;
    }

    /// <summary>
    /// Compares the hashes both sides took after the same frame. Different ones end the session and the link: each
    /// player keeps playing their own console, as if the cable were pulled.
    /// </summary>
    private void CompareHashes(Mirror mirror)
    {
        if (!HashesDiffer(mirror)) return;
        _error ??= OutOfStep;
        EndMirror();
        Close();
    }

    private static bool HashesDiffer(Mirror mirror)
    {
        foreach (var (frame, peer) in mirror.PeerHashes)
        {
            if (!mirror.OwnHashes.Remove(frame, out var own)) continue;
            mirror.PeerHashes.Remove(frame);
            if (own != peer) return true;
        }
        return false;
    }

    /// <summary>
    /// The link closed: a partner that found the games out of step closes first, so its last hashes may only be read
    /// now. The player then learns why rather than "the connection was lost".
    /// </summary>
    private void CheckLastHashes()
    {
        if (_mirror is not { } mirror) return;
        while (TakeHash(out var hash)) mirror.PeerHashes[hash.Frame] = (hash.Player0, hash.Player1);
        if (HashesDiffer(mirror)) _error = OutOfStep;
    }

    /// <summary>
    /// How many frames this side seems ahead of the partner: its next frame minus the frame the partner ran when it
    /// sent its last buttons. Both sides see the same value (about the one-way latency) when in step.
    /// </summary>
    private int Advantage(Mirror mirror) => Math.Clamp(mirror.Frame - (mirror.KnownThrough[1 - OwnPlayer] - mirror.Delay), -127, 127);

    private static void ApplyButtons(IEmulator emulator, int buttons)
    {
        for (int b = 0; b < Buttons.Count; b++)
            emulator.SetButton(0, (Button)b, (buttons & (1 << b)) != 0);
    }

    /// <summary>The frames the partner is ahead of this side, as it last said (time sync).</summary>
    private int _peerAdvantage;

    /// <summary>How long <see cref="RunMirroredFrame"/> waits for the partner before giving the app its thread back.</summary>
    private const int MirrorWaitMs = 8;

    /// <summary>On the main thread, from <see cref="Poll"/>: starts, advances or declines a mirrored session.</summary>
    private void PollMirror()
    {
        while (_probes.TryDequeue(out long stamp)) SendStamp(Message.ProbeReply, stamp); // answered here, never on the read thread
        if (_state != LinkState.Connected) return;
        if (_mirror is null && RequiresMirror && CanMirror() == false)
        {
            // Online or over Bluetooth a classic GBA link would crawl: rather than run it, the link closes.
            _error ??= NeedsSameGame;
            Close();
            return;
        }
        if (_mirror is null) TryStartMirror();
        if (_mirror is not { } mirror)
        {
            while (TakeInput(out _)) { } // the first buttons of a session declined since
            while (TakeHash(out _)) { }
            // A state this side won't use: the partner started a session this side can't join.
            bool declined = false;
            while (TakeState() is not null)
                if (!declined)
                {
                    // The partner answered every word it got before its State and dropped the later ones: one still
                    // unanswered reads as unplugged, or this console would wait for its answer forever.
                    lock (_emulation)
                    {
                        ApplyDue();
                        if (_awaitingReply != 0)
                        {
                            _port?.SetReply(LinkWord.Idle(_awaitingReply));
                            _awaitingReply = 0;
                        }
                    }
                    Send(Message.Decline, 0);
                    declined = true;
                    _declineSent = true;
                    _mirrorDeclined = true; // the partner won't try again on this connection, so neither does this side
                }
            if (Volatile.Read(ref _peerDeclined)) _mirrorDeclined = true;
            if (RequiresMirror && _mirrorDeclined | declined) RevertToClassic(); // closes the link
            return;
        }
        if (Volatile.Read(ref _peerDeclined))
        {
            RevertToClassic();
            return;
        }
        int peer = 1 - OwnPlayer;
        while (TakeInput(out var input))
        {
            // Buttons arrive in order, at most twice the delay past this side's frame.
            if (input.Frame != mirror.KnownThrough[peer] + 1 || input.Frame >= mirror.Frame + InputRing)
            {
                _error ??= "The other player's buttons arrived out of order";
                Close();
                return;
            }
            mirror.Inputs[peer][input.Frame % InputRing] = input.Buttons;
            mirror.KnownThrough[peer] = input.Frame;
        }
        while (TakeHash(out var hash)) mirror.PeerHashes[hash.Frame] = (hash.Player0, hash.Player1);
        CompareHashes(mirror);
        if (_mirror is null) return;
        if (mirror.Partner is null && TakeState() is { } state && !LoadPartner(mirror, state)) return;
        if (mirror.Partner is not null && mirror.Delay == 0) ChooseDelay(mirror);
    }

    /// <summary>Starts a session when both sides offer one for the same game (Hello already refused two consoles).</summary>
    private void TryStartMirror()
    {
        if (_mirrorDeclined || Volatile.Read(ref _peerDeclined)) return;
        if (!OffersMirroring || !PeerOffersMirroring || !SameRom) return;
        if (_port is not (ILinkPort own and ISaveStates states and IEmulator)) return;

        byte[] payload;
        lock (_emulation)
        {
            // A word this console sent on the classic cable gets its answer first, or the state would hold a transfer
            // waiting for a partner that the local cable never answers. The partner answers every word it got before
            // its State, so once that begins, a word still unanswered never reached it: it reads as unplugged.
            bool peerStarted = Volatile.Read(ref _peerStateStarted); // read first: a reply sent before it is in by then
            ApplyDue();
            if (_awaitingReply != 0)
            {
                if (!peerStarted) return; // the answer is on its way; next Poll
                own.SetReply(LinkWord.Idle(_awaitingReply));
                _awaitingReply = 0;
            }
            // Off the classic cable, so a transfer waiting for the partner finishes as unplugged before the state.
            own.Disconnect(this);
            _mirror = new Mirror(own);
            ApplyDue(); // drops the classic link's words still in flight
            var start = DateTimeOffset.Now;
            long startCycles = own.Cycles;
            // The clock first, then the state: the cartridge clock's offset is saved relative to the session clock.
            (own as ISessionClock)?.UseSessionClock(new SessionClock(start, startCycles, () => own.Cycles, own.CyclesPerSecond));
            var writer = new StateWriter(1 << 20);
            states.SaveState(writer);
            payload = MirrorPayload(start, startCycles, writer.Written);
        }
        // On a thread of its own: over a slow stream (a relay on a weak uplink) the writes take seconds, and the app's
        // thread must keep emulating, polling and sending heartbeats meanwhile.
        var mirror = _mirror!;
        new Thread(() =>
        {
            SendState(payload, StateSendChunk, () => ReferenceEquals(_mirror, mirror));
            mirror.StateSent = true;
            _arrived.Release();
        }) { IsBackground = true, Name = "Network link state" }.Start();
    }

    /// <summary>
    /// The chunk the state goes out in. The app's thread waits on the stream for at most one chunk's write when it sends
    /// a heartbeat in between (2 KB is 20 ms at 100 KB/s).
    /// </summary>
    private const int StateSendChunk = 2048;

    /// <summary>
    /// The <c>State</c> payload: <c>[u8 version][i64 UTC ticks][i16 UTC offset minutes][i64 start cycles]</c>, then the
    /// console's state compressed with Brotli.
    /// </summary>
    private static byte[] MirrorPayload(DateTimeOffset start, long startCycles, ReadOnlySpan<byte> state)
    {
        var output = new MemoryStream();
        Span<byte> header = stackalloc byte[19];
        header[0] = MirrorStateVersion;
        BinaryPrimitives.WriteInt64LittleEndian(header[1..], start.UtcTicks);
        BinaryPrimitives.WriteInt16LittleEndian(header[9..], (short)start.Offset.TotalMinutes);
        BinaryPrimitives.WriteInt64LittleEndian(header[11..], startCycles);
        output.Write(header);
        using (var brotli = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
            brotli.Write(state);
        return output.ToArray();
    }

    /// <summary>Builds the partner's console from its state. False when it can't: the session is declined.</summary>
    private bool LoadPartner(Mirror mirror, byte[] payload)
    {
        try
        {
            if (payload.Length < 19 || payload[0] != MirrorStateVersion)
                throw new StateException("The other player's state is of another version");
            var offset = TimeSpan.FromMinutes(BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(9)));
            var start = new DateTimeOffset(BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(1)) + offset.Ticks, offset);
            long startCycles = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(11));
            byte[] state = Decompress(payload.AsSpan(19));

            if (_mirrorPartnerFactory?.Invoke() is not (ILinkPort partner and ISaveStates states and IEmulator emulator)
                || emulator.Family != Family)
                throw new StateException("This side can't build the other player's console");
            // The partner's session clock first, then its state (see TryStartMirror).
            (partner as ISessionClock)?.UseSessionClock(new SessionClock(start, startCycles, () => partner.Cycles, partner.CyclesPerSecond));
            states.LoadState(new StateReader(state));
            lock (_emulation)
            {
                mirror.Partner = partner;
                // The host's console is the parent on both devices; a fresh cable, as its offset isn't in any state.
                mirror.Cable = IsHost ? new LocalLink(mirror.Own, partner) : new LocalLink(partner, mirror.Own);
            }
            return true;
        }
        catch (Exception ex) when (ex is StateException or InvalidDataException or IOException or InvalidOperationException
                                       or ArgumentException or NotSupportedException)
        {
            Debug.WriteLine($"Mirrored link declined: {ex.Message}");
            Send(Message.Decline, 0);
            _declineSent = true;
            RevertToClassic();
            return false;
        }
    }

    private static byte[] Decompress(ReadOnlySpan<byte> compressed)
    {
        using var brotli = new BrotliStream(new MemoryStream(compressed.ToArray()), CompressionMode.Decompress);
        var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = brotli.Read(buffer)) > 0)
        {
            output.Write(buffer, 0, read);
            if (output.Length > MaxStatePayload * 4L) throw new InvalidDataException("The other player's state is too large");
        }
        return output.ToArray();
    }

    /// <summary>
    /// The host measures <see cref="Probes"/> round trips one after the other, chooses the delay from the slowest and
    /// sends it; the joiner takes the
    /// host's. Then the first frames' buttons (none) go out, and the session can run.
    /// </summary>
    private void ChooseDelay(Mirror mirror)
    {
        // Probes, the delay and the first buttons go out after this side's state: queued behind it, a probe would
        // measure the state's transfer instead of the round trip.
        if (!mirror.StateSent) return;
        int delay;
        if (IsHost)
        {
            while (_probeReplies.TryDequeue(out long stamp))
                if (stamp == mirror.ProbeSentAt)
                {
                    // The first probe isn't counted: a packet transport (Bluetooth) may still be sending this side's
                    // state, queued ahead of it, which would make it a measure of the state's transfer.
                    if (mirror.ProbesDone > 0) mirror.WorstRoundTrip = Math.Max(mirror.WorstRoundTrip, Stopwatch.GetTimestamp() - stamp);
                    mirror.ProbesDone++;
                    mirror.ProbeSentAt = 0;
                }
            if (mirror.ProbesDone < Probes + 1) // a first one, not counted, then the measured ones
            {
                if (mirror.ProbeSentAt == 0)
                {
                    mirror.ProbeSentAt = Stopwatch.GetTimestamp();
                    SendStamp(Message.Probe, mirror.ProbeSentAt);
                }
                return;
            }
            delay = DelayFor(TimeSpan.FromSeconds((double)mirror.WorstRoundTrip / Stopwatch.Frequency), mirror.Own);
            Span<byte> message = [(byte)Message.Delay, (byte)delay];
            Write(message);
        }
        else
        {
            delay = Volatile.Read(ref _peerDelay);
            if (delay is < MinInputDelay or > MaxInputDelay) return; // not here yet
        }
        mirror.Delay = delay;
        // Nobody presses anything in the first frames; sending them says this side is ready.
        for (int frame = 0; frame < delay; frame++) SendInput(frame, 0);
        mirror.KnownThrough[OwnPlayer] = delay - 1;
    }

    /// <summary>
    /// The input delay for a round trip: the frames a message takes one way, rounded up, plus one so the buttons are
    /// there before they are needed; between <see cref="MinInputDelay"/> and <see cref="MaxInputDelay"/>.
    /// </summary>
    internal static int DelayFor(TimeSpan roundTrip, ILinkPort port)
    {
        double frameSeconds = (double)port.CyclesPerFrame / port.CyclesPerSecond;
        int frames = (int)Math.Ceiling(roundTrip.TotalSeconds / 2 / frameSeconds) + 1;
        return Math.Clamp(frames, MinInputDelay, MaxInputDelay);
    }

    private void SendStamp(Message type, long stamp)
    {
        Span<byte> message = stackalloc byte[9];
        message[0] = (byte)type;
        BinaryPrimitives.WriteInt64LittleEndian(message[1..], stamp);
        Write(message);
    }

    /// <summary>
    /// A session that never ran a frame is called off: this side's console goes back on the classic cable, or, on a
    /// link that requires mirroring, the link closes with <see cref="MirrorDeclined"/>.
    /// </summary>
    private void RevertToClassic()
    {
        bool required = RequiresMirror; // before EndMirror: the family is the attached console's
        lock (_emulation) ApplyDue();   // while the session still stands: drops the words its partner gave up on
        EndMirror();
        _mirrorDeclined = true;
        if (required)
        {
            _error ??= MirrorDeclined;
            Close();
            return;
        }
        lock (_emulation)
            if (_port is { } port && _state == LinkState.Connected)
            {
                port.PlayerId = OwnPlayer;
                port.Cable = this;
            }
    }

    /// <summary>
    /// Ends the session, if any: the partner's copy is dropped and this side's console, unplugged from the local cable,
    /// goes back to the host's clock (its cartridge clock catches up with it) and keeps running alone.
    /// </summary>
    private void EndMirror()
    {
        lock (_emulation)
        {
            if (_mirror is not { } mirror) return;
            _mirror = null;
            mirror.Cable?.Disconnect();
            (mirror.Partner as ISessionClock)?.UseSessionClock(null);
            (mirror.Own as ISessionClock)?.UseSessionClock(null);
        }
        _mirrorDeclined = true;
    }
}
