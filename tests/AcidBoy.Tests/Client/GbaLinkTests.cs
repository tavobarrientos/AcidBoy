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
    public void A_Word_Reaches_The_Child_At_The_Cycle_The_Parent_Sent_It()
    {
        GameBoyAdvance parent = Console(), child = Console();
        child.RunCycles(1_000); // the clocks need not match: the cable counts from where each was when plugged
        var link = new LocalLink(parent, child);
        Assert.True(link.KeepsTime);
        long offset = child.Cycles - parent.Cycles;

        // Two words 18,720 cycles apart (Emerald's spacing), both inside one 35,112-cycle slice of the parent.
        Start(parent, child, 0);
        Assert.InRange(child.Cycles - parent.Cycles - offset, 0, 32); // the child ran up to the parent first
        parent.RunCycles(18_720);
        child.Io.Write16(0x202, 0xFFFF); // acknowledge everything in IF
        Start(parent, child, 1);
        Assert.InRange(child.Cycles - parent.Cycles - offset, 0, 32);
        // The first word completed on the child, with its IRQ, before the second one arrived.
        Assert.NotEqual(0, child.Interrupts.Flags & (ushort)GbaInterrupt.Serial);

        LinkStepping.RunLocalFrame(parent, child);
        Assert.True(Done(parent, child, 1));
        AssertWords(parent, child, 1);
        Assert.InRange(child.Cycles - parent.Cycles - offset, 0, 32); // the frame keeps the child at the parent's time
    }

    [Fact]
    public void A_Child_Past_The_Parent_Gets_The_Next_Word_At_The_Parents_Spacing()
    {
        GameBoyAdvance parent = Console(), child = Console();
        _ = new LocalLink(parent, child);
        child.RunCycles(7_700); // as when an immediate DMA carries the child past its slice

        Start(parent, child, 0); // reaches the child 7,700 cycles late
        long first = child.Cycles;
        parent.RunCycles(18_720);
        Start(parent, child, 1);
        Assert.InRange(child.Cycles - first, 18_720, 18_720 + 32); // not 11,020: the game has the whole gap to read word 0

        LinkStepping.RunLocalFrame(parent, child);
        AssertWords(parent, child, 1);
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

    /// <summary>Emerald's boot probe: identical consoles both start Normal 32-bit transfers as masters; both finish.</summary>
    [Fact]
    public void Two_Masters_Starting_Together_Over_A_Stream_Do_Not_Lock_Up()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", null, isHost: true, "test", ConsoleFamily.GameBoyAdvance);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", null, isHost: false, "test", ConsoleFamily.GameBoyAdvance);
        GameBoyAdvance first = Console(), second = Console();
        host.Attach(first);
        join.Attach(second);

        var clock = Stopwatch.StartNew();
        while (first.Cable is null || second.Cable is null)
        {
            Assert.True(clock.ElapsedMilliseconds < 5_000, "the link never connected");
            host.Poll();
            join.Poll();
            Thread.Sleep(5);
        }
        foreach (var gba in new[] { first, second }) gba.Io.Write16(SioCnt, 0x1001); // Normal 32-bit, internal 256 KHz
        clock.Restart();
        for (int k = 0; k < 10; k++)
        {
            foreach (var gba in new[] { first, second }) gba.Io.Write16(SioCnt, 0x1081);
            while (Busy(first) || Busy(second))
            {
                Assert.True(clock.ElapsedMilliseconds < 20_000, $"transfer {k} never finished: waiting {first.WaitingForLink}/{second.WaitingForLink}; " +
                    $"host {host.LocalTime}/{host.PeerTime}, join {join.LocalTime}/{join.PeerTime}");
                LinkStepping.RunNetworkFrame(host, first, 5, out _);
                LinkStepping.RunNetworkFrame(join, second, 5, out _);
            }
        }
    }
}
