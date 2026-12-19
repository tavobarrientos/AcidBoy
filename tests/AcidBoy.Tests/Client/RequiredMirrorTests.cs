using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GBA;
using AcidBoy.Tests.GB;
using AcidBoy.Tests.GBA;

namespace AcidBoy.Tests.Client;

/// <summary>
/// Links that require mirroring (online and Bluetooth): a GBA link runs mirrored or not at all; Game Boy links ignore it.
/// </summary>
public class RequiredMirrorTests
{
    private static readonly byte[] RomHash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();

    /// <summary>
    /// Two links that require mirroring, each with a GBA console. <paramref name="joinHash"/> and
    /// <paramref name="joinFactory"/> change the joiner's side before its console is attached.
    /// </summary>
    internal static (NetworkLink Host, NetworkLink Join, GameBoyAdvance Parent, GameBoyAdvance Child) Required(Stream a, Stream b,
        byte[]? joinHash = null, bool joinFactory = true, bool attachJoin = true, Func<IEmulator>? joinCopy = null)
    {
        var host = NetworkLink.Connect(_ => Task.FromResult(a), "HOST", RomHash, isHost: true, "test", ConsoleFamily.GameBoyAdvance);
        var join = NetworkLink.Connect(_ => Task.FromResult(b), "JOIN", joinHash ?? RomHash, isHost: false, "test", ConsoleFamily.GameBoyAdvance);
        host.RequireMirroring = join.RequireMirroring = true;
        host.MirrorPartnerFactory = () => GbaLinkTests.Console();
        if (joinFactory) join.MirrorPartnerFactory = joinCopy ?? (() => GbaLinkTests.Console());
        GameBoyAdvance parent = GbaLinkTests.Console(), child = GbaLinkTests.Console();
        host.Attach(parent);
        if (attachJoin) join.Attach(child);
        return (host, join, parent, child);
    }

    /// <summary>Polls both links until both closed, and gives the error each one's <see cref="NetworkLink.Closed"/> saw.</summary>
    internal static (string? Host, string? Join) WaitForClose(NetworkLink host, NetworkLink join)
    {
        string? hostError = null, joinError = null;
        bool hostClosed = false, joinClosed = false;
        host.Closed += link => (hostError, hostClosed) = (link.Error, true);
        join.Closed += link => (joinError, joinClosed) = (link.Error, true);
        MirroredLinkTests.WaitFor(() => hostClosed && joinClosed, host, join);
        return (hostError, joinError);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(20, true)]
    [InlineData(0, false)]
    public void Different_Games_Close_Both_Sides_With_The_Same_Error(int oneWayMs, bool differentRom)
    {
        var (a, b) = oneWayMs == 0 ? ((Stream, Stream))DuplexStream.CreatePair() : LatencyStream.CreatePair(TimeSpan.FromMilliseconds(oneWayMs));
        // Another ROM, or the same one on a side that can't mirror (no factory): either way no session can start.
        var (host, join, parent, _) = differentRom
            ? Required(a, b, joinHash: Enumerable.Repeat((byte)0xEE, NetworkLink.RomHashSize).ToArray())
            : Required(a, b, joinFactory: false);
        long requests = parent.TransferRequests;
        using (host)
        using (join)
        {
            var (hostError, joinError) = WaitForClose(host, join);
            Assert.Equal(NetworkLink.NeedsSameGame, hostError);
            Assert.Equal(NetworkLink.NeedsSameGame, joinError);
            Assert.Equal(0, host.LocalTime); // nothing ran on a classic link
            Assert.Equal(requests, parent.TransferRequests);
            Assert.Null(parent.Cable);
        }
    }

    [Fact]
    public void A_Declined_Start_Closes_Both_Sides()
    {
        // The joiner's copy of the host's console refuses its state (another ROM): Decline, and no classic link after it.
        var other = GbaTestRoms.Create([0xE1A00000, 0xE1A00000, GbaTestRoms.ArmBranchToSelf], title: "OTHER");
        var (a, b) = DuplexStream.CreatePair();
        var (host, join, _, _) = Required(a, b,
            joinCopy: () => new GameBoyAdvance(GbaCartridge.Load(other), new EmulatorOptions()));
        using (host)
        using (join)
        {
            var (hostError, joinError) = WaitForClose(host, join);
            Assert.Equal(NetworkLink.MirrorDeclined, hostError);
            Assert.Equal(NetworkLink.MirrorDeclined, joinError);
            Assert.Equal(LinkMode.Classic, host.Mode);
        }
    }

    [Fact]
    public void The_Classic_Lockstep_Never_Runs_Before_The_Session_Starts()
    {
        var (a, b) = DuplexStream.CreatePair();
        var (host, join, parent, child) = Required(a, b, attachJoin: false);
        using (host)
        using (join)
        {
            MirroredLinkTests.WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);
            long cycles = parent.Cycles;
            for (int i = 0; i < 20; i++)
            {
                Assert.Equal(0, LinkStepping.RunNetworkFrame(host, parent, 5, out bool complete));
                Assert.False(complete);
                join.Poll();
            }
            Assert.Equal(cycles, parent.Cycles); // the joiner has no game yet: nothing is decided, nothing runs
            Assert.Equal(0, host.LocalTime);
            Assert.Equal(LinkState.Connected, host.State);

            join.Attach(child);
            MirroredLinkTests.WaitFor(() => host.MirrorReady && join.MirrorReady, host, join);
            Assert.Equal(cycles, parent.Cycles);
        }
    }

    [Fact]
    public void A_Game_Boy_Link_Ignores_It_And_Runs_Classic()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "SLAVE", RomHash, isHost: true, "relay");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "MASTER", Enumerable.Repeat((byte)0xEE, NetworkLink.RomHashSize).ToArray(),
            isHost: false, "relay");
        host.RequireMirroring = join.RequireMirroring = true;
        // LD A,data ; LDH (SB),A ; LD A,control ; LDH (SC),A ; JR -2
        GameBoy slave = LinkTests.Create([0x3E, 0x99, 0xE0, 0x01, 0x3E, 0x80, 0xE0, 0x02, 0x18, 0xFE]);
        GameBoy master = LinkTests.Create([0x3E, 0x42, 0xE0, 0x01, 0x3E, 0x81, 0xE0, 0x02, 0x18, 0xFE]);
        host.Attach(slave);
        join.Attach(master);
        MirroredLinkTests.WaitFor(() => host.PeerRomHash is not null && join.PeerRomHash is not null, host, join);
        var clock = Stopwatch.StartNew();
        while (master.Serial.Read(0xFF01) != 0x99 && clock.ElapsedMilliseconds < 5000)
        {
            host.Run(slave, 70224 / 2, 5);
            join.Run(master, 70224 / 2, 5);
        }
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x42, slave.Serial.Read(0xFF01));
        Assert.Equal(LinkMode.Classic, host.Mode);
        Assert.Equal((LinkState.Connected, null), (host.State, host.Error));
    }
}
