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
            WaitFor(() => (first ??= join.TakeState()) is not null, host, join);
            Assert.Equal(payload, first);
            byte[]? second = null;
            WaitFor(() => (second ??= join.TakeState()) is not null, host, join);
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
}
