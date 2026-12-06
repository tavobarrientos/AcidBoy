using System.Net;
using System.Net.Http.Json;
using AcidBoy.Online;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace AcidBoy.Server.Tests;

[Collection(ServerCollection.Name)]
public class SelfHostingTests(ServerFixture server)
{
    [DockerFact]
    public async Task Info_Says_Who_The_Server_Is()
    {
        using var http = server.Factory.CreateClient();
        var info = await http.GetFromJsonAsync<ServerInfoDto>(SelfHosting.InfoPath);
        Assert.NotNull(info);
        Assert.Equal(OnlineProtocol.Version, info.ProtocolVersion);
        Assert.Equal("localhost", info.Name); // no Server:Name configured: the host players connect to
        Assert.Null(info.Motd);
        Assert.False(string.IsNullOrEmpty(info.ServerVersion));
    }

    [DockerFact]
    public async Task Health_Checks_The_Database_In_Every_Environment()
    {
        using var http = server.Factory.CreateClient(); // the fixture runs as "Testing", not Development
        var health = await http.GetAsync(SelfHosting.HealthPath);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Healthy", await health.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SelfHosting.AlivePath)).StatusCode);
    }
}

public class ReverseProxyTests
{
    [Fact]
    public void Configured_Proxies_And_Networks_Are_Trusted()
    {
        var options = new ForwardedHeadersOptions();
        SelfHosting.ConfigureForwardedHeaders(options, new ReverseProxyOptions
        {
            KnownProxies = ["10.0.0.5"],
            KnownNetworks = ["172.16.0.0/12"],
        });
        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
        Assert.Contains(IPAddress.Parse("10.0.0.5"), options.KnownProxies);
        Assert.Contains(System.Net.IPNetwork.Parse("172.16.0.0/12"), options.KnownIPNetworks);
        Assert.Contains(IPAddress.IPv6Loopback, options.KnownProxies); // the defaults stay
    }

    [Fact]
    public void TrustAll_Accepts_Any_Proxy()
    {
        var options = new ForwardedHeadersOptions();
        SelfHosting.ConfigureForwardedHeaders(options, new ReverseProxyOptions { TrustAll = true });
        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
    }
}
