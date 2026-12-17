using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.Tests.GBA;

namespace AcidBoy.Tests.Client;

/// <summary>Mirrored network links: each side runs both GBA consoles and the network carries buttons.</summary>
public class MirroredLinkTests
{
    private static GameBoyAdvance Gba(byte[]? rom = null) =>
        new(GbaCartridge.Load(rom ?? GbaTestRoms.Create([0xE1A00000, GbaTestRoms.ArmBranchToSelf])), new EmulatorOptions());

    private static (NetworkLink Host, NetworkLink Join) Pair(Stream a, Stream b, byte[]? hash = null)
    {
        hash ??= Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        var host = NetworkLink.Connect(_ => Task.FromResult(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoyAdvance);
        var join = NetworkLink.Connect(_ => Task.FromResult(b), "JOIN", hash, isHost: false, "test", ConsoleFamily.GameBoyAdvance);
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
            WaitFor(() =>
            {
                while (join.TakeInput(out var input)) inputs.Add(input);
                return inputs.Count == 100;
            }, host, join);
            Assert.Equal(Enumerable.Range(0, 100).Select(f => (f, (ushort)(f * 7 & 0x3FF))), inputs);

            (int, ulong, ulong) hash = default;
            WaitFor(() => host.TakeHash(out hash), host, join);
            Assert.Equal((59, 0x0123456789ABCDEFUL, ulong.MaxValue), hash);
            Assert.False(host.TakeHash(out _));
        }
    }

    /// <summary>Two links over <paramref name="a"/>/<paramref name="b"/> with a GBA each, mirroring allowed on both.</summary>
    internal static (NetworkLink Host, NetworkLink Join, GameBoyAdvance Parent, GameBoyAdvance Child) Linked(Stream a, Stream b,
        uint[]? parentProgram = null, uint[]? childProgram = null, Func<IEmulator>? joinFactory = null)
    {
        // Both sides run the same ROM: the programs differ only in what is written to IO (the test ROM is the same).
        var (host, join) = Pair(a, b);
        host.MirroringEnabled = join.MirroringEnabled = true;
        GameBoyAdvance parent = GbaLinkTests.Console(parentProgram), child = GbaLinkTests.Console(childProgram);
        host.MirrorPartnerFactory = () => GbaLinkTests.Console(parentProgram);
        join.MirrorPartnerFactory = joinFactory ?? (() => GbaLinkTests.Console(childProgram));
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
    [InlineData(20, 2)]
    [InlineData(80, 6)]
    [InlineData(150, 8)]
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
}
