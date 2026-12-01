using System.Diagnostics;
using AcidBoy.Desktop.Link;
using AcidBoy.Desktop.Online;
using AcidBoy.Online;

namespace AcidBoy.Server.Tests;

/// <summary>A test against a running server over real sockets; set ACIDBOY_SERVER_URL (with dev login enabled) to run it.</summary>
public sealed class LiveServerFactAttribute : FactAttribute
{
    public static string? Url => Environment.GetEnvironmentVariable("ACIDBOY_SERVER_URL");

    public LiveServerFactAttribute()
    {
        if (string.IsNullOrEmpty(Url)) Skip = "Set ACIDBOY_SERVER_URL to test against a running server";
    }
}

public class LiveServerTests
{
    private static void WaitFor(Func<bool> condition, Action poll)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 15_000) throw new TimeoutException("timed out");
            poll();
            Thread.Sleep(10);
        }
    }

    [LiveServerFact]
    public void Two_Emulators_Link_Over_Real_WebSockets()
    {
        var url = new Uri(LiveServerFactAttribute.Url!.TrimEnd('/') + "/");
        using var red = new OnlineClient(url);
        using var blue = new OnlineClient(url);
        void Poll()
        {
            red.Poll();
            blue.Poll();
        }
        MatchReadyDto? redReady = null, blueReady = null;
        red.MatchReady += r => redReady = r;
        blue.MatchReady += r => blueReady = r;
        blue.ChallengeReceived += c => blue.RespondToChallenge(c, true);

        red.SignInDev("live-red-" + Guid.NewGuid().ToString("N")[..6]);
        blue.SignInDev("live-blue-" + Guid.NewGuid().ToString("N")[..6]);
        WaitFor(() => red.IsOnline && blue.IsOnline, Poll);
        red.JoinChannel("general");
        WaitFor(() => red.Lobby is not null, Poll);
        blue.JoinChannel("general");
        WaitFor(() => red.Members.Count == 2, Poll);
        red.Challenge(blue.Account!);
        WaitFor(() => redReady is not null && blueReady is not null, Poll);

        using var a = NetworkLink.Connect(ct => red.OpenRelayAsync(redReady!, ct), "RED", null, true, "live");
        var b = NetworkLink.Connect(ct => blue.OpenRelayAsync(blueReady!, ct), "BLUE", null, false, "live");
        WaitFor(() => a.PeerTitle is not null && b.PeerTitle is not null, () =>
        {
            a.Poll();
            b.Poll();
        });

        bool closed = false;
        a.Closed += _ => closed = true;
        b.Dispose();
        WaitFor(() => closed, a.Poll);
        Assert.Null(a.Error);

        red.LoadHistory();
        WaitFor(() => red.History.Any(m => m.MatchId == redReady!.MatchId && m.EndReason == MatchEndReason.Clean), () =>
        {
            Poll();
            if (Random.Shared.Next(20) == 0) red.LoadHistory();
        });
    }
}
