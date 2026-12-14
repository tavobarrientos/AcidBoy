using AcidBoy.Client.Link;
using AcidBoy.GB;
using AcidBoy.GB.Link;
using AcidBoy.Tests.GB;

namespace AcidBoy.Tests.Client;

public class LinkSteppingTests
{
    // LD A,data ; LDH (SB),A ; LD A,control ; LDH (SC),A ; JR -2
    internal static byte[] Transfer(byte data, byte control) => [0x3E, data, 0xE0, 0x01, 0x3E, control, 0xE0, 0x02, 0x18, 0xFE];

    [Fact]
    public void A_Local_Frame_Runs_Both_Consoles_One_Frame_And_They_Swap_Bytes()
    {
        GameBoy master = LinkTests.Create(Transfer(0x42, 0x81));
        GameBoy slave = LinkTests.Create(Transfer(0x99, 0x80));
        _ = new LocalLink(master, slave);

        LinkStepping.RunLocalFrame(slave, master); // the slave runs first in each slice, so it is armed in time
        // RunDots stops at instruction boundaries, so each side may overshoot by a few dots.
        Assert.InRange(master.Bus.ElapsedDots, Ppu.DotsPerFrame, Ppu.DotsPerFrame + 100);
        Assert.InRange(slave.Bus.ElapsedDots, Ppu.DotsPerFrame, Ppu.DotsPerFrame + 100);
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x42, slave.Serial.Read(0xFF01));
    }

    [Fact]
    public void A_Network_Frame_Is_Incomplete_While_The_Partner_Holds_It_Back()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A", null, isHost: true, "test");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "B", null, isHost: false, "test");
        host.MaxLead = LinkStepping.MaxLead(internet: false, Ppu.DotsPerFrame);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.State != LinkState.Connected || host.PeerTitle is null)
        {
            Assert.True(DateTime.UtcNow < deadline);
            host.Poll();
            join.Poll();
            Thread.Sleep(5);
        }

        NetworkLinkTests.UseTheCable(join, host); // an idle cable would let it run freely
        GameBoy gb = LinkTests.Create(NetworkLinkTests.UsesTheCable);
        host.Attach(gb);
        long ran = LinkStepping.RunNetworkFrame(host, gb, waitMs: 20, out bool complete);
        Assert.False(complete); // the partner never ran, so only half a frame of lead was allowed
        Assert.InRange(ran, 1, Ppu.DotsPerFrame - 1);
    }

    [Fact]
    public void The_Internet_Lead_Is_Looser_Than_The_Lan_Lead()
    {
        Assert.Equal(Ppu.DotsPerFrame / 2, LinkStepping.MaxLead(internet: false, Ppu.DotsPerFrame));
        Assert.Equal(Ppu.DotsPerFrame * 4, LinkStepping.MaxLead(internet: true, Ppu.DotsPerFrame));
    }
}
