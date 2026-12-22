using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Online;
using Microsoft.AspNetCore.Http.Connections;

namespace AcidBoy.Server.Tests;

/// <summary>The emulator's online client against the real server (in memory).</summary>
[Collection(ServerCollection.Name)]
public class OnlineClientTests(ServerFixture server)
{
    private OnlineClient Create() => Create(server.Factory);

    private static OnlineClient Create(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory) => new(factory.Server.BaseAddress,
        handlerFactory: () => factory.Server.CreateHandler(),
        relayConnector: (uri, ct) => factory.Server.CreateWebSocketClient().ConnectAsync(uri, ct),
        hubOptions: o => o.Options.Transports = HttpTransportType.LongPolling);

    private static void WaitFor(Func<bool> condition, params OnlineClient[] clients)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 10_000) throw new TimeoutException("the client did not reach the expected state");
            foreach (var client in clients) client.Poll();
            Thread.Sleep(10);
        }
    }

    [DockerFact]
    public async Task Two_Clients_Meet_Challenge_And_Link_Through_The_Relay()
    {
        using var red = Create();
        using var blue = Create();
        string? redToken = null;
        red.RefreshTokenChanged += (_, t) => redToken = t;
        MatchReadyDto? redReady = null, blueReady = null;
        red.MatchReady += r => redReady = r;
        blue.MatchReady += r => blueReady = r;
        blue.ChallengeReceived += c => blue.RespondToChallenge(c, accept: true);

        red.SetGame(new GameInfo("POKEMON RED", new string('a', 40)));
        red.SignInDev("red-" + Guid.NewGuid().ToString("N")[..8]);
        blue.SignInDev("blue-" + Guid.NewGuid().ToString("N")[..8]);
        WaitFor(() => red.IsOnline && blue.IsOnline, red, blue);
        Assert.NotNull(redToken);

        bool joined = false;
        red.JoinChannel("pokemon-gen1", () => joined = true);
        WaitFor(() => joined, red);
        blue.JoinChannel("pokemon-gen1");
        WaitFor(() => red.Members.Count == 2 && blue.Lobby is not null, red, blue);
        Assert.Contains(blue.Members, m => m.Game?.Title == "POKEMON RED");

        // Joins show up in the chat as notices, between the players' own messages.
        Assert.Contains(red.Chat, c => OnlineClient.IsNotice(c) && c.Text == $"{blue.Account!.DisplayName} joined");
        var arrived = new List<ChatMessageDto>();
        red.ChatArrived += arrived.Add;
        blue.SendChat("hello");
        WaitFor(() => red.Chat.Any(c => c.Text == "hello"), red, blue);
        Assert.Contains(arrived, c => c.Text == "hello" && !OnlineClient.IsNotice(c));

        red.Challenge(blue.Account!);
        WaitFor(() => redReady is not null && blueReady is not null, red, blue);
        Assert.True(redReady!.IsHost);

        using var a = NetworkLink.Connect(ct => red.OpenRelayAsync(redReady, ct), "POKEMON RED", null, true, "online");
        using var b = NetworkLink.Connect(ct => blue.OpenRelayAsync(blueReady!, ct), "POKEMON BLUE", null, false, "online");
        var clock = Stopwatch.StartNew();
        while (a.PeerTitle is null || b.PeerTitle is null)
        {
            Assert.True(clock.ElapsedMilliseconds < 10_000, "relay did not connect");
            a.Poll();
            b.Poll();
            Thread.Sleep(10);
        }
        Assert.Equal("POKEMON BLUE", a.PeerTitle);

        red.ReportResult(redReady.MatchId, new ReportResultRequest(0, ResultKind.Battle, """{"winner":"host"}"""));
        blue.ReportResult(blueReady!.MatchId, new ReportResultRequest(0, ResultKind.Battle, """{"winner":"host"}"""));
        await Task.Delay(500);
        red.LoadHistory();
        WaitFor(() => red.History.Any(m => m.MatchId == redReady.MatchId && m.Results.Count == 1 && m.Results[0].Verified), red);
        Assert.True(red.History[0].WasHost);
    }

    [DockerFact]
    public void A_Saved_Refresh_Token_Resumes_The_Session_And_Signing_Out_Revokes_It()
    {
        string? token = null;
        string name = "resume-" + Guid.NewGuid().ToString("N")[..8];
        using (var first = Create())
        {
            first.RefreshTokenChanged += (_, t) => token = t;
            first.SignInDev(name);
            WaitFor(() => first.IsOnline, first);
        }
        Assert.NotNull(token);

        using var second = Create();
        string? latest = token;
        second.RefreshTokenChanged += (_, t) => latest = t;
        second.Resume(token!);
        WaitFor(() => second.IsOnline, second);
        Assert.Equal(name, second.Account!.DisplayName);
        Assert.NotEqual(token, latest); // rotated

        second.SignOut();
        Assert.Null(latest);
        Thread.Sleep(300); // logout is sent in the background

        using var third = Create();
        third.Resume(token!); // the first token was already rotated away
        WaitFor(() => third.State == OnlineState.SignedOut && third.LastError is not null, third);
    }

    [DockerFact]
    public void Adding_A_Server_Checks_That_It_Is_A_Compatible_AcidBoy_Server()
    {
        using var client = new OnlineClient(null, handlerFactory: () => server.Factory.Server.CreateHandler());
        Assert.Null(client.Server);

        ServerInfoDto? info = null;
        string? error = "pending";
        client.Probe(server.Factory.Server.BaseAddress, (i, e) => (info, error) = (i, e));
        WaitFor(() => error != "pending", client);
        Assert.Null(error);
        Assert.Equal(OnlineProtocol.Version, info!.ProtocolVersion);

        // Something else answers at this path: no /info there.
        error = "pending";
        client.Probe(new Uri(server.Factory.Server.BaseAddress, "not-acidboy/"), (i, e) => (info, error) = (i, e));
        WaitFor(() => error != "pending", client);
        Assert.StartsWith("No AcidBoy server answers", error);
        Assert.Null(info);
    }

    [DockerFact]
    public void Signing_In_Checks_The_Server_First()
    {
        using var client = Create();
        client.SetServer(new Uri(server.Factory.Server.BaseAddress, "not-acidboy/"));
        WaitFor(() => client.LastError is not null, client);
        Assert.StartsWith("No AcidBoy server answers", client.LastError);

        client.SetServer(server.Factory.Server.BaseAddress);
        WaitFor(() => client.Providers.Count > 0, client);
        Assert.Equal(OnlineProtocol.Version, client.Info!.ProtocolVersion);
        Assert.Null(client.LastError);
    }

    [DockerFact]
    public void Players_Create_A_Password_Account_And_Sign_In_From_The_Emulator()
    {
        string name = "emu-" + Guid.NewGuid().ToString("N")[..8];
        using (var first = Create(server.PasswordServer))
        {
            first.Register(name, "a long password");
            WaitFor(() => first.IsOnline, first);
            Assert.True(first.Info!.PasswordSignIn);
        }

        using var second = Create(server.PasswordServer);
        second.SignInPassword(name, "wrong password");
        WaitFor(() => second.State == OnlineState.SignedOut && second.LastError is not null, second);
        Assert.Equal("Wrong username or password.", second.LastError);

        second.SignInPassword(name, "a long password");
        WaitFor(() => second.IsOnline, second);
        Assert.Equal(name, second.Account!.DisplayName);

        string? changeError = "pending";
        second.ChangePassword("a long password", "another long password", e => changeError = e);
        WaitFor(() => changeError != "pending", second);
        Assert.Null(changeError);
    }

    [DockerFact]
    public void Switching_Servers_Keeps_Each_Sign_In()
    {
        using var client = Create();
        var events = new List<(Uri Server, string? Token)>();
        client.RefreshTokenChanged += (s, t) => events.Add((s, t));
        client.SignInDev("switch-" + Guid.NewGuid().ToString("N")[..8]);
        WaitFor(() => client.IsOnline, client);
        var home = server.Factory.Server.BaseAddress;
        string token = events.Last(e => e.Server == home).Token!;

        // Away to another server and back: the sign-in was neither forgotten nor revoked.
        client.SetServer(new Uri(home, "elsewhere/"));
        Assert.DoesNotContain(events, e => e.Token is null);
        Assert.Equal(OnlineState.SignedOut, client.State);

        client.SetServer(home, token);
        WaitFor(() => client.IsOnline, client);
        Assert.All(events, e => Assert.Equal(home, e.Server));
    }

    [DockerFact]
    public void Wrong_Room_Passwords_Are_Reported()
    {
        using var owner = Create();
        using var guest = Create();
        owner.SignInDev("owner-" + Guid.NewGuid().ToString("N")[..8]);
        guest.SignInDev("guest-" + Guid.NewGuid().ToString("N")[..8]);
        WaitFor(() => owner.IsOnline && guest.IsOnline, owner, guest);

        owner.CreateRoom("pw");
        WaitFor(() => owner.Lobby?.InviteCode is not null, owner);
        string? error = null;
        guest.JoinRoom(owner.Lobby!.InviteCode!, "nope", failed: e => error = e);
        WaitFor(() => error is not null, guest);
        Assert.Equal("Wrong room password.", error);

        guest.JoinRoom(owner.Lobby.InviteCode!, "pw");
        WaitFor(() => owner.Members.Count == 2, owner, guest);
    }

    [DockerFact]
    public void Players_Who_Join_At_Once_All_See_Each_Other()
    {
        const int Guests = 5, Rounds = 4;
        for (int round = 0; round < Rounds; round++)
        {
            var clients = Enumerable.Range(0, Guests + 1).Select(_ => Create()).ToArray();
            try
            {
                foreach (var client in clients) client.SignInDev("crowd-" + Guid.NewGuid().ToString("N")[..8]);
                WaitFor(() => clients.All(c => c.IsOnline), clients);
                clients[0].CreateRoom(null);
                WaitFor(() => clients[0].Lobby?.InviteCode is not null, clients);

                // Every guest asks at the same moment, so joins cross the replies to the others' joins.
                foreach (var guest in clients[1..]) guest.JoinRoom(clients[0].Lobby!.InviteCode!, null);
                var everyone = clients.Select(c => c.Account!.Id).Order().ToArray();
                bool AllSeeEveryone() => clients.All(c => c.Members.Select(m => m.AccountId).Order().SequenceEqual(everyone));
                try
                {
                    WaitFor(AllSeeEveryone, clients);
                }
                catch (TimeoutException)
                {
                    Assert.Fail($"round {round}: " + string.Join("; ", clients.Select(c => $"{c.Account!.DisplayName} sees {c.Members.Count}")));
                }
            }
            finally
            {
                foreach (var client in clients) client.Dispose();
            }
        }
    }
}
