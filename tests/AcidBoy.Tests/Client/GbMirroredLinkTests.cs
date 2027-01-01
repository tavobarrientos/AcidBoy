using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;
using AcidBoy.GB.Link;
using AcidBoy.Tests.GB;

namespace AcidBoy.Tests.Client;

/// <summary>Mirrored network links with Game Boy games: the same ROM on both sides runs fast, as GBA games do.</summary>
public class GbMirroredLinkTests
{
    /// <summary>
    /// One ROM for both roles, like Tetris: with 1 at 0xC020 it is the master (keeps the partner's byte at 0xC010 and
    /// sends a new one whenever its last transfer ended), otherwise the slave (keeps it at 0xC011, puts DIV in SB and
    /// arms for the partner's clock).
    /// </summary>
    private static readonly byte[] Rom = SaveStateTests.Rom(loopExtra:
    [
        0xFA, 0x20, 0xC0,                   // LD A,(0xC020): the loop body writes 0xC000
        0xB7,                               // OR A
        0x28, 0x14,                         // JR Z,slave
        0xF0, 0x02, 0xCB, 0x7F, 0x20, 0x0C, // master: SC busy: skip
        0xF0, 0x01, 0xEA, 0x10, 0xC0,       // the partner's byte into WRAM
        0x78, 0xE0, 0x01,                   // SB = B
        0x3E, 0x81, 0xE0, 0x02,             // start, internal clock
        0x18, 0x13,                         // JR end
        0xF0, 0x02, 0xCB, 0x7F, 0x20, 0x0D, // slave: SC armed: skip
        0xF0, 0x01, 0xEA, 0x11, 0xC0,       // the partner's byte into WRAM
        0xF0, 0x04, 0xE0, 0x01,             // SB = DIV
        0x3E, 0x80, 0xE0, 0x02,             // arm, external clock
    ]);

    private static GameBoy Console(bool master = false, HardwareModel? model = null)
    {
        var gb = new GameBoy(Cartridge.Load(Rom), new GameBoyOptions { Model = model ?? HardwareModel.Dmg });
        if (master) gb.Bus.Write(0xC020, 1);
        return gb;
    }

    private static int HostButtons(int frame) => frame % 7 == 0 ? 1 << (int)Button.A : frame % 11 == 0 ? 1 << (int)Button.Start : 0;
    private static int JoinButtons(int frame) => frame % 5 == 0 ? 1 << (int)Button.B : frame % 13 == 0 ? 1 << (int)Button.Up : 0;

    [Theory]
    [InlineData(0)]
    [InlineData(80)]
    public void The_Same_Game_Boy_Game_Links_Mirrored_And_Both_Devices_Agree(int oneWayMs)
    {
        const int Frames = 120;
        var (a, b) = oneWayMs == 0 ? ((Stream, Stream))DuplexStream.CreatePair() : LatencyStream.CreatePair(TimeSpan.FromMilliseconds(oneWayMs));
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoy);
        using var join = NetworkLink.Connect(_ => Task.FromResult(b), "JOIN", hash, isHost: false, "test", ConsoleFamily.GameBoy);
        GameBoy master = Console(master: true), slave = Console();
        host.MirrorPartnerFactory = join.MirrorPartnerFactory = () => Console();
        host.Attach(master);
        join.Attach(slave);
        MirroredLinkTests.WaitFor(() => host.MirrorReady && join.MirrorReady, host, join, 10_000);
        Assert.Equal((LinkMode.Mirrored, LinkMode.Mirrored), (host.Mode, join.Mode));

        byte received = master.Bus.Peek(0xC010);
        var sides = new (NetworkLink Link, Func<int, int> Buttons)[] { (host, HostButtons), (join, JoinButtons) };
        var done = new bool[2];
        var clock = Stopwatch.StartNew();
        Parallel.For(0, 2, i =>
        {
            var (link, buttons) = sides[i];
            int ran = 0;
            while (!(Volatile.Read(ref done[0]) && Volatile.Read(ref done[1])) && clock.ElapsedMilliseconds < 30_000)
            {
                if (ran == Frames)
                {
                    Volatile.Write(ref done[i], true);
                    link.Poll();
                    Thread.Sleep(1);
                    continue;
                }
                if (link.Mode != LinkMode.Mirrored) break;
                if (link.RunMirroredFrame(buttons(ran), out bool complete) && complete) ran++;
            }
        });
        Assert.True(done[0] && done[1], $"the session stopped: host {host.State} {host.Error}, join {join.State} {join.Error}");
        Assert.Equal((LinkState.Connected, null), (host.State, host.Error));
        Assert.Equal((LinkState.Connected, null), (join.State, join.Error));
        // Each device ran both consoles: its own and a copy of the other's, identical to the other device's.
        Assert.Equal(StateHash.Of(master), StateHash.Of((ISaveStates)join.MirrorPartner!));
        Assert.Equal(StateHash.Of(slave), StateHash.Of((ISaveStates)host.MirrorPartner!));
        Assert.False(master.Serial.WaitingForLink);
        Assert.NotEqual(received, master.Bus.Peek(0xC010)); // the bytes kept flowing
        Assert.NotEqual(0, slave.Bus.Peek(0xC011));         // both ways
    }

    [Fact]
    public void Different_Game_Boy_Games_Stay_Classic()
    {
        var (a, b) = DuplexStream.CreatePair();
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoy);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", [.. hash.Reverse()], isHost: false, "test", ConsoleFamily.GameBoy);
        GameBoy master = Console(master: true), slave = Console();
        host.MirrorPartnerFactory = join.MirrorPartnerFactory = () => Console();
        host.Attach(master);
        join.Attach(slave);
        MirroredLinkTests.WaitFor(() => host.PeerRomHash is not null && join.PeerRomHash is not null, host, join);
        var clock = Stopwatch.StartNew();
        while ((master.Bus.Peek(0xC010) == 0 || slave.Bus.Peek(0xC011) == 0) && clock.ElapsedMilliseconds < 5000)
        {
            host.Run(master, 70224 / 2, 5);
            join.Run(slave, 70224 / 2, 5);
        }
        Assert.NotEqual(0, master.Bus.Peek(0xC010)); // the slave's bytes came over the classic link
        Assert.NotEqual(0, slave.Bus.Peek(0xC011));  // and the master's the other way
        Assert.Equal((LinkMode.Classic, LinkMode.Classic), (host.Mode, join.Mode));
    }

    [Fact]
    public void Classic_Only_Holds_For_Game_Boy_Links_Even_When_Mirroring_Is_Required()
    {
        var (a, b) = DuplexStream.CreatePair();
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoy);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", hash, isHost: false, "test", ConsoleFamily.GameBoy);
        host.RequireMirroring = join.RequireMirroring = true; // as the apps set it on every online link
        host.AllowMirroring = false;                          // "Classic only" on one side
        GameBoy master = Console(master: true), slave = Console();
        host.MirrorPartnerFactory = join.MirrorPartnerFactory = () => Console();
        host.Attach(master);
        join.Attach(slave);
        Assert.False(host.OffersMirroring);
        Assert.True(join.OffersMirroring);
        MirroredLinkTests.WaitFor(() => host.PeerRomHash is not null && join.PeerRomHash is not null, host, join);
        var clock = Stopwatch.StartNew();
        while ((master.Bus.Peek(0xC010) == 0 || slave.Bus.Peek(0xC011) == 0) && clock.ElapsedMilliseconds < 5000)
        {
            host.Run(master, 70224 / 2, 5);
            join.Run(slave, 70224 / 2, 5);
        }
        Assert.NotEqual(0, master.Bus.Peek(0xC010));
        Assert.NotEqual(0, slave.Bus.Peek(0xC011));
        Assert.Equal((LinkMode.Classic, LinkMode.Classic), (host.Mode, join.Mode));
        Assert.Equal((LinkState.Connected, null), (host.State, host.Error));
    }

    [Fact]
    public void Players_Who_Forced_Different_Hardware_Models_Fall_Back_To_Classic()
    {
        // A Game Boy and a Game Boy Pocket: the same memory layout, but each side's copy of the other is its own model,
        // so the partner's state is refused ("another hardware model"), the side declines and both stay classic.
        var (a, b) = DuplexStream.CreatePair();
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoy);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", hash, isHost: false, "test", ConsoleFamily.GameBoy);
        host.AllowMirroring = join.AllowMirroring = true;
        GameBoy master = Console(master: true, HardwareModel.Dmg), slave = Console(model: HardwareModel.Mgb);
        host.MirrorPartnerFactory = () => Console(model: HardwareModel.Dmg);
        join.MirrorPartnerFactory = () => Console(model: HardwareModel.Mgb);
        host.Attach(master);
        join.Attach(slave);
        var clock = Stopwatch.StartNew();
        while (master.Serial.TransferRequests < 50 && clock.ElapsedMilliseconds < 10_000)
        {
            host.Run(master, 70224 / 2, 5);
            join.Run(slave, 70224 / 2, 5);
        }
        // A session was tried and refused, and the classic link then carried the bytes both ways.
        Assert.True(Field<bool>(host, "_mirrorDeclined") && Field<bool>(join, "_mirrorDeclined"));
        Assert.True(Field<bool>(host, "_declineSent") || Field<bool>(join, "_declineSent"));
        Assert.Equal((LinkMode.Classic, LinkMode.Classic), (host.Mode, join.Mode));
        Assert.Equal((LinkState.Connected, null), (host.State, host.Error));
        Assert.Equal((LinkState.Connected, null), (join.State, join.Error));
        Assert.True(master.Serial.TransferRequests >= 50, $"only {master.Serial.TransferRequests} bytes");
        Assert.NotEqual(0, slave.Bus.Peek(0xC011));
    }

    /// <summary>
    /// A side that stops offering a mirrored link just as the partner starts one declines it. The partner dropped the
    /// word this side had sent by then, so the decline must also answer it, or the game waits for that answer forever.
    /// </summary>
    [Fact]
    public void Declining_A_Session_Answers_The_Word_The_Partner_Dropped()
    {
        var (a, b) = DuplexStream.CreatePair();
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoy);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", hash, isHost: false, "test", ConsoleFamily.GameBoy);
        GameBoy master = Console(master: true), slave = Console();
        host.MirrorPartnerFactory = () => Console();
        host.Attach(master);
        join.Attach(slave); // no factory yet: it doesn't offer a mirrored link
        MirroredLinkTests.WaitFor(() => host.PeerRomHash is not null && join.PeerRomHash is not null && join.PeerOffersMirroring, host, join);
        var clock = Stopwatch.StartNew();
        while (!master.Serial.WaitingForLink && clock.ElapsedMilliseconds < 5000) host.Run(master, 70224 / 2, 5);
        Assert.True(master.Serial.WaitingForLink); // its first word is out, and the partner's clock hasn't reached it

        join.MirrorPartnerFactory = () => Console();
        join.Poll();
        Assert.Equal(LinkMode.Mirrored, join.Mode);
        host.AllowMirroring = false;

        clock.Restart();
        while (master.Serial.TransferRequests < 50 && clock.ElapsedMilliseconds < 5000)
        {
            host.Run(master, 70224 / 2, 5);
            join.Run(slave, 70224 / 2, 5);
        }
        Assert.True(master.Serial.TransferRequests >= 50, $"only {master.Serial.TransferRequests} bytes");
        Assert.Equal((LinkMode.Classic, LinkMode.Classic), (host.Mode, join.Mode));
        Assert.Equal((LinkState.Connected, null), (host.State, host.Error));
    }

    /// <summary>
    /// A side busy when the partner's word and then its Decline arrive finds both at once. The partner no longer waits
    /// for that word's answer, and would take a late one for the next word's: the word must not reach the console.
    /// </summary>
    [Fact]
    public void A_Word_Sent_Before_A_Decline_Is_Dropped_After_It()
    {
        var (a, b) = DuplexStream.CreatePair();
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoy);
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", hash, isHost: false, "test", ConsoleFamily.GameBoy);
        GameBoy master = Console(master: true), slave = Console();
        host.MirrorPartnerFactory = () => Console();
        host.Attach(master);
        join.Attach(slave);
        MirroredLinkTests.WaitFor(() => host.PeerRomHash is not null && join.PeerOffersMirroring && join.PeerRomHash is not null, host, join);
        for (int i = 0; i < 20 && !((ILinkPort)slave).Listening; i++) join.Run(slave, 70224 / 8, 5);
        Assert.True(((ILinkPort)slave).Listening); // it would take the word
        join.MirrorPartnerFactory = () => Console();
        join.Poll();
        Assert.Equal(LinkMode.Mirrored, join.Mode);
        host.AllowMirroring = false;

        using (Field<Lock>(join, "_emulation").EnterScope()) // the read thread can't apply what arrives
        {
            ((ILinkCable)host).TransferStarted(new LinkWord(0x5A, 8));
            Assert.True(SpinWait.SpinUntil(() =>
            {
                host.Poll(); // declines once the whole state is here
                return Field<bool>(join, "_peerDeclined");
            }, 5000));
        }
        for (int i = 0; i < 20; i++) join.Run(slave, 70224 / 2, 5); // the host's console never runs
        Assert.Equal(LinkMode.Classic, join.Mode);
        Assert.Equal(0, slave.Bus.Peek(0xC011));
    }

    /// <summary>
    /// The link's thread says Hello as soon as it connects, while the app's thread plugs the console in and says it
    /// again: the partner must be left with the newest one.
    /// </summary>
    [Fact]
    public void A_Console_Attached_While_Connecting_Is_Always_Announced()
    {
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        int late = 0, stale = 0;
        // More threads than cores, so the two are often interrupted halfway.
        var callers = Enumerable.Range(0, Environment.ProcessorCount * 2).Select(_ => new Thread(() =>
        {
            for (int i = 0; i < 40; i++)
            {
                var (a, b) = DuplexStream.CreatePair();
                using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", hash, isHost: true, "test", ConsoleFamily.GameBoy);
                using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", hash, isHost: false, "test", ConsoleFamily.GameBoy);
                var console = Console();
                host.MirrorPartnerFactory = () => Console();
                host.Attach(console);
                if (!SpinWait.SpinUntil(() => join.PeerOffersMirroring, 5000)) Interlocked.Increment(ref late);
                else
                {
                    Thread.Sleep(1); // an older Hello may still follow
                    if (!join.PeerOffersMirroring) Interlocked.Increment(ref stale);
                }
            }
        })).ToList();
        callers.ForEach(t => t.Start());
        callers.ForEach(t => t.Join());
        Assert.Equal((0, 0), (late, stale));
    }

    private static T Field<T>(NetworkLink link, string name) =>
        (T)typeof(NetworkLink).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(link)!;
}
