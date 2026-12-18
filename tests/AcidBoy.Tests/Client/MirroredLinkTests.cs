using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.GB.Link;
using AcidBoy.Tests.GBA;
using Xunit.Abstractions;

namespace AcidBoy.Tests.Client;

/// <summary>Mirrored network links: each side runs both GBA consoles and the network carries buttons.</summary>
public class MirroredLinkTests(ITestOutputHelper output)
{
    private static GameBoyAdvance Gba(byte[]? rom = null) =>
        new(GbaCartridge.Load(rom ?? GbaTestRoms.Create([0xE1A00000, GbaTestRoms.ArmBranchToSelf])), new EmulatorOptions());

    private static (NetworkLink Host, NetworkLink Join) Pair(Stream a, Stream b, byte[]? hash = null, byte[]? joinHash = null)
    {
        hash ??= Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        var host = NetworkLink.Connect(_ => Task.FromResult(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoyAdvance);
        var join = NetworkLink.Connect(_ => Task.FromResult(b), "JOIN", joinHash ?? hash, isHost: false, "test", ConsoleFamily.GameBoyAdvance);
        return (host, join);
    }

    internal static void WaitFor(Func<bool> condition, NetworkLink a, NetworkLink b, int timeoutMs = 5000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("the links did not reach the expected state");
            a.Poll();
            b.Poll();
            Thread.Sleep(2);
        }
    }

    [Fact]
    public void Hello_Says_Whether_A_Side_Offers_A_Mirrored_Link()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join) = Pair(a, b);
        using (host)
        using (join)
        {
            WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);
            Assert.False(host.PeerOffersMirroring); // no console, no factory yet

            host.MirrorPartnerFactory = () => Gba();
            host.Attach(Gba());
            Assert.True(host.OffersMirroring);
            WaitFor(() => join.PeerOffersMirroring, host, join);

            host.AllowMirroring = false; // the apps' "Classic only", even when set after connecting
            Assert.False(host.OffersMirroring);
            WaitFor(() => !join.PeerOffersMirroring, host, join);

            host.AllowMirroring = true;
            WaitFor(() => join.PeerOffersMirroring, host, join);
            host.Attach(null); // no console: nothing to mirror
            WaitFor(() => !join.PeerOffersMirroring, host, join);
            Assert.Equal(LinkState.Connected, host.State);
        }
    }

    [Fact]
    public void A_Console_Without_States_Does_Not_Offer_Mirroring()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join) = Pair(a, b);
        using (host)
        using (join)
        {
            host.MirrorPartnerFactory = () => Gba();
            host.Attach(new LinkPortTests.FakePort(LinkWord.Idle(16)));
            Assert.False(host.OffersMirroring);
        }
    }

    /// <summary>Records the size of every write, to check that no message is larger than a packet transport takes.</summary>
    private sealed class WriteSizes(Stream inner) : Stream
    {
        public int Largest;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Largest = Math.Max(Largest, buffer.Length);
            inner.Write(buffer);
        }

        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Waits for <paramref name="condition"/> without polling the links (a poll takes what arrived).</summary>
    private static void Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 5000) throw new TimeoutException("nothing arrived");
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void A_State_Travels_In_Small_Chunks_And_Arrives_Whole()
    {
        var (a, b) = DuplexStream.CreatePair();
        var sizes = new WriteSizes(a);
        var (host, join) = Pair(sizes, b);
        using (host)
        using (join)
        {
            WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);
            var payload = new byte[100_000];
            new Random(5).NextBytes(payload);
            byte[] small = [1, 2, 3];

            host.SendState(payload);
            host.SendState(small);
            byte[]? first = null;
            // No Poll here: it would take the states (and decline them, as no session started).
            Until(() => (first ??= join.TakeState()) is not null);
            Assert.Equal(payload, first);
            byte[]? second = null;
            Until(() => (second ??= join.TakeState()) is not null);
            Assert.Equal(small, second);
            Assert.Null(join.TakeState());
            Assert.InRange(sizes.Largest, 1, NetworkLink.MaxStateMessage);
            Assert.Equal(LinkState.Connected, join.State);
        }
    }

    [Fact]
    public void Buttons_And_Hashes_Arrive_In_Order()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join) = Pair(a, b);
        using (host)
        using (join)
        {
            WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);
            for (int frame = 0; frame < 100; frame++) host.SendInput(frame, (ushort)(frame * 7 & 0x3FF));
            join.SendHash(59, 0x0123456789ABCDEF, ulong.MaxValue);

            var inputs = new List<(int, ushort)>();
            Until(() =>
            {
                while (join.TakeInput(out var input)) inputs.Add(input);
                return inputs.Count == 100;
            });
            Assert.Equal(Enumerable.Range(0, 100).Select(f => (f, (ushort)(f * 7 & 0x3FF))), inputs);

            (int, ulong, ulong) hash = default;
            Until(() => host.TakeHash(out hash));
            Assert.Equal((59, 0x0123456789ABCDEFUL, ulong.MaxValue), hash);
            Assert.False(host.TakeHash(out _));
        }
    }

    /// <summary>Two links over <paramref name="a"/>/<paramref name="b"/> with a GBA each, mirroring allowed on both.</summary>
    internal static (NetworkLink Host, NetworkLink Join, GameBoyAdvance Parent, GameBoyAdvance Child) Linked(Stream a, Stream b,
        uint[]? program = null, Func<IEmulator>? joinFactory = null, byte[]? joinHash = null)
    {
        // Both sides run the same ROM (a mirrored link needs it); the parent's is told to send (SetSender).
        var (host, join) = Pair(a, b, joinHash: joinHash);
        GameBoyAdvance parent = GbaLinkTests.Console(program), child = GbaLinkTests.Console(program);
        if (program is not null) SetSender(parent);
        host.MirrorPartnerFactory = () => GbaLinkTests.Console(program);
        join.MirrorPartnerFactory = joinFactory ?? (() => GbaLinkTests.Console(program));
        host.Attach(parent);
        join.Attach(child);
        return (host, join, parent, child);
    }

    [Fact]
    public void Both_Sides_Start_A_Session_With_The_Same_Two_Consoles()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join, parent, child) = Linked(a, b);
        using (host)
        using (join)
        {
            WaitFor(() => host.MirrorReady && join.MirrorReady, host, join);
            Assert.Equal(LinkMode.Mirrored, host.Mode);
            Assert.Equal(LinkMode.Mirrored, join.Mode);
            Assert.Equal(host.InputDelay, join.InputDelay); // the joiner takes the host's
            Assert.InRange(host.InputDelay, NetworkLink.MinInputDelay, 2);
            // Each side's copy of the partner's console is the partner's console.
            Assert.Equal(StateHash.Of(child), StateHash.Of((ISaveStates)host.MirrorPartner!));
            Assert.Equal(StateHash.Of(parent), StateHash.Of((ISaveStates)join.MirrorPartner!));
            Assert.Equal((0, 1), (parent.PlayerId, child.PlayerId));
            Assert.Equal(1, host.MirrorPartner!.PlayerId);
            Assert.Equal(0, join.MirrorPartner!.PlayerId);
        }
    }

    [Theory]
    [InlineData(20, 3)]
    [InlineData(80, 6)]
    [InlineData(150, 10)]
    [InlineData(250, 12)]
    public void The_Host_Chooses_The_Input_Delay_From_Round_Trips(int oneWayMs, int expected)
    {
        var (a, b) = LatencyStream.CreatePair(TimeSpan.FromMilliseconds(oneWayMs));
        var (host, join, _, _) = Linked(a, b);
        using (host)
        using (join)
        {
            WaitFor(() => host.MirrorReady && join.MirrorReady, host, join, 10_000);
            Assert.Equal(host.InputDelay, join.InputDelay);
            // The test's own polling adds a little to the round trips.
            Assert.InRange(host.InputDelay, expected, Math.Min(expected + 2, NetworkLink.MaxInputDelay));
        }
    }

    [Fact]
    public void One_Slow_Round_Trip_Among_The_Probes_Raises_The_Input_Delay()
    {
        // 5 ms each way, but the joiner's fifth probe answer (type 14, a 9-byte message) takes 100 ms more: a Wi-Fi
        // spike. Taking the fastest round trip would give 2 frames, and every such spike would stall the game.
        var (rawA, rawB) = DuplexStream.CreatePair();
        int answers = 0;
        var a = new LatencyStream(rawA, TimeSpan.FromMilliseconds(5));
        var b = new LatencyStream(rawB, TimeSpan.FromMilliseconds(5),
            data => data is [14, ..] && data.Length == 9 && Interlocked.Increment(ref answers) == 5 ? TimeSpan.FromMilliseconds(100) : TimeSpan.Zero);
        var (host, join, _, _) = Linked(a, b);
        using (host)
        using (join)
        {
            WaitFor(() => host.MirrorReady && join.MirrorReady, host, join, 10_000);
            Assert.Equal(NetworkLink.Probes + 1, Volatile.Read(ref answers)); // the first one isn't counted
            // At least 110 ms: 55 ms one way is 4 frames, plus one.
            Assert.InRange(host.InputDelay, 5, NetworkLink.MaxInputDelay);
            Assert.Equal(host.InputDelay, join.InputDelay);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void A_Session_That_Starts_While_Words_Cross_The_Classic_Link_Starts_From_A_Clean_Point(int oneWayMs)
    {
        // The apps run classic frames until they see the mode change, so the session starts inside Run's Poll, often
        // while the parent waits for the answer to a word.
        var (a, b) = oneWayMs == 0 ? ((Stream, Stream))DuplexStream.CreatePair() : LatencyStream.CreatePair(TimeSpan.FromMilliseconds(oneWayMs));
        var (host, join, parent, child) = Linked(a, b, Sender());
        host.AllowMirroring = join.AllowMirroring = false;
        using (host)
        using (join)
        {
            WaitFor(() => parent.Cable == host && child.Cable == join, host, join);
            var clock = Stopwatch.StartNew();
            var sides = new (NetworkLink Link, GameBoyAdvance Gba)[] { (host, parent), (join, child) };
            Parallel.For(0, 2, i =>
            {
                var (link, gba) = sides[i];
                while (!link.MirrorReady && clock.ElapsedMilliseconds < 10_000)
                {
                    if (clock.ElapsedMilliseconds > 300) link.AllowMirroring = true; // words are flowing by now
                    if (link.Mode == LinkMode.Classic) LinkStepping.RunNetworkFrame(link, gba, 2, out _);
                    else link.Poll();
                }
            });
            Assert.True(host.MirrorReady && join.MirrorReady, "no session started");
            Assert.Equal(StateHash.Of(child), StateHash.Of((ISaveStates)host.MirrorPartner!));
            Assert.Equal(StateHash.Of(parent), StateHash.Of((ISaveStates)join.MirrorPartner!));

            long words = parent.TransferRequests;
            RunMirrored(host, join, 60);
            Assert.True(parent.TransferRequests - words > 60 * 3, $"only {parent.TransferRequests - words} words: waiting {parent.WaitingForLink}");
            Assert.Equal(StateHash.Of(parent), StateHash.Of((ISaveStates)join.MirrorPartner!));
            Assert.Equal(StateHash.Of(child), StateHash.Of((ISaveStates)host.MirrorPartner!));
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("test", now.Offset, "test", "test");
    }

    [Fact]
    public void Each_Cartridge_Clock_Reads_The_Same_On_Both_Devices()
    {
        // A game with the cartridge clock (Seiko's library ID in the ROM). The devices' clocks and time zones differ, and
        // each game set its own time: each console's copy on the other device must read exactly what the console reads.
        byte[] rom = GbaTestRoms.Create([0xE1A00000, GbaTestRoms.ArmBranchToSelf]);
        "SIIRTC_V"u8.CopyTo(rom.AsSpan(0x200));
        GameBoyAdvance Make(TimeProvider time) => new(GbaCartridge.Load(rom, time), new EmulatorOptions());
        var (a, b) = DuplexStream.CreatePair();
        var (host, join) = Pair(a, b);
        using (host)
        using (join)
        {
            GameBoyAdvance parent = Make(new FixedTime(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.FromHours(-6))));
            GameBoyAdvance child = Make(new FixedTime(new DateTimeOffset(2026, 12, 17, 4, 30, 0, TimeSpan.FromHours(9))));
            Assert.True(parent.Cartridge.HasRtc);
            parent.Cartridge.Clock!.Set(new DateTime(2004, 5, 1, 10, 0, 0));
            child.Cartridge.Clock!.Set(new DateTime(2005, 9, 15, 22, 45, 0));
            host.MirrorPartnerFactory = join.MirrorPartnerFactory = () => Make(TimeProvider.System); // a third clock
            host.Attach(parent);
            join.Attach(child);
            WaitFor(() => host.MirrorReady && join.MirrorReady, host, join);

            var parentCopy = (GameBoyAdvance)join.MirrorPartner!;
            var childCopy = (GameBoyAdvance)host.MirrorPartner!;
            Assert.Equal(StateHash.Of(parent), StateHash.Of(parentCopy));
            Assert.Equal(StateHash.Of(child), StateHash.Of(childCopy));
            Assert.Equal(parent.Cartridge.Clock.Now, parentCopy.Cartridge.Clock!.Now);
            Assert.Equal(child.Cartridge.Clock.Now, childCopy.Cartridge.Clock!.Now);
            Assert.InRange(parent.Cartridge.Clock.Now, new DateTime(2004, 5, 1, 9, 59, 59), new DateTime(2004, 5, 1, 10, 0, 1)); // no jump
        }
    }

    [Fact]
    public void A_State_That_Will_Not_Load_Leaves_Both_Sides_On_The_Classic_Link()
    {
        // The joiner's copy of the host's console refuses its state (as a console on the HLE BIOS refuses a state from
        // one on Nintendo's BIOS): both sides go back to classic and still swap Multiplayer words.
        var (a, b) = DuplexStream.CreatePair();
        var other = GbaTestRoms.Create([0xE1A00000, 0xE1A00000, GbaTestRoms.ArmBranchToSelf], title: "OTHER");
        var (host, join, parent, child) = Linked(a, b, joinFactory: () => Gba(other));
        using (host)
        using (join)
        {
            WaitFor(() => host.PeerOffersMirroring && join.PeerOffersMirroring && host.SameRom && join.SameRom, host, join);
            WaitFor(() => host.Mode == LinkMode.Classic && join.Mode == LinkMode.Classic && parent.Cable == host && child.Cable == join,
                host, join);
            Assert.Equal(LinkState.Connected, host.State);
            Assert.Equal((0, 1), (parent.PlayerId, child.PlayerId));
            for (int i = 0; i < 20; i++) // nothing starts again on this connection
            {
                host.Poll();
                join.Poll();
                Thread.Sleep(2);
            }
            Assert.Equal(LinkMode.Classic, host.Mode);
            Assert.Equal(LinkMode.Classic, join.Mode);

            var clock = Stopwatch.StartNew();
            for (int k = 0; k < 5; k++)
            {
                GbaLinkTests.Start(parent, child, k);
                while (!GbaLinkTests.Done(parent, child, k))
                {
                    Assert.True(clock.ElapsedMilliseconds < 20_000, $"transfer {k} never finished");
                    LinkStepping.RunNetworkFrame(host, parent, 5, out _);
                    LinkStepping.RunNetworkFrame(join, child, 5, out _);
                }
                GbaLinkTests.AssertWords(parent, child, k);
            }
        }
    }

    [Fact]
    public void A_Side_That_Does_Not_Allow_Mirroring_Keeps_The_Link_Classic()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join, _, _) = Linked(a, b);
        join.AllowMirroring = false;
        using (host)
        using (join)
        {
            WaitFor(() => host.PeerRomHash is not null && join.PeerRomHash is not null && host.Family is not null, host, join);
            for (int i = 0; i < 50; i++)
            {
                host.Poll();
                join.Poll();
                Thread.Sleep(2);
            }
            Assert.Equal(LinkMode.Classic, host.Mode);
            Assert.Equal(LinkMode.Classic, join.Mode);
        }
    }

    [Fact]
    public void A_Link_That_Requires_Mirroring_Mirrors_Even_When_Classic_Only_Is_Set()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join, _, _) = Linked(a, b);
        host.AllowMirroring = join.AllowMirroring = false; // "Classic only" means nothing where classic can't run
        host.RequireMirroring = join.RequireMirroring = true;
        using (host)
        using (join)
        {
            Assert.True(host.OffersMirroring);
            WaitFor(() => host.MirrorReady && join.MirrorReady, host, join);
            Assert.Equal(LinkMode.Mirrored, host.Mode);
            Assert.Equal(LinkMode.Mirrored, join.Mode);
        }
    }

    /// <summary>
    /// One ROM for both players. The console marked by <see cref="SetSender"/> (a word in IWRAM) is a Multiplayer
    /// parent that sends a counting word, waits for the transfer and pauses a little, over and over (as Emerald's Cable
    /// Club does: several words a frame); the other idles and answers.
    /// </summary>
    internal static uint[] Sender()
    {
        const uint Base = GbaTestRoms.CodeAddress;
        return
        [
            ArmAsm.Mov(0, 0x04000000),
            ArmAsm.Add(2, 0, ArmAsm.Imm(0x100)),
            ArmAsm.Mov(1, 0x6000),
            ArmAsm.Add(1, 1, ArmAsm.Imm(0x83)),                                 // SIOCNT: Multiplayer, 115200 bps, start
            ArmAsm.Mov(6, 0x03000000),
            ArmAsm.Ldr(6, 6),                                                   // the sender mark
            ArmAsm.Cmp(6, ArmAsm.Imm(0)),
            ArmAsm.B(Base + 7 * 4, Base + 18 * 4, cond: ArmAsm.Cond.Eq),       // not the sender: idle
            ArmAsm.Add(5, 5, ArmAsm.Imm(1)),                                    // loop: the next word
            ArmAsm.HalfTransfer(ArmAsm.HalfKind.Strh, 5, 2, 0x2A),              // SIOMLTSEND
            ArmAsm.HalfTransfer(ArmAsm.HalfKind.Strh, 1, 2, 0x28),              // start a transfer
            ArmAsm.HalfTransfer(ArmAsm.HalfKind.Ldrh, 3, 2, 0x28),              // wait: until it is done
            ArmAsm.Data(ArmAsm.Op.Tst, 0, 3, ArmAsm.Imm(0x80), s: true),
            ArmAsm.B(Base + 13 * 4, Base + 11 * 4, cond: ArmAsm.Cond.Ne),
            ArmAsm.Mov(4, 0x800),
            ArmAsm.Sub(4, 4, ArmAsm.Imm(1), s: true),                           // pause
            ArmAsm.B(Base + 16 * 4, Base + 15 * 4, cond: ArmAsm.Cond.Ne),
            ArmAsm.B(Base + 17 * 4, Base + 8 * 4),
            GbaTestRoms.ArmBranchToSelf,                                        // idle
        ];
    }

    /// <summary>Marks the console running <see cref="Sender"/> that sends.</summary>
    internal static void SetSender(GameBoyAdvance gba) => gba.Bus.Write32(0x03000000, 1, Access.NonSequential);

    private static int HostButtons(int frame) => frame % 7 == 0 ? 1 << (int)Button.A : frame % 11 == 0 ? 1 << (int)Button.Start : 0;
    private static int JoinButtons(int frame) => frame % 5 == 0 ? 1 << (int)Button.B : frame % 13 == 0 ? 1 << (int)Button.L : 0;

    private static void Press(IEmulator emulator, int buttons)
    {
        for (int b = 0; b < AcidBoy.Core.Buttons.Count; b++) emulator.SetButton(0, (Button)b, (buttons & 1 << b) != 0);
    }

    /// <summary>
    /// Runs both sides on threads of their own, as two apps would, until each ran <paramref name="frames"/> mirrored
    /// frames with the test's button patterns. Gives the seconds taken once the session was ready.
    /// </summary>
    private static double RunMirrored(NetworkLink host, NetworkLink join, int frames, int timeoutMs = 30_000)
    {
        WaitFor(() => host.MirrorReady && join.MirrorReady, host, join, 10_000);
        var clock = Stopwatch.StartNew();
        var done = new bool[2];
        var sides = new (NetworkLink Link, Func<int, int> Buttons)[] { (host, HostButtons), (join, JoinButtons) };
        Parallel.For(0, 2, i =>
        {
            var (link, buttons) = sides[i];
            int ran = 0;
            while (!(Volatile.Read(ref done[0]) && Volatile.Read(ref done[1])) && clock.ElapsedMilliseconds < timeoutMs)
            {
                if (ran == frames)
                {
                    Volatile.Write(ref done[i], true);
                    link.Poll(); // still answers its partner
                    Thread.Sleep(1);
                    continue;
                }
                if (link.Mode != LinkMode.Mirrored) break;
                if (link.RunMirroredFrame(buttons(ran), out bool complete) && complete) ran++;
            }
        });
        Assert.True(done[0] && done[1], $"the session stopped: host {host.State} {host.Error}, join {join.State} {join.Error}");
        return clock.Elapsed.TotalSeconds;
    }

    /// <summary>The same two programs on a plain local cable, with the buttons each side gave applied <paramref name="delay"/> frames later.</summary>
    private static (GameBoyAdvance Parent, GameBoyAdvance Child) RunLocal(int frames, int delay)
    {
        GameBoyAdvance parent = GbaLinkTests.Console(Sender()), child = GbaLinkTests.Console(Sender());
        SetSender(parent);
        _ = new LocalLink(parent, child);
        for (int frame = 0; frame < frames; frame++)
        {
            Press(parent, frame < delay ? 0 : HostButtons(frame - delay));
            Press(child, frame < delay ? 0 : JoinButtons(frame - delay));
            LinkStepping.RunLocalFrame(parent, child);
        }
        return (parent, child);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(80)]
    [InlineData(150)]
    public void Mirrored_Frames_Run_Like_A_Local_Cable_At_Full_Speed(int oneWayMs)
    {
        const int Frames = 120;
        var (a, b) = oneWayMs == 0 ? ((Stream, Stream))DuplexStream.CreatePair() : LatencyStream.CreatePair(TimeSpan.FromMilliseconds(oneWayMs));
        var (host, join, parent, child) = Linked(a, b, Sender());
        using (host)
        using (join)
        {
            long words = parent.TransferRequests;
            double seconds = RunMirrored(host, join, Frames);
            Assert.False(host.Stalled); // the last call ran a frame
            output.WriteLine($"{oneWayMs} ms one way: input delay {host.InputDelay}, {Frames / seconds:F0} frames a second");

            Assert.True(parent.TransferRequests - words > Frames * 3, $"only {parent.TransferRequests - words} words");
            // The hashes taken after frames 60 and 120 agreed: still linked.
            WaitFor(() => { host.Poll(); join.Poll(); return true; }, host, join);
            Assert.Equal((LinkState.Connected, null), (host.State, host.Error));
            Assert.Equal((LinkState.Connected, null), (join.State, join.Error));
            // Both devices ran the same two consoles, exactly as one local cable would with the delayed buttons.
            var (localParent, localChild) = RunLocal(Frames, host.InputDelay);
            Assert.Equal(StateHash.Of(localParent), StateHash.Of(parent));
            Assert.Equal(StateHash.Of(localChild), StateHash.Of(child));
            Assert.Equal(StateHash.Of(parent), StateHash.Of((ISaveStates)join.MirrorPartner!));
            Assert.Equal(StateHash.Of(child), StateHash.Of((ISaveStates)host.MirrorPartner!));
            Assert.Equal(localChild.Io.Read16(0x120), child.Io.Read16(0x120)); // SIOMULTI0: the parent's last word
            // Latency costs input lag, not speed: 120 frames take about two seconds even at 150 ms one way.
            Assert.True(seconds < 6, $"{Frames} frames took {seconds:F1} s");
        }
    }

    /// <summary>A stream whose writes take as long as <paramref name="bytesPerSecond"/> allows, as a socket's do once its buffer is full.</summary>
    private sealed class Throttled(Stream inner, int bytesPerSecond) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Thread.Sleep(buffer.Length * 1000 / bytesPerSecond);
            inner.Write(buffer);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void A_Slow_Stream_Does_Not_Hold_Up_The_Apps_Thread_While_The_State_Goes_Out()
    {
        // 64 KB of noise in EWRAM: a state that doesn't compress, ~3.5 s at 20 KB/s. Sent from the app's thread, one Poll
        // took all of it.
        static GameBoyAdvance Noisy()
        {
            var gba = GbaLinkTests.Console();
            var random = new Random(1);
            for (uint offset = 0; offset < 64 * 1024; offset += 4) gba.Bus.Write32(0x02000000 + offset, (uint)random.Next(), Access.NonSequential);
            return gba;
        }

        var (rawA, rawB) = DuplexStream.CreatePair();
        var (host, join) = Pair(new Throttled(rawA, 20_000), new Throttled(rawB, 20_000));
        using (host)
        using (join)
        {
            host.UnresponsiveTimeout = join.UnresponsiveTimeout = TimeSpan.FromSeconds(2); // heartbeats keep both alive meanwhile
            host.MirrorPartnerFactory = join.MirrorPartnerFactory = () => GbaLinkTests.Console();
            host.Attach(Noisy());
            join.Attach(Noisy());
            var clock = Stopwatch.StartNew();
            var longest = new double[2];
            var sides = new[] { host, join };
            Parallel.For(0, 2, i =>
            {
                while (!sides[i].MirrorReady && sides[i].State != LinkState.Closed && clock.ElapsedMilliseconds < 30_000)
                {
                    var poll = Stopwatch.StartNew();
                    sides[i].Poll();
                    longest[i] = Math.Max(longest[i], poll.Elapsed.TotalMilliseconds);
                    Thread.Sleep(2);
                }
            });
            output.WriteLine($"ready after {clock.ElapsedMilliseconds} ms; longest Poll {longest[0]:F0} / {longest[1]:F0} ms");
            Assert.True(host.MirrorReady && join.MirrorReady, $"host {host.State} {host.Error}, join {join.State} {join.Error}");
            Assert.True(clock.ElapsedMilliseconds > 2500, "the transfer was meant to outlast the timeout");
            // At most one 2 KB chunk's write (100 ms here) before a heartbeat gets its turn.
            Assert.All(longest, ms => Assert.True(ms < 250, $"a Poll took {ms:F0} ms"));
        }
    }

    [Fact]
    public void A_State_Still_Queued_In_A_Packet_Transport_Does_Not_Raise_The_Input_Delay()
    {
        // Bluetooth LE: 244-byte packets, 12 ms each. PacketStream queues writes, so the host's state (64 KB of noise
        // that doesn't compress) is still going out when the joiner's arrived and the host starts probing.
        PacketStream? a = null, b = null;
        a = new PacketStream(async (packet, ct) => { await Task.Delay(12, ct); b!.Receive(packet.Span); }, 244);
        b = new PacketStream(async (packet, ct) => { await Task.Delay(12, ct); a.Receive(packet.Span); }, 244);
        var (host, join) = Pair(a, b);
        using (host)
        using (join)
        {
            host.MirrorPartnerFactory = join.MirrorPartnerFactory = () => GbaLinkTests.Console();
            var noisy = GbaLinkTests.Console();
            var random = new Random(1);
            for (uint offset = 0; offset < 64 * 1024; offset += 4) noisy.Bus.Write32(0x02000000 + offset, (uint)random.Next(), Access.NonSequential);
            host.Attach(noisy);
            join.Attach(GbaLinkTests.Console());
            WaitFor(() => host.MirrorReady && join.MirrorReady, host, join, 30_000);
            output.WriteLine($"input delay {host.InputDelay}");
            Assert.InRange(host.InputDelay, NetworkLink.MinInputDelay, 4); // 12 when the first probe waited behind the state
        }
    }

    [Fact]
    public void The_Start_Progress_Rises_To_One()
    {
        var (a, b) = LatencyStream.CreatePair(TimeSpan.FromMilliseconds(40));
        var (host, join) = Pair(a, b);
        using (host)
        using (join)
        {
            Assert.Equal(0, host.MirrorStartProgress); // no session
            host.MirrorPartnerFactory = join.MirrorPartnerFactory = () => Gba();
            host.Attach(Gba());
            join.Attach(Gba());
            var seen = new List<double>();
            WaitFor(() =>
            {
                seen.Add(host.MirrorStartProgress);
                seen.Add(join.MirrorStartProgress);
                return host.MirrorReady && join.MirrorReady;
            }, host, join, 10_000);
            Assert.All(seen, p => Assert.InRange(p, 0, 1));
            Assert.Contains(seen, p => p is > 0 and < 1); // the states were on their way
            Assert.Equal(1, host.MirrorStartProgress);
            Assert.Equal(1, join.MirrorStartProgress);
        }
    }

    [Fact]
    public void A_Quarter_Second_Each_Way_Takes_The_Largest_Delay_And_Keeps_Most_Of_The_Speed()
    {
        const int Frames = 240;
        var (a, b) = LatencyStream.CreatePair(TimeSpan.FromMilliseconds(250));
        var (host, join, _, _) = Linked(a, b, Sender());
        using (host)
        using (join)
        {
            double seconds = RunMirrored(host, join, Frames);
            output.WriteLine($"250 ms one way: input delay {host.InputDelay}, {Frames / seconds:F0} frames a second");
            Assert.Equal(NetworkLink.MaxInputDelay, host.InputDelay);
            Assert.Equal(12, NetworkLink.MaxInputDelay);
            // Each side may run 2 x 12 frames per 500 ms round trip: at most 48 a second, 80% of full speed.
            Assert.True(Frames / seconds > 40, $"{Frames / seconds:F0} frames a second");
        }
    }

    [Fact]
    public void Games_That_Go_Out_Of_Step_End_The_Link_And_Each_Player_Keeps_Their_Own()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join, parent, child) = Linked(a, b, Sender());
        using (host)
        using (join)
        {
            WaitFor(() => host.MirrorReady && join.MirrorReady, host, join);
            // The host's copy of the joiner's console changes on the host's device only.
            ((GameBoyAdvance)host.MirrorPartner!).Bus.Write32(0x03000100, 0xDEADBEEF, Access.NonSequential);
            string?[] errors = [null, null];
            host.Closed += link => errors[0] = link.Error;
            join.Closed += link => errors[1] = link.Error;

            var sides = new[] { host, join };
            Parallel.For(0, 2, i =>
            {
                var link = sides[i];
                var clock = Stopwatch.StartNew();
                while (link.Mode == LinkMode.Mirrored && clock.ElapsedMilliseconds < 10_000) link.RunMirroredFrame(0, out _);
                while (link.State != LinkState.Closed && clock.ElapsedMilliseconds < 10_000) link.Poll();
                link.Poll(); // raises Closed
            });

            Assert.All(errors, error => Assert.Equal(NetworkLink.OutOfStep, error));
            Assert.Equal(LinkMode.Classic, host.Mode);
            Assert.Null(host.MirrorPartner);
            Assert.Null(join.MirrorPartner);
            // Unplugged, each console runs on alone.
            Assert.Null(parent.Cable);
            Assert.Null(child.Cable);
            long before = child.Cycles;
            child.RunFrame();
            parent.RunFrame();
            Assert.True(child.Cycles > before);
        }
    }

    [Fact]
    public void Different_Games_Link_Classic()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join, parent, child) = Linked(a, b, joinHash: Enumerable.Repeat((byte)0xEE, NetworkLink.RomHashSize).ToArray());
        using (host)
        using (join)
        {
            WaitFor(() => host.PeerOffersMirroring && join.PeerOffersMirroring && host.PeerRomHash is not null && join.PeerRomHash is not null
                          && parent.Cable == host && child.Cable == join, host, join);
            Assert.False(host.SameRom);
            for (int i = 0; i < 20; i++)
            {
                host.Poll();
                join.Poll();
                Thread.Sleep(2);
            }
            Assert.Equal(LinkMode.Classic, host.Mode);
            Assert.Equal(LinkMode.Classic, join.Mode);
            Assert.Equal(0, host.InputDelay);
            Assert.Throws<InvalidOperationException>(() => host.RunMirroredFrame(0, out _));
        }
    }
}
