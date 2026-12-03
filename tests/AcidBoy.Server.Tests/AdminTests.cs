using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.RegularExpressions;
using AcidBoy.Online;
using AcidBoy.Server.Admin;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AcidBoy.Server.Tests;

[Collection(ServerCollection.Name)]
public class AdminTests(ServerFixture server)
{
    // ------------------------------------------------------------------ helpers

    /// <summary>Creates an account with a role directly in the database.</summary>
    private async Task<Guid> CreateAccountAsync(string name, AccountRole role, string? githubId = null)
    {
        using var scope = server.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcidBoyDb>();
        var account = new Account { DisplayName = $"{name}-{Guid.NewGuid():N}"[..20], Role = role };
        if (githubId is not null) account.Logins.Add(new ExternalLogin { Provider = AuthProviders.GitHub, ProviderUserId = githubId });
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account.Id;
    }

    private async Task<Account> AccountAsync(Guid id)
    {
        using var scope = server.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().Accounts.AsNoTracking().FirstAsync(a => a.Id == id);
    }

    /// <summary>Runs an AdminService call as <paramref name="actor"/>, the way a dashboard page does.</summary>
    private async Task AsStaff(Guid actor, Func<AdminService, System.Security.Claims.ClaimsPrincipal, Task> action)
    {
        using var scope = server.Factory.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<AdminService>(), TestAdminHandler.Principal(actor));
    }

    private async Task<T> AsStaff<T>(Guid actor, Func<AdminService, System.Security.Claims.ClaimsPrincipal, Task<T>> action)
    {
        using var scope = server.Factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AdminService>(), TestAdminHandler.Principal(actor));
    }

    private HttpClient Browser(Guid? asAccount = null)
    {
        var http = server.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (asAccount is { } id) http.DefaultRequestHeaders.Add(TestAdminHandler.Header, id.ToString());
        return http;
    }

    // ------------------------------------------------------------------ who gets in

    [DockerFact]
    public async Task Signed_Out_Visitors_Are_Sent_To_The_GitHub_Sign_In()
    {
        using var http = Browser();
        var response = await http.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("http://localhost/admin/login", response.Headers.Location!.ToString());

        var login = await http.GetStringAsync("/admin/login");
        Assert.Contains("Sign in with GitHub", login);

        // GitHub is not configured in tests: the button explains instead of failing.
        var github = await http.GetAsync("/admin/login/github");
        Assert.Equal("/admin/login?error=github-not-configured", github.Headers.Location!.ToString());
    }

    [DockerFact]
    public async Task Game_Tokens_And_The_Dev_Login_Do_Not_Open_The_Dashboard()
    {
        await using var player = await server.SignInAsync("sneaky");
        // Make the dev-login account an Admin: its game token must still not work on /admin.
        using (var scope = server.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcidBoyDb>();
            var account = await db.Accounts.FirstAsync(a => a.Id == player.Id);
            account.Role = AccountRole.Admin;
            await db.SaveChangesAsync();
        }
        using var http = Browser();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.Tokens.AccessToken);
        var response = await http.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/admin/login", response.Headers.Location!.ToString());
    }

    [DockerFact]
    public async Task Players_Are_Denied_And_Moderators_Cannot_Open_Admin_Pages()
    {
        var player = await CreateAccountAsync("player", AccountRole.Player);
        var moderator = await CreateAccountAsync("mod", AccountRole.Moderator);
        var admin = await CreateAccountAsync("admin", AccountRole.Admin);

        using (var http = Browser(player))
            Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/admin/")).StatusCode);

        using (var http = Browser(moderator))
        {
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/admin/")).StatusCode);
            var live = await http.GetAsync("/admin/live");
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            Assert.Contains("Linked now", await live.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/admin/roles")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/admin/channels")).StatusCode);
        }

        using (var http = Browser(admin))
        {
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/admin/roles")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/admin/channels")).StatusCode);
        }
    }

    [DockerFact]
    public async Task The_Live_Dashboard_Connection_Admits_Staff_Only()
    {
        var player = await CreateAccountAsync("peeker", AccountRole.Player);
        var moderator = await CreateAccountAsync("watcher", AccountRole.Moderator);
        const string negotiate = "/admin/_blazor/negotiate?negotiateVersion=1";

        using (var http = Browser())
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync(negotiate, null)).StatusCode);
        using (var http = Browser(player))
            Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsync(negotiate, null)).StatusCode);
        using (var http = Browser(moderator))
            Assert.Equal(HttpStatusCode.OK, (await http.PostAsync(negotiate, null)).StatusCode);
    }

    [DockerFact]
    public async Task Match_Pages_And_Leaderboards_Show_The_Winner()
    {
        var moderator = await CreateAccountAsync("referee", AccountRole.Moderator);
        var host = await CreateAccountAsync("mario", AccountRole.Player);
        var guest = await CreateAccountAsync("luigi", AccountRole.Player);
        Guid matchId;
        using (var scope = server.Factory.Services.CreateScope())
        {
            var matches = scope.ServiceProvider.GetRequiredService<AcidBoy.Server.Matches.MatchService>();
            var match = await matches.CreateAsync(host, new GameInfo("TETRIS", null), guest, new GameInfo("TETRIS", null), "channel:tetris");
            matchId = match.Id;
            const string round = """{"game":"tetris","round":1,"winner":"guest","score":{"host":0,"guest":1}}""";
            const string set = """{"game":"tetris","round":1,"winner":"guest","score":{"host":3,"guest":5}}""";
            foreach (var (seq, kind, payload) in new[] { (0, ResultKind.Battle, round), (1, ResultKind.Set, set) })
            {
                await matches.ReportResultAsync(matchId, host, new ReportResultRequest(seq, kind, payload));
                await matches.ReportResultAsync(matchId, guest, new ReportResultRequest(seq, kind, payload));
            }
            await matches.EndAsync(matchId, MatchEndReason.Clean, 4096, host);
        }
        var hostName = (await AccountAsync(host)).DisplayName;
        var guestName = (await AccountAsync(guest)).DisplayName;

        using var http = Browser(moderator);
        string list = await http.GetStringAsync($"/admin/matches?player={host}");
        Assert.Contains(hostName, list);
        Assert.Contains(guestName, list);

        string detail = await http.GetStringAsync($"/admin/matches/{matchId}");
        Assert.Contains($"{guestName} won", detail);
        Assert.Contains("Set:", detail);
        Assert.Contains("Verified", detail);
        Assert.Contains($"by {hostName}", detail); // who unplugged

        string boards = await http.GetStringAsync("/admin/leaderboards");
        Assert.Contains("Tetris", boards);

        string profile = await http.GetStringAsync($"/admin/players/{guest}");
        Assert.Contains("Records", profile);
    }

    [DockerFact]
    public async Task A_Revoked_Role_Takes_Effect_Immediately()
    {
        var admin = await CreateAccountAsync("boss", AccountRole.Admin);
        var moderator = await CreateAccountAsync("former", AccountRole.Moderator);
        using var http = Browser(moderator);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/admin/live")).StatusCode);

        await AsStaff(admin, (a, u) => a.SetRoleAsync(u, moderator, AccountRole.Player));
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/admin/live")).StatusCode);
        var refused = await Assert.ThrowsAsync<AdminException>(() => AsStaff(moderator, (a, u) => a.LiveAsync(u)));
        Assert.Contains("no longer have access", refused.Message);
    }

    [DockerFact]
    public async Task The_Stylesheet_Is_The_Generated_Tailwind_Css()
    {
        var moderator = await CreateAccountAsync("styled", AccountRole.Moderator);
        using var http = Browser(moderator);
        string page = await http.GetStringAsync("/admin/");
        string href = Regex.Match(page, "href=\"(admin[^\"]*\\.css)\"").Groups[1].Value;
        Assert.NotEmpty(href);
        string css = await http.GetStringAsync("/admin/" + href);
        Assert.Contains("--color-acid-500", css); // the theme
        Assert.Contains(".bg-acid-500", css);     // a utility the components use
    }

    // ------------------------------------------------------------------ roles

    [DockerFact]
    public async Task Bootstrap_Identities_Become_Admins()
    {
        using (var scope = server.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcidBoyDb>();
            if (!await db.ExternalLogins.AnyAsync(l => l.Provider == "github" && l.ProviderUserId == "bootstrap-test-1"))
                await CreateAccountAsync("boot", AccountRole.Player, "bootstrap-test-1");
        }
        await AdminSetup.PromoteBootstrapAccountsAsync(server.Factory.Services);

        using var check = server.Factory.Services.CreateScope();
        var account = await check.ServiceProvider.GetRequiredService<AcidBoyDb>().ExternalLogins
            .Where(l => l.Provider == "github" && l.ProviderUserId == "bootstrap-test-1").Select(l => l.Account!).FirstAsync();
        Assert.Equal(AccountRole.Admin, account.Role);
    }

    [DockerFact]
    public async Task Role_Rules_Are_Enforced()
    {
        var admin = await CreateAccountAsync("chief", AccountRole.Admin);
        var otherAdmin = await CreateAccountAsync("deputy", AccountRole.Admin);
        var moderator = await CreateAccountAsync("helper", AccountRole.Moderator);
        var player = await CreateAccountAsync("newbie", AccountRole.Player);

        await Assert.ThrowsAsync<AdminException>(() => AsStaff(admin, (a, u) => a.SetRoleAsync(u, admin, AccountRole.Moderator)));
        await Assert.ThrowsAsync<AdminException>(() => AsStaff(moderator, (a, u) => a.SetRoleAsync(u, player, AccountRole.Moderator)));
        await Assert.ThrowsAsync<AdminException>(() => AsStaff(moderator, (a, u) => a.BanAsync(u, otherAdmin, null, "no")));
        await Assert.ThrowsAsync<AdminException>(() => AsStaff(moderator, (a, u) => a.MuteAsync(u, moderator, null, "self")));
        await Assert.ThrowsAsync<AdminException>(() => AsStaff(admin, (a, u) => a.BanAsync(u, otherAdmin, null, "admins are demoted first")));
        await Assert.ThrowsAsync<AdminException>(() => AsStaff(moderator, (a, u) => a.CreateChannelAsync(u, "mods-only", "Nope", null)));

        await AsStaff(admin, (a, u) => a.SetRoleAsync(u, player, AccountRole.Moderator));
        Assert.Equal(AccountRole.Moderator, (await AccountAsync(player)).Role);
        await AsStaff(admin, (a, u) => a.SetRoleAsync(u, otherAdmin, AccountRole.Player));
        Assert.Equal(AccountRole.Player, (await AccountAsync(otherAdmin)).Role);
    }

    // ------------------------------------------------------------------ moderation

    [DockerFact]
    public async Task A_Ban_Signs_The_Player_Out_Everywhere_And_Ends_Their_Link()
    {
        var moderator = await CreateAccountAsync("judge", AccountRole.Moderator);
        await using var host = await server.SignInAsync("cheater");
        await using var guest = await server.SignInAsync("victim");
        await host.ConnectAsync();
        await guest.ConnectAsync();
        await host.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "general");
        await guest.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "general");
        var challenge = await host.Hub.InvokeAsync<Guid>(LobbyServer.Challenge, guest.Id);
        await guest.NextAsync<ChallengeDto>(LobbyClient.ChallengeReceived);
        await guest.Hub.InvokeAsync(LobbyServer.RespondToChallenge, challenge, true);
        var ready = await host.NextAsync<MatchReadyDto>(LobbyClient.MatchReady);
        var guestReady = await guest.NextAsync<MatchReadyDto>(LobbyClient.MatchReady);
        using var hostSocket = await server.ConnectRelayAsync(ready.MatchId, ready.RelayTicket);
        using var guestSocket = await server.ConnectRelayAsync(guestReady.MatchId, guestReady.RelayTicket);
        await hostSocket.SendAsync(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        await guestSocket.ReceiveAsync(new byte[16], CancellationToken.None); // relaying

        await AsStaff(moderator, (a, u) => a.BanAsync(u, host.Id, TimeSpan.FromDays(1), "cheating"));

        // Told why, then disconnected from the lobby.
        Assert.Contains("cheating", await host.NextAsync<string>(LobbyClient.Notice));
        // Its link ended as moderated.
        var history = await guest.Http.GetFromJsonAsync<List<MatchSummaryDto>>("/me/matches");
        for (int i = 0; i < 100 && history!.Single(m => m.MatchId == ready.MatchId).EndReason is null; i++)
        {
            await Task.Delay(50);
            history = await guest.Http.GetFromJsonAsync<List<MatchSummaryDto>>("/me/matches");
        }
        Assert.Equal(MatchEndReason.Moderated, history!.Single(m => m.MatchId == ready.MatchId).EndReason);

        // Its tokens stop working at once, and signing in again is refused with the reason.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Http.GetAsync("/me")).StatusCode);
        using var http = server.Factory.CreateClient();
        var refresh = await http.PostAsJsonAsync("/auth/refresh", new RefreshRequest(host.Tokens.RefreshToken));
        Assert.True(refresh.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        var again = await http.PostAsJsonAsync("/auth/dev", new DevLoginRequest(host.Account.DisplayName));
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        Assert.Contains("cheating", (await again.Content.ReadFromJsonAsync<ErrorResponse>())!.Error);

        // Unbanned, the player can sign in again.
        await AsStaff(moderator, (a, u) => a.UnbanAsync(u, host.Id));
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync("/auth/dev", new DevLoginRequest(host.Account.DisplayName))).StatusCode);
    }

    [DockerFact]
    public async Task A_Banned_Long_Polling_Player_Still_Receives_The_Ban_Notice()
    {
        // The losing timing, made certain: no poll is waiting when the ban lands (an earlier message completed it),
        // so the notice can only arrive on a poll made after the ban. Speaks the long-polling protocol over plain
        // HTTP to control exactly when polls happen.
        var moderator = await CreateAccountAsync("judge", AccountRole.Moderator);
        await using var player = await server.SignInAsync("polled");
        const char End = '\u001e'; // SignalR's record separator
        var negotiate = await player.Http.PostAsync($"{LobbyServer.Path}/negotiate?negotiateVersion=1", null);
        negotiate.EnsureSuccessStatusCode();
        var token = (await negotiate.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("connectionToken").GetString();
        var connection = $"{LobbyServer.Path}?id={Uri.EscapeDataString(token!)}";
        Assert.Equal("", await player.Http.GetStringAsync(connection)); // the first poll only starts the transport
        (await player.Http.PostAsync(connection, new StringContent($$"""{"protocol":"json","version":1}""" + End))).EnsureSuccessStatusCode();
        Assert.StartsWith("{}", await player.Http.GetStringAsync(connection)); // handshake answered; no poll pending now

        var lobby = server.Factory.Services.GetRequiredService<AcidBoy.Server.Lobby.LobbyState>();
        for (int i = 0; i < 100 && lobby.Find(player.Id) is null; i++) await Task.Delay(20);
        Assert.NotNull(lobby.Find(player.Id));

        await AsStaff(moderator, (a, u) => a.BanAsync(u, player.Id, TimeSpan.FromDays(1), "griefing"));

        // The next poll still delivers the notice...
        var poll = await player.Http.GetAsync(connection);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        var messages = await poll.Content.ReadAsStringAsync();
        Assert.Contains(LobbyClient.Notice, messages);
        Assert.Contains("griefing", messages);
        // ...but the player can't act on the connection or open a new one.
        var invoke = $$"""{"type":1,"target":"{{LobbyServer.SendChat}}","arguments":["hi"]}""" + End;
        Assert.Equal(HttpStatusCode.Unauthorized, (await player.Http.PostAsync(connection, new StringContent(invoke))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await player.Http.PostAsync($"{LobbyServer.Path}/negotiate?negotiateVersion=1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await player.Http.GetAsync("/me")).StatusCode);
    }

    [DockerFact]
    public async Task Mutes_And_Kicks_Take_Effect_Immediately()
    {
        var moderator = await CreateAccountAsync("warden", AccountRole.Moderator);
        await using var loud = await server.SignInAsync("loud");
        await using var witness = await server.SignInAsync("witness");
        await loud.ConnectAsync();
        await witness.ConnectAsync();
        await loud.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "general");
        await witness.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "general");

        await AsStaff(moderator, (a, u) => a.MuteAsync(u, loud.Id, TimeSpan.FromMinutes(10), "spam"));
        Assert.Contains("muted", await loud.NextAsync<string>(LobbyClient.Notice));
        var error = await Assert.ThrowsAsync<HubException>(() => loud.Hub.InvokeAsync(LobbyServer.SendChat, "hello?"));
        Assert.Contains("muted", error.Message);

        await AsStaff(moderator, (a, u) => a.UnmuteAsync(u, loud.Id));
        await loud.Hub.InvokeAsync(LobbyServer.SendChat, "sorry");
        await witness.NextAsync<ChatMessageDto>(LobbyClient.Chat, m => m.Text == "sorry");

        await AsStaff(moderator, (a, u) => a.KickAsync(u, loud.Id, "take a break"));
        Assert.Contains("take a break", await loud.NextAsync<string>(LobbyClient.Notice, n => n.Contains("removed")));
        await witness.NextAsync<Guid>(LobbyClient.MemberLeft, id => id == loud.Id);
        await Assert.ThrowsAsync<AdminException>(() => AsStaff(moderator, (a, u) => a.KickAsync(u, loud.Id, null))); // not in a lobby now
    }

    [DockerFact]
    public async Task Deleting_A_Channel_Moves_Its_Players_Out()
    {
        var admin = await CreateAccountAsync("builder", AccountRole.Admin);
        string id = "test-" + Guid.NewGuid().ToString("N")[..8];
        await AsStaff(admin, (a, u) => a.CreateChannelAsync(u, id, "Test channel", "for a test"));
        await AsStaff(admin, (a, u) => a.UpdateChannelAsync(u, id, "Renamed channel", null));

        await using var player = await server.SignInAsync("camper");
        await player.ConnectAsync();
        var channels = await player.Hub.InvokeAsync<List<ChannelDto>>(LobbyServer.ListChannels);
        Assert.Contains(channels, c => c.Id == id && c.Name == "Renamed channel");
        await player.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, id);

        await AsStaff(admin, (a, u) => a.DeleteChannelAsync(u, id));
        Assert.Contains("closed", await player.NextAsync<string>(LobbyClient.Notice));
        channels = await player.Hub.InvokeAsync<List<ChannelDto>>(LobbyServer.ListChannels);
        Assert.DoesNotContain(channels, c => c.Id == id);
    }

    [DockerFact]
    public async Task Every_Action_Is_Audited_And_Moderators_See_Only_Their_Own()
    {
        var admin = await CreateAccountAsync("auditor", AccountRole.Admin);
        var modA = await CreateAccountAsync("moda", AccountRole.Moderator);
        var modB = await CreateAccountAsync("modb", AccountRole.Moderator);
        var target = await CreateAccountAsync("target", AccountRole.Player);

        await AsStaff(modA, (a, u) => a.MuteAsync(u, target, TimeSpan.FromMinutes(5), "first"));
        await AsStaff(modB, (a, u) => a.UnmuteAsync(u, target));

        var mine = await AsStaff(modA, (a, u) => a.AuditAsync(u));
        Assert.Contains(mine, r => r.Action == AuditActions.Mute && r.TargetAccountId == target && r.Details.Contains("first"));
        Assert.All(mine, r => Assert.Equal(modA, r.ActorId));

        var all = await AsStaff(admin, (a, u) => a.AuditAsync(u, 0, 500));
        Assert.Contains(all, r => r.ActorId == modA && r.Action == AuditActions.Mute && r.TargetAccountId == target);
        Assert.Contains(all, r => r.ActorId == modB && r.Action == AuditActions.Unmute && r.TargetAccountId == target);
    }
}
