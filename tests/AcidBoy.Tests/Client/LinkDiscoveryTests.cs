using System.Net;
using System.Net.Sockets;
using AcidBoy.Client.Link;

namespace AcidBoy.Tests.Desktop;

// Everything stays on loopback (bound and addressed), so no firewall prompt appears.
public class LinkDiscoveryTests
{
    private static readonly byte[] Red = Enumerable.Repeat((byte)0xAA, 20).ToArray();
    private static readonly byte[] Blue = Enumerable.Repeat((byte)0xBB, 20).ToArray();

    [Fact]
    public async Task A_Search_Finds_A_Hosting_Player()
    {
        using var responder = LinkDiscovery.Respond(6000, "POKEMON RED", Red, IPAddress.Loopback, discoveryPort: 0);
        var target = new IPEndPoint(IPAddress.Loopback, responder.LocalPort);

        var found = await LinkDiscovery.SearchAsync(TimeSpan.FromMilliseconds(600), Red, [target]);
        var host = Assert.Single(found);
        Assert.Equal(IPAddress.Loopback, host.Address);
        Assert.Equal(6000, host.Port);
        Assert.Equal("POKEMON RED", host.Title);
        Assert.True(host.SameRom);
        Assert.Equal("127.0.0.1:6000", host.Endpoint);

        var other = await LinkDiscovery.SearchAsync(TimeSpan.FromMilliseconds(600), Blue, [target]);
        Assert.False(Assert.Single(other).SameRom);
    }

    [Fact]
    public async Task Nothing_Is_Found_After_The_Responder_Stops()
    {
        var responder = LinkDiscovery.Respond(6000, "TETRIS", null, IPAddress.Loopback, discoveryPort: 0);
        var target = new IPEndPoint(IPAddress.Loopback, responder.LocalPort);
        responder.Dispose();
        Assert.Empty(await LinkDiscovery.SearchAsync(TimeSpan.FromMilliseconds(400), null, [target]));
    }

    [Fact]
    public async Task Queries_Of_Another_Version_Are_Ignored()
    {
        using var responder = LinkDiscovery.Respond(6000, "TETRIS", null, IPAddress.Loopback, discoveryPort: 0);
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await socket.SendAsync("ACIDBOY?\u0002"u8.ToArray(), new IPEndPoint(IPAddress.Loopback, responder.LocalPort));
        using var timeout = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await socket.ReceiveAsync(timeout.Token));
    }

    [Fact]
    public void Answers_Are_Parsed_And_Checked()
    {
        byte[] answer = LinkDiscovery.BuildAnswer(5738, "ZELDA", Red);
        var host = LinkDiscovery.ParseAnswer(answer, IPAddress.Parse("192.168.1.9"), Red);
        Assert.Equal(new DiscoveredHost(IPAddress.Parse("192.168.1.9"), 5738, "ZELDA", true), host);

        Assert.False(LinkDiscovery.ParseAnswer(LinkDiscovery.BuildAnswer(5738, "ZELDA", null), IPAddress.Loopback, null)!.SameRom);
        Assert.Null(LinkDiscovery.ParseAnswer(answer[..^1], IPAddress.Loopback, null)); // title cut short

        byte[] newer = (byte[])answer.Clone();
        newer[8] = LinkDiscovery.Version + 1;
        Assert.Null(LinkDiscovery.ParseAnswer(newer, IPAddress.Loopback, null));
    }

    [Fact]
    public void Broadcast_Targets_Include_The_Limited_Broadcast_Address()
    {
        var targets = LinkDiscovery.BroadcastTargets();
        Assert.Contains(new IPEndPoint(IPAddress.Broadcast, LinkDiscovery.DefaultPort), targets);
        Assert.All(targets, t => Assert.Equal(AddressFamily.InterNetwork, t.AddressFamily));
    }
}
