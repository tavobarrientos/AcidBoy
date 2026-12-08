using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using AcidBoy.Online;
using AcidBoy.Server.Auth;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AcidBoy.Server.Tests;

public class LoginCodeTests
{
    private static (string Verifier, string Challenge) Pkce()
    {
        string verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    [Fact]
    public void A_Code_Works_Once_With_The_Right_Verifier()
    {
        var codes = new LoginCodes(TimeProvider.System);
        var account = Guid.NewGuid();
        var (verifier, challenge) = Pkce();

        string wrong = codes.Issue(account, challenge);
        Assert.Null(codes.Redeem(wrong, Pkce().Verifier));
        Assert.Null(codes.Redeem(wrong, verifier)); // a failed attempt burns the code

        string code = codes.Issue(account, challenge);
        Assert.Equal(account, codes.Redeem(code, verifier));
        Assert.Null(codes.Redeem(code, verifier));
    }

    [Fact]
    public void Codes_Expire()
    {
        var time = new FakeTimeProvider();
        var codes = new LoginCodes(time);
        var (verifier, challenge) = Pkce();
        string code = codes.Issue(Guid.NewGuid(), challenge);
        time.Advance(LoginCodes.Lifetime + TimeSpan.FromSeconds(1));
        Assert.Null(codes.Redeem(code, verifier));
    }

    [Fact]
    public void The_GitHub_Handlers_Real_Issuer_Is_Accepted_For_Admin_Sign_In()
    {
        // The GitHub library labels claims "GitHub", not with the scheme name "github"; the first
        // version of the dashboard compared against the scheme name and refused every real sign-in.
        var issuer = new AspNet.Security.OAuth.GitHub.GitHubAuthenticationOptions().ClaimsIssuer!;
        Assert.True(AcidBoy.Server.Admin.AdminSetup.IsGitHubIssuer(issuer));
        Assert.False(AcidBoy.Server.Admin.AdminSetup.IsGitHubIssuer("Discord"));
        Assert.False(AcidBoy.Server.Admin.AdminSetup.IsGitHubIssuer("Google"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:51234/callback", true)]
    [InlineData("http://localhost:8080/", true)]
    [InlineData("http://[::1]:9000/cb", true)]
    [InlineData("https://127.0.0.1:51234/callback", false)]
    [InlineData("http://example.com/callback", false)]
    [InlineData("http://192.168.1.10/callback", false)]
    [InlineData("acidboy://callback", false)]
    [InlineData(null, false)]
    public void Only_Loopback_Redirects_Are_Allowed(string? uri, bool allowed) =>
        Assert.Equal(allowed, OAuthSetup.IsLoopback(uri));

    [Theory]
    [InlineData("http://127.0.0.1:51234/callback", true)]
    [InlineData("acidboy://auth/callback", true)]
    [InlineData("acidboy://auth/callback?x=1", false)]
    [InlineData("ACIDBOY://auth/callback", false)]
    [InlineData("acidboy://callback", false)]
    [InlineData("acidboy://evil.example/auth/callback", false)]
    [InlineData("otherapp://auth/callback", false)]
    [InlineData("https://acidboy.example/auth/callback", false)]
    [InlineData(null, false)]
    public void Loopback_And_The_Apps_Own_Scheme_Are_Allowed_Redirects(string? uri, bool allowed) =>
        Assert.Equal(allowed, OAuthSetup.IsAllowedRedirect(uri));
}

public class RelayTicketTests
{
    private static Relay.RelayTickets Create(TimeProvider time) =>
        new(Options.Create(new AuthOptions { SigningKey = ServerFixture.SigningKey }), time);

    [Fact]
    public void A_Ticket_Admits_Its_Account_Once()
    {
        var tickets = Create(TimeProvider.System);
        Guid match = Guid.NewGuid(), account = Guid.NewGuid();
        string ticket = tickets.Issue(match, account);

        Assert.Null(tickets.Redeem(ticket, Guid.NewGuid())); // another match
        Assert.Equal(account, tickets.Redeem(ticket, match));
        Assert.Null(tickets.Redeem(ticket, match)); // single use
    }

    [Fact]
    public void Tampered_And_Expired_Tickets_Are_Rejected()
    {
        var time = new FakeTimeProvider();
        var tickets = Create(time);
        Guid match = Guid.NewGuid();
        string ticket = tickets.Issue(match, Guid.NewGuid());

        var bytes = Base64Url.DecodeFromChars(ticket);
        bytes[20] ^= 1; // a different account id
        Assert.Null(tickets.Redeem(Base64Url.EncodeToString(bytes), match));
        Assert.Null(tickets.Redeem("not a ticket", match));

        time.Advance(Relay.RelayTickets.Lifetime + TimeSpan.FromSeconds(1));
        Assert.Null(tickets.Redeem(ticket, match));
    }
}

[Collection(ServerCollection.Name)]
public class AuthTests(ServerFixture server)
{
    [DockerFact]
    public async Task Dev_Login_Returns_Tokens_That_Work()
    {
        await using var player = await server.SignInAsync("ash");
        var me = await player.Http.GetFromJsonAsync<AccountDto>("/me");
        Assert.Equal(player.Id, me!.Id);
        Assert.StartsWith("ash-", me.DisplayName);
    }

    [DockerFact]
    public async Task Requests_Without_A_Token_Are_Rejected()
    {
        using var http = server.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/me/matches")).StatusCode);
    }

    [DockerFact]
    public async Task Refresh_Tokens_Rotate_And_Can_Be_Revoked()
    {
        await using var player = await server.SignInAsync("gary");
        using var http = server.Factory.CreateClient();

        var first = await http.PostAsJsonAsync("/auth/refresh", new RefreshRequest(player.Tokens.RefreshToken));
        first.EnsureSuccessStatusCode();
        var rotated = (await first.Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(player.Id, rotated.Account.Id);

        // The old refresh token was replaced.
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/auth/refresh", new RefreshRequest(player.Tokens.RefreshToken))).StatusCode);

        (await http.PostAsJsonAsync("/auth/logout", new RefreshRequest(rotated.RefreshToken))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/auth/refresh", new RefreshRequest(rotated.RefreshToken))).StatusCode);
    }

    [DockerFact]
    public async Task Providers_List_Includes_The_Dev_Login_Only_When_Enabled()
    {
        using var http = server.Factory.CreateClient();
        var providers = await http.GetFromJsonAsync<List<ProviderDto>>("/auth/providers");
        Assert.Contains(providers!, p => p.Id == AuthProviders.Dev);
        Assert.DoesNotContain(providers!, p => p.Id == AuthProviders.GitHub); // no client id configured
    }
}
