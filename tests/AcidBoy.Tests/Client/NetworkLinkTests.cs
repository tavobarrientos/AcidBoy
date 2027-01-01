using System.Diagnostics;
using System.Net;
using AcidBoy.GB;
using AcidBoy.Client.Link;
using AcidBoy.Tests.GB;

namespace AcidBoy.Tests.Client;

public class NetworkLinkTests
{
    private static void WaitFor(Func<bool> condition, NetworkLink a, NetworkLink b)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 5000) throw new TimeoutException("link did not reach the expected state");
            a.Poll();
            b.Poll();
            Thread.Sleep(5);
        }
    }

    [Theory]
    [InlineData("example.org", "example.org", NetworkLink.DefaultPort)]
    [InlineData("192.168.1.5:6000", "192.168.1.5", 6000)]
    [InlineData("[::1]:6000", "::1", 6000)]
    [InlineData("fe80::1", "fe80::1", NetworkLink.DefaultPort)]
    public void Addresses_Are_Parsed(string text, string host, int port) =>
        Assert.Equal((host, port), NetworkLink.ParseAddress(text));

    [Fact]
    public void Two_Instances_Exchange_Bytes_In_Lockstep()
    {
        using var host = NetworkLink.Host(0, "SLAVE GAME", IPAddress.Loopback);
        using var join = NetworkLink.Join($"127.0.0.1:{host.Port}", "MASTER GAME");
        WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);
        Assert.Equal("MASTER GAME", host.PeerTitle);
        Assert.Equal("SLAVE GAME", join.PeerTitle);

        // LD A,data ; LDH (SB),A ; LD A,control ; LDH (SC),A ; JR -2
        GameBoy slave = LinkTests.Create([0x3E, 0x99, 0xE0, 0x01, 0x3E, 0x80, 0xE0, 0x02, 0x18, 0xFE]);
        GameBoy master = LinkTests.Create([0x3E, 0x42, 0xE0, 0x01, 0x3E, 0x81, 0xE0, 0x02, 0x18, 0xFE]);
        host.Attach(slave);
        join.Attach(master);

        long maxGap = 0;
        for (int i = 0; i < 60; i++)
        {
            host.Run(slave, 70224 / 2, 5);
            join.Run(master, 70224 / 2, 5);
            maxGap = Math.Max(maxGap, Math.Abs(host.LocalTime - join.LocalTime));
        }

        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x42, slave.Serial.Read(0xFF01));
        Assert.True((master.Interrupts.Flags & 0x08) != 0);
        Assert.True((slave.Interrupts.Flags & 0x08) != 0);
        Assert.True(host.LocalTime > 70224 * 5, "both sides kept running");
        Assert.True(maxGap <= host.MaxLead + host.SliceCycles, $"gap {maxGap}");
    }

    [Fact]
    public void Links_Over_Any_Stream_And_Exchanges_Rom_Hashes()
    {
        var (a, b) = DuplexStream.CreatePair();
        byte[] red = Enumerable.Repeat((byte)0xAA, NetworkLink.RomHashSize).ToArray();
        byte[] blue = Enumerable.Repeat((byte)0xBB, NetworkLink.RomHashSize).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "POKEMON RED", red, isHost: true, "relay");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "POKEMON BLUE", blue, isHost: false, "relay");
        WaitFor(() => host.PeerRomHash is not null && join.PeerRomHash is not null, host, join);

        Assert.True(host.IsHost);
        Assert.False(join.IsHost);
        Assert.Equal("POKEMON BLUE", host.PeerTitle);
        Assert.Equal(blue, host.PeerRomHash);
        Assert.Equal(red, join.PeerRomHash);
        Assert.False(host.SameRom);

        GameBoy slave = LinkTests.Create([0x3E, 0x99, 0xE0, 0x01, 0x3E, 0x80, 0xE0, 0x02, 0x18, 0xFE]);
        GameBoy master = LinkTests.Create([0x3E, 0x42, 0xE0, 0x01, 0x3E, 0x81, 0xE0, 0x02, 0x18, 0xFE]);
        host.Attach(slave);
        join.Attach(master);
        for (int i = 0; i < 30; i++)
        {
            host.Run(slave, 70224 / 2, 5);
            join.Run(master, 70224 / 2, 5);
        }
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x42, slave.Serial.Read(0xFF01));

        bool closed = false;
        host.Closed += _ => closed = true;
        join.Dispose();
        WaitFor(() => closed, host, join);
        Assert.Null(host.Error);
    }

    [Fact]
    public void The_Partner_Learns_Why_This_Side_Stopped()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "relay");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "B", null, isHost: false, "relay");
        WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);

        host.SetActivity(LinkActivity.InMenu);
        WaitFor(() => join.PeerActivity == LinkActivity.InMenu, host, join);
        host.SetActivity(LinkActivity.Running);
        WaitFor(() => join.PeerActivity == LinkActivity.Running, host, join);
    }

    [Fact]
    public void Heartbeats_Keep_An_Idle_Link_Open()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "relay");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "B", null, isHost: false, "relay");
        host.UnresponsiveTimeout = join.UnresponsiveTimeout = TimeSpan.FromSeconds(2.5);
        WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);

        // Neither side emulates (both in a menu, say), but both keep polling.
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(3.5))
        {
            host.Poll();
            join.Poll();
            Thread.Sleep(20);
        }
        Assert.Equal(LinkState.Connected, host.State);
        Assert.Equal(LinkState.Connected, join.State);
        Assert.False(host.PeerLagging);
    }

    [Fact]
    public void A_Silent_Partner_Is_Dropped()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "relay");
        host.UnresponsiveTimeout = TimeSpan.FromMilliseconds(600);
        // The other end is connected but never says anything: a frozen or vanished PC.
        var clock = Stopwatch.StartNew();
        bool closed = false;
        host.Closed += _ => closed = true;
        while (!closed)
        {
            Assert.True(clock.ElapsedMilliseconds < 5000, "the silent partner was not dropped");
            host.Poll();
            Thread.Sleep(20);
        }
        Assert.Contains("stopped responding", host.Error);
        b.Dispose();
    }

    [Fact]
    public void A_Byte_Waits_Until_The_Partner_Reaches_Its_Time()
    {
        // The slave arms its serial port only after ~3200 dots; the master sends at ~8200 dots.
        // The master runs first, so its byte reaches the slave while the slave is still at time 0:
        // applied on arrival it would be lost (nothing armed yet), as happened in Pokemon's Cable Club.
        var (a, b) = DuplexStream.CreatePair();
        using var slaveLink = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "S", null, isHost: true, "relay");
        using var masterLink = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "M", null, isHost: false, "relay");
        WaitFor(() => slaveLink.PeerTitle is not null && masterLink.PeerTitle is not null, slaveLink, masterLink);

        // LD B,200 ; DEC B ; JR NZ,-3 ; LD A,$99 ; LDH (SB),A ; LD A,$80 ; LDH (SC),A ; JR -2
        GameBoy slave = LinkTests.Create([0x06, 0xC8, 0x05, 0x20, 0xFD, 0x3E, 0x99, 0xE0, 0x01, 0x3E, 0x80, 0xE0, 0x02, 0x18, 0xFE]);
        // Two 255-step delays, then send $42 with the internal clock.
        GameBoy master = LinkTests.Create([0x06, 0xFF, 0x05, 0x20, 0xFD, 0x06, 0xFF, 0x05, 0x20, 0xFD,
                                           0x3E, 0x42, 0xE0, 0x01, 0x3E, 0x81, 0xE0, 0x02, 0x18, 0xFE]);
        slaveLink.Attach(slave);
        masterLink.Attach(master);

        masterLink.Run(master, 30000, 50); // sends, then waits for the answer that cannot come yet
        Thread.Sleep(50);                   // the byte arrives while the slave has not run at all
        for (int i = 0; i < 10; i++)
        {
            slaveLink.Run(slave, 70224 / 4, 20);
            masterLink.Run(master, 70224 / 4, 20);
        }

        Assert.Equal(0x42, slave.Serial.Read(0xFF01));
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
    }

    // Counts bytes exchanged by two threads in real time; GitHub's runners got 14-50 where this needs 60.
    [NotOnCiFact]
    public void Answers_Do_Not_Wait_For_The_Next_Frame()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var slaveLink = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "S", null, isHost: true, "relay");
        using var masterLink = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "M", null, isHost: false, "relay");
        WaitFor(() => slaveLink.PeerTitle is not null && masterLink.PeerTitle is not null, slaveLink, masterLink);

        // Slave: loop { LD A,$80 ; LDH (SC),A ; wait: LDH A,(SC) ; BIT 7,A ; JR NZ,wait }
        GameBoy slave = LinkTests.Create([0x3E, 0x80, 0xE0, 0x02, 0xF0, 0x02, 0xCB, 0x7F, 0x20, 0xFA, 0x18, 0xF4]);
        // Master: loop { LD A,$81 ; LDH (SC),A ; wait: LDH A,(SC) ; BIT 7,A ; JR NZ,wait ; INC C ; LD A,C ; LDH ($80),A }
        GameBoy master = LinkTests.Create([0x3E, 0x81, 0xE0, 0x02, 0xF0, 0x02, 0xCB, 0x7F, 0x20, 0xFA,
                                           0x0C, 0x79, 0xE0, 0x80, 0x18, 0xF0]);
        slaveLink.Attach(slave);
        masterLink.Attach(master);

        // Like two real emulators: each on its own thread runs a frame, then spends ~16 ms drawing
        // and waiting for vsync without polling.
        void Play(NetworkLink link, GameBoy gb)
        {
            for (int frame = 0; frame < 20; frame++)
            {
                link.Run(gb, 70224, 8);
                Thread.Sleep(16);
            }
        }
        var slaveThread = new Thread(() => Play(slaveLink, slave));
        var masterThread = new Thread(() => Play(masterLink, master));
        slaveThread.Start();
        masterThread.Start();
        slaveThread.Join();
        masterThread.Join();

        // Answering only once per frame gives about 20 bytes here; measured with immediate answers: ~100.
        int transfers = master.Bus.Read(0xFF80);
        Assert.True(transfers > 60, $"only {transfers} bytes in 20 frames");
    }

    /// <summary>
    /// Both consoles listen (external clock) and, if nothing arrives in time, become the master and
    /// send $01, like Pokemon's Cable Club handshake. Each stores what it received in $FF80.
    /// </summary>
    private static GameBoy ListenThenSend(byte timeoutLoops) => LinkTests.Create([
        0x3E, 0x02, 0xE0, 0x01,       // LD A,$02 ; LDH (SB),A     our byte if the partner clocks us
        0x3E, 0x80, 0xE0, 0x02,       // LD A,$80 ; LDH (SC),A     listen
        0x06, timeoutLoops,           // LD B,n
        0xF0, 0x02, 0xCB, 0x7F,       // wait: LDH A,(SC) ; BIT 7,A
        0x28, 0x11,                   // JR Z,got                 received something
        0x05, 0x20, 0xF7,             // DEC B ; JR NZ,wait        ~44 dots per loop
        0x3E, 0x01, 0xE0, 0x01,       // LD A,$01 ; LDH (SB),A     timed out: become the master
        0x3E, 0x81, 0xE0, 0x02,       // LD A,$81 ; LDH (SC),A
        0xF0, 0x02, 0xCB, 0x7F, 0x20, 0xFA, // w2: LDH A,(SC) ; BIT 7,A ; JR NZ,w2
        0xF0, 0x01, 0xE0, 0x80,       // got: LDH A,(SB) ; LDH ($80),A
        0x18, 0xFE,                   // JR -2
    ]);

    [Fact]
    public void A_Listening_Side_Does_Not_Give_Up_Before_The_Partner_Could_Send()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var fastLink = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "relay");
        using var slowLink = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "B", null, isHost: false, "relay");
        fastLink.MaxLead = slowLink.MaxLead = 70224 * 4; // online "Internet" sync
        WaitFor(() => fastLink.PeerTitle is not null && slowLink.PeerTitle is not null, fastLink, slowLink);
        // Both games are at the cable (say, both players in Pokemon's Cable Club), so the consoles run in lockstep.
        // A game listening alone runs freely: its partner is not there to send anything yet.
        UseTheCable(fastLink, slowLink);
        UseTheCable(slowLink, fastLink);

        GameBoy fast = ListenThenSend(45);  // gives up after ~2000 dots and sends
        GameBoy slow = ListenThenSend(136); // would give up after ~6000 dots
        fastLink.Attach(fast);
        slowLink.Attach(slow);

        // The slow side runs first. Allowed to run far ahead, it would give up at ~6000 dots before
        // the fast side's byte (sent at ~2000) existed, and both would become masters.
        slowLink.Run(slow, 70224, 20);
        // Until both games have their byte: what is checked is which byte each got, not how fast (a busy CI runner
        // makes less progress per round).
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while ((slow.Bus.Read(0xFF80) == 0 || fast.Bus.Read(0xFF80) == 0) && DateTime.UtcNow < deadline)
        {
            fastLink.Run(fast, 70224 / 8, 20);
            slowLink.Run(slow, 70224 / 8, 20);
        }

        Assert.Equal(0x01, slow.Bus.Read(0xFF80)); // the slow side listened and got the master's $01
        Assert.Equal(0x02, fast.Bus.Read(0xFF80)); // the fast side, as master, got the listener's $02
    }

    [Fact]
    public void A_Partner_With_An_Older_Protocol_Is_Refused()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "relay");
        // A protocol 6 Hello: no flags byte after the family.
        byte[] hello = [1, 6, 0, 0, 1, (byte)'B', .. new byte[NetworkLink.RomHashSize]];
        b.Write(hello);
        WaitFor(() => host.State == LinkState.Closed, host, host);
        Assert.Contains("incompatible", host.Error);
        Assert.Contains("protocol 6", host.Error);
        b.Dispose();
    }

    [Fact]
    public void A_Partner_On_Protocol_7_Is_Refused()
    {
        // Protocol 7 has the same Hello, but its joiner would wait forever on an input delay above 8.
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "relay");
        byte[] hello = [1, 7, 0, 1, 0, 1, (byte)'B', .. new byte[NetworkLink.RomHashSize]];
        b.Write(hello);
        WaitFor(() => host.State == LinkState.Closed, host, host);
        Assert.Contains("link protocol 7, need 8", host.Error);
        b.Dispose();
    }

    [Fact]
    public void Same_Rom_Is_Detected()
    {
        var (a, b) = DuplexStream.CreatePair();
        byte[] hash = Enumerable.Range(1, NetworkLink.RomHashSize).Select(i => (byte)i).ToArray();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "X", hash, isHost: true, "relay");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "X", hash, isHost: false, "relay");
        WaitFor(() => host.PeerRomHash is not null && join.PeerRomHash is not null, host, join);
        Assert.True(host.SameRom);
        Assert.True(join.SameRom);
    }

    [Fact]
    public void A_Side_Stops_When_Too_Far_Ahead()
    {
        using var host = NetworkLink.Host(0, "A", IPAddress.Loopback);
        using var join = NetworkLink.Join($"127.0.0.1:{host.Port}", "B");
        WaitFor(() => host.State == LinkState.Connected && join.State == LinkState.Connected, host, join);

        UseTheCable(join, host);
        GameBoy gb = LinkTests.Create(UsesTheCable);
        host.Attach(gb);
        long ran = host.Run(gb, 70224 * 4, 20); // partner never runs again
        Assert.True(host.Stalled);
        Assert.True(host.Synced);
        Assert.InRange(ran, host.MaxLead, host.MaxLead + host.SliceCycles);
    }

    /// <summary>Lets <paramref name="link"/>'s game touch the cable for one slice, and waits until its partner knows.</summary>
    internal static void UseTheCable(NetworkLink link, NetworkLink partner)
    {
        GameBoy gb = LinkTests.Create(UsesTheCable);
        link.Attach(gb);
        link.Run(gb, link.SliceCycles, 20);
        WaitFor(() => partner.PeerInUse, link, partner);
    }

    [Fact]
    public void A_Game_Listening_Alone_Runs_Freely()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "test");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "B", null, isHost: false, "test");
        WaitFor(() => host.State == LinkState.Connected && join.State == LinkState.Connected, host, join);

        // A title screen waiting for a second player, whose partner is elsewhere in its game.
        GameBoy gb = LinkTests.Create(LinkSteppingTests.Transfer(0x99, 0x80));
        host.Attach(gb);
        long ran = host.Run(gb, 70224 * 4, 20);
        Assert.True(host.InUse);
        Assert.False(host.Synced);
        Assert.False(host.Stalled);
        Assert.InRange(ran, 70224 * 4, 70224 * 4 + host.SliceCycles);
    }

    /// <summary>
    /// Requests a transfer and cancels it at once, then loops: the cable counts as in use for <see cref="NetworkLink.IdleCycles"/>,
    /// with no byte moving and no game listening.
    /// </summary>
    // LD A,0x80 ; LDH (SC),A ; LD A,0 ; LDH (SC),A ; JR -2
    internal static readonly byte[] UsesTheCable = [0x3E, 0x80, 0xE0, 0x02, 0x3E, 0x00, 0xE0, 0x02, 0x18, 0xFE];

    [Fact]
    public void A_Side_Runs_Freely_While_The_Cable_Is_Idle()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "test");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "B", null, isHost: false, "test");
        WaitFor(() => host.State == LinkState.Connected && join.State == LinkState.Connected, host, join);

        GameBoy gb = LinkTests.Create([0x18, 0xFE]); // never touches the serial port
        host.Attach(gb);
        long ran = host.Run(gb, 70224 * 8, 20); // the partner never runs, and that does not matter
        Assert.False(host.Stalled);
        Assert.False(host.InUse);
        Assert.InRange(ran, 70224 * 8, 70224 * 8 + host.SliceCycles);
    }

    [Fact]
    public void Both_Sides_Run_With_The_Larger_Lead()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var desktop = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "PC", null, isHost: true, "test");
        using var phone = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "PHONE", null, isHost: false, "test");
        desktop.MaxLead = 70224 / 2; // LAN sync
        phone.MaxLead = 70224 * 4;   // a phone always asks for the loose sync
        WaitFor(() => desktop.PeerMaxLead == 70224 * 4 && phone.PeerMaxLead == 70224 / 2, desktop, phone);
        Assert.Equal(70224 * 4, desktop.Lead);
        Assert.Equal(70224 * 4, phone.Lead);

        UseTheCable(phone, desktop);
        GameBoy gb = LinkTests.Create(UsesTheCable);
        desktop.Attach(gb);
        long ran = desktop.Run(gb, 70224 * 8, 20); // the partner never runs
        Assert.InRange(ran, 70224 * 4, 70224 * 4 + desktop.SliceCycles);
    }

    /// <summary>
    /// Cancelling can come before the link's thread has run at all. An exception that thread doesn't expect would end the
    /// whole process (here, the test run).
    /// </summary>
    [Fact]
    public void Hosting_Can_Be_Cancelled_At_Once()
    {
        // More threads than cores, all creating and cancelling links: a new link's thread often has to wait its turn.
        var callers = Enumerable.Range(0, Environment.ProcessorCount * 4).Select(_ => new Thread(() =>
        {
            for (int i = 0; i < 25; i++) NetworkLink.Host(0, "A", IPAddress.Loopback).Dispose();
        })).ToList();
        callers.ForEach(t => t.Start());
        callers.ForEach(t => t.Join());
    }

    [Fact]
    public void A_Host_Can_Host_Again_On_The_Same_Port_After_Its_Guest_Leaves()
    {
        var first = NetworkLink.Host(0, "A", IPAddress.Loopback);
        int port = first.Port;
        var guest = NetworkLink.Join($"127.0.0.1:{port}", "B");
        WaitFor(() => first.PeerTitle is not null && guest.PeerTitle is not null, first, guest);
        guest.Dispose(); // the guest unplugs
        WaitFor(() => first.State == LinkState.Closed, first, first);
        first.Dispose();

        // What both apps do when their guest leaves: host again on the same port, and the guest rejoins.
        using var again = NetworkLink.Host(port, "A", IPAddress.Loopback);
        using var rejoin = NetworkLink.Join($"127.0.0.1:{port}", "B");
        WaitFor(() => again.PeerTitle is not null && rejoin.PeerTitle is not null, again, rejoin);
        Assert.Equal("B", again.PeerTitle);
    }

    [Fact]
    public void Disconnect_Is_Reported_To_The_Partner()
    {
        using var host = NetworkLink.Host(0, "A", IPAddress.Loopback);
        var join = NetworkLink.Join($"127.0.0.1:{host.Port}", "B");
        WaitFor(() => host.State == LinkState.Connected && join.State == LinkState.Connected, host, join);

        bool closed = false;
        host.Closed += _ => closed = true;
        join.Dispose();
        WaitFor(() => closed, host, join);
        Assert.Equal(LinkState.Closed, host.State);
        Assert.Null(host.Error); // a goodbye, not an error
    }

    [Fact]
    public void Joining_Nobody_Fails_With_A_Message()
    {
        using var host = NetworkLink.Host(0, "A", IPAddress.Loopback);
        int port = host.Port;
        host.Dispose(); // nobody listens there any more
        using var join = NetworkLink.Join($"127.0.0.1:{port}", "B");
        WaitFor(() => join.State == LinkState.Closed, join, join);
        Assert.NotNull(join.Error);
    }
}
