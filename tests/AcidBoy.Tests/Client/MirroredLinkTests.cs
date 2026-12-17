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
}
