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

    /// <summary>A console idling in <c>b .</c> (or running <paramref name="program"/>) with IRQs off, in Multiplayer mode at 115200 bps.</summary>
    internal static GameBoyAdvance Console(uint[]? program = null)
    {
        const uint Nop = 0xE1A00000;
        var gba = new GameBoyAdvance(GbaCartridge.Load(GbaTestRoms.Create(program ?? [Nop, Nop, Nop, GbaTestRoms.ArmBranchToSelf])), new EmulatorOptions());
        gba.Interrupts.MasterEnable = false;
        gba.Io.Write16(Rcnt, 0);
        gba.Io.Write16(SioCnt, 0x6003);
        return gba;
    }

    internal static bool Busy(GameBoyAdvance gba) => (gba.Io.Read16(SioCnt) & 0x80) != 0;

    /// <summary>Starts transfer <paramref name="k"/>: the child's word goes in first, then the parent's start bit.</summary>
    internal static void Start(GameBoyAdvance parent, GameBoyAdvance child, int k)
    {
        child.Io.Write16(SioMltSend, (ushort)(0x2000 + k));
        parent.Io.Write16(SioMltSend, (ushort)(0x1000 + k));
        parent.Io.Write16(SioCnt, 0x6083);
    }

    internal static bool Done(GameBoyAdvance parent, GameBoyAdvance child, int k) =>
        !Busy(parent) && !Busy(child) && child.Io.Read16(SioMulti0) == 0x1000 + k;

    internal static void AssertWords(GameBoyAdvance parent, GameBoyAdvance child, int k)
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

    /// <summary>
    /// A parent that sends a Multiplayer word, waits for it and pauses a little, over and over (as Emerald's Cable Club
    /// does), linked over a stream with each side on its own thread like two apps. The listening child may run a little
    /// ahead of the parent's last reported time, so words often find it past their time; that lateness must not add up
    /// from word to word, or the child's clock drifts away until a word is due where it can never run.
    /// <para>
    /// The drift is measured from the moment both sides are in lockstep (<see cref="NetworkLink.Synced"/>). Until then
    /// each side runs freely by design, and on a busy machine (a full test run) one side's thread can get no CPU for
    /// most of a second while the other runs millions of cycles ahead; that gap is the offset lockstep starts from,
    /// not drift.
    /// </para>
    /// </summary>
    [Fact]
    public void A_Child_On_Its_Own_Thread_Does_Not_Drift_From_A_Parent_Sending_Words()
    {
        const uint Base = 0x080000C0;
        uint[] sender =
        [
            ArmAsm.Mov(0, 0x04000000),
            ArmAsm.Add(2, 0, ArmAsm.Imm(0x100)),
            ArmAsm.Mov(1, 0x6000),
            ArmAsm.Add(1, 1, ArmAsm.Imm(0x83)),                                 // SIOCNT: Multiplayer, 115200 bps, start
            ArmAsm.HalfTransfer(ArmAsm.HalfKind.Strh, 1, 2, 0x28),              // loop: start a transfer
            ArmAsm.HalfTransfer(ArmAsm.HalfKind.Ldrh, 3, 2, 0x28),              // wait: until it is done
            ArmAsm.Data(ArmAsm.Op.Tst, 0, 3, ArmAsm.Imm(0x80), s: true),
            ArmAsm.B(Base + 7 * 4, Base + 5 * 4, cond: ArmAsm.Cond.Ne),
            ArmAsm.Mov(4, 0x800),
            ArmAsm.Sub(4, 4, ArmAsm.Imm(1), s: true),                           // pause
            ArmAsm.B(Base + 10 * 4, Base + 9 * 4, cond: ArmAsm.Cond.Ne),
            ArmAsm.B(Base + 11 * 4, Base + 4 * 4),
        ];
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", null, isHost: true, "test", ConsoleFamily.GameBoyAdvance);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", null, isHost: false, "test", ConsoleFamily.GameBoyAdvance);
        GameBoyAdvance parent = Console(sender), child = Console();
        host.Attach(parent);
        join.Attach(child);
        var clock = Stopwatch.StartNew();
        while (parent.Cable is null || child.Cable is null)
        {
            Assert.True(clock.ElapsedMilliseconds < 5_000, "the link never connected");
            host.Poll();
            join.Poll();
            Thread.Sleep(5);
        }

        const int Frames = 120;
        long start = parent.Cycles, words = parent.TransferRequests;
        var done = new bool[2];
        var sides = new (NetworkLink Link, GameBoyAdvance Gba)[] { (host, parent), (join, child) };
        long? synced = null; // the child's cycles minus the parent's once both sides are in lockstep
        var gate = new object();
        using var ready = new Barrier(2);
        // Like two apps, each side runs on a thread of its own and keeps emulating until both have run the frames (a side
        // that stopped at its goal could hold up a partner waiting for it).
        var threads = Enumerable.Range(0, 2).Select(i => new Thread(() =>
        {
            var (link, gba) = sides[i];
            ready.SignalAndWait();
            long goal = gba.Cycles + Frames * GameBoyAdvance.CyclesPerFrame;
            while (!(Volatile.Read(ref done[0]) && Volatile.Read(ref done[1])) && clock.ElapsedMilliseconds < 30_000)
            {
                LinkStepping.RunNetworkFrame(link, gba, 5, out _);
                // Read while this side is between slices; the other may be inside one, so it is off by a slice at most.
                lock (gate)
                    if (synced is null && host.Synced && join.Synced) synced = child.Cycles - parent.Cycles;
                if (gba.Cycles >= goal) Volatile.Write(ref done[i], true);
            }
        }) { IsBackground = true }).ToList();
        clock.Restart();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.True(done[0] && done[1], $"the consoles stopped: parent {parent.Cycles - start} waiting {parent.WaitingForLink}, " +
            $"child {child.Cycles - start} waiting {child.WaitingForLink}; host {host.LocalTime}/{host.PeerTime}, join {join.LocalTime}/{join.PeerTime}");
        Assert.True(parent.TransferRequests - words > Frames * 3, $"only {parent.TransferRequests - words} words");
        Assert.True(synced is not null, "the two sides never ran in lockstep");
        long drift = Math.Abs(child.Cycles - parent.Cycles - synced.Value);
        Assert.True(drift < 2 * GameBoyAdvance.CyclesPerFrame,
            $"the child is {child.Cycles - parent.Cycles} cycles from the parent, {synced} when lockstep started");
    }
}
