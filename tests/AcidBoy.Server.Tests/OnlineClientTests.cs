using System.Diagnostics;
using AcidBoy.Desktop.Link;
using AcidBoy.Desktop.Online;
using AcidBoy.Online;
using Microsoft.AspNetCore.Http.Connections;

namespace AcidBoy.Server.Tests;

/// <summary>The emulator's online client against the real server (in memory).</summary>
[Collection(ServerCollection.Name)]
public class OnlineClientTests(ServerFixture server)
{
    private OnlineClient Create() => new(server.Factory.Server.BaseAddress,
        handlerFactory: () => server.Factory.Server.CreateHandler(),
        relayConnector: (uri, ct) => server.Factory.Server.CreateWebSocketClient().ConnectAsync(uri, ct),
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
        red.RefreshTokenChanged += t => redToken = t;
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
            first.RefreshTokenChanged += t => token = t;
            first.SignInDev(name);
            WaitFor(() => first.IsOnline, first);
        }
        Assert.NotNull(token);

        using var second = Create();
        string? latest = token;
        second.RefreshTokenChanged += t => latest = t;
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
}
