using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GB.Link;
using AcidBoy.GBA;
using AcidBoy.Tests.GBA;

namespace AcidBoy.Tests.Client;

/// <summary>Two GBA consoles in Multiplayer mode, linked through the shared link code: in one process and over a stream.</summary>
public class GbaLinkTests
{
    private const uint SioMulti0 = 0x120, SioMulti1 = 0x122, SioCnt = 0x128, SioMltSend = 0x12A, Rcnt = 0x134;

    /// <summary>A console idling in <c>b .</c> with IRQs off, in Multiplayer mode at 115200 bps.</summary>
    private static GameBoyAdvance Console()
    {
        const uint Nop = 0xE1A00000;
        var gba = new GameBoyAdvance(GbaCartridge.Load(GbaTestRoms.Create([Nop, Nop, Nop, GbaTestRoms.ArmBranchToSelf])), new EmulatorOptions());
        gba.Interrupts.MasterEnable = false;
        gba.Io.Write16(Rcnt, 0);
        gba.Io.Write16(SioCnt, 0x6003);
        return gba;
    }

    private static bool Busy(GameBoyAdvance gba) => (gba.Io.Read16(SioCnt) & 0x80) != 0;

    /// <summary>Starts transfer <paramref name="k"/>: the child's word goes in first, then the parent's start bit.</summary>
    private static void Start(GameBoyAdvance parent, GameBoyAdvance child, int k)
    {
        child.Io.Write16(SioMltSend, (ushort)(0x2000 + k));
        parent.Io.Write16(SioMltSend, (ushort)(0x1000 + k));
        parent.Io.Write16(SioCnt, 0x6083);
    }

    private static bool Done(GameBoyAdvance parent, GameBoyAdvance child, int k) =>
        !Busy(parent) && !Busy(child) && child.Io.Read16(SioMulti0) == 0x1000 + k;

    private static void AssertWords(GameBoyAdvance parent, GameBoyAdvance child, int k)
    {
        foreach (var gba in new[] { parent, child })
        {
            Assert.Equal(0x1000 + k, gba.Io.Read16(SioMulti0));
            Assert.Equal(0x2000 + k, gba.Io.Read16(SioMulti1));
        }
        Assert.Equal(0x00, parent.Io.Read16(SioCnt) & 0x30); // IDs
        Assert.Equal(0x10, child.Io.Read16(SioCnt) & 0x30);
    }

    [Fact]
    public void Two_Consoles_On_A_Local_Cable_Swap_A_Word_Every_Frame()
    {
        GameBoyAdvance parent = Console(), child = Console();
        _ = new LocalLink(parent, child);

        for (int k = 0; k < 20; k++)
        {
            Start(parent, child, k);
            LinkStepping.RunLocalFrame(parent, child);
            Assert.True(Done(parent, child, k), $"transfer {k}");
            AssertWords(parent, child, k);
        }
    }

    [Fact]
    public void Two_Consoles_Over_A_Stream_Swap_Words_In_Lockstep()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", null, isHost: true, "test", ConsoleFamily.GameBoyAdvance);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", null, isHost: false, "test", ConsoleFamily.GameBoyAdvance);
        GameBoyAdvance parent = Console(), child = Console();
        host.Attach(parent);
        join.Attach(child);
        Assert.Equal((0, 1), (parent.PlayerId, child.PlayerId));
        Assert.Equal(GameBoyAdvance.CyclesPerFrame / 8, host.SliceCycles);

        // The cable is plugged in once the handshake is done; a start bit before that is ignored, as with no cable.
        var clock = Stopwatch.StartNew();
        while (parent.Cable is null || child.Cable is null)
        {
            Assert.True(clock.ElapsedMilliseconds < 5_000, "the link never connected");
            host.Poll();
            join.Poll();
            Thread.Sleep(5);
        }
        clock.Restart();
        for (int k = 0; k < 10; k++)
        {
            Start(parent, child, k);
            while (!Done(parent, child, k))
            {
                Assert.True(clock.ElapsedMilliseconds < 20_000, $"transfer {k} never finished: parent busy {Busy(parent)} waiting {parent.WaitingForLink} " +
                    $"cnt {parent.Io.Read16(SioCnt):X4}, child busy {Busy(child)} cnt {child.Io.Read16(SioCnt):X4} multi0 {child.Io.Read16(SioMulti0):X4}; " +
                    $"host {host.LocalTime}/{host.PeerTime} inuse {host.InUse}/{host.PeerInUse} stalled {host.Stalled} err {host.Error}; " +
                    $"join {join.LocalTime}/{join.PeerTime} inuse {join.InUse}/{join.PeerInUse} stalled {join.Stalled} err {join.Error}");
                LinkStepping.RunNetworkFrame(host, parent, 5, out _);
                LinkStepping.RunNetworkFrame(join, child, 5, out _);
            }
            AssertWords(parent, child, k);
        }
    }
}
