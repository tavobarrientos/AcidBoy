using System.Diagnostics;
using System.Net;
using AcidBoy.Core;
using AcidBoy.Desktop.Link;

namespace AcidBoy.Tests;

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
        Assert.True(maxGap <= host.MaxLead + NetworkLink.SliceDots, $"gap {maxGap}");
    }

    [Fact]
    public void A_Side_Stops_When_Too_Far_Ahead()
    {
        using var host = NetworkLink.Host(0, "A", IPAddress.Loopback);
        using var join = NetworkLink.Join($"127.0.0.1:{host.Port}", "B");
        WaitFor(() => host.State == LinkState.Connected && join.State == LinkState.Connected, host, join);

        GameBoy gb = LinkTests.Create([0x18, 0xFE]);
        host.Attach(gb);
        long ran = host.Run(gb, 70224 * 4, 20); // partner never runs
        Assert.True(host.Stalled);
        Assert.InRange(ran, host.MaxLead, host.MaxLead + NetworkLink.SliceDots);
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
