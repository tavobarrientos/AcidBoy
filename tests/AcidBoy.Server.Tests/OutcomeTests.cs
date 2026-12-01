using System.Net;
using System.Net.Http.Json;
using AcidBoy.Online;
using AcidBoy.Server.Matches;
using Microsoft.Extensions.DependencyInjection;

namespace AcidBoy.Server.Tests;

/// <summary>Who won a match, players' records and leaderboards, from verified results.</summary>
[Collection(ServerCollection.Name)]
public class OutcomeTests(ServerFixture server)
{
    private async Task<Guid> CreateMatchAsync(TestPlayer host, TestPlayer guest, string title)
    {
        using var scope = server.Factory.Services.CreateScope();
        var match = await scope.ServiceProvider.GetRequiredService<MatchService>()
            .CreateAsync(host.Id, new GameInfo(title, null), guest.Id, new GameInfo(title, null), null);
        return match.Id;
    }

    private async Task EndAsync(Guid matchId, Guid endedBy)
    {
        using var scope = server.Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MatchService>().EndAsync(matchId, MatchEndReason.Clean, 1234, endedBy);
    }

    /// <summary>Both players report the same result (it becomes verified).</summary>
    private static async Task BothReportAsync(TestPlayer host, TestPlayer guest, Guid matchId, int sequence, ResultKind kind, string payload)
    {
        (await host.Http.PostAsJsonAsync($"/matches/{matchId}/results", new ReportResultRequest(sequence, kind, payload))).EnsureSuccessStatusCode();
        (await guest.Http.PostAsJsonAsync($"/matches/{matchId}/results", new ReportResultRequest(sequence, kind, payload))).EnsureSuccessStatusCode();
    }

    private static string Pvp(string game, int round, string winner, int host, int guest) =>
        System.Text.Json.JsonSerializer.Serialize(new { game, round, winner, score = new { host, guest } });

    private static async Task<MatchDetailDto> DetailAsync(TestPlayer player, Guid matchId) =>
        (await player.Http.GetFromJsonAsync<MatchDetailDto>($"/me/matches/{matchId}"))!;

    private static async Task<PlayerRecordDto?> RecordAsync(TestPlayer player, string game) =>
        (await player.Http.GetFromJsonAsync<List<PlayerRecordDto>>("/me/records"))!.SingleOrDefault(r => r.GameKey == game);

    [DockerFact]
    public async Task A_Verified_Set_Decides_The_Match_And_Updates_Records_And_The_Leaderboard()
    {
        await using var host = await server.SignInAsync("champ");
        await using var guest = await server.SignInAsync("challenger");
        var id = await CreateMatchAsync(host, guest, "TETRIS");

        await BothReportAsync(host, guest, id, 0, ResultKind.Battle, Pvp("tetris", 1, "guest", 0, 1));
        await BothReportAsync(host, guest, id, 1, ResultKind.Battle, Pvp("tetris", 2, "host", 1, 1));
        Assert.Equal(MatchOutcome.Undecided, (await DetailAsync(host, id)).Summary.Outcome); // still playing, no set yet

        await BothReportAsync(host, guest, id, 2, ResultKind.Set, Pvp("tetris", 2, "host", 5, 3));
        var hostView = (await DetailAsync(host, id)).Summary;
        var guestView = (await DetailAsync(guest, id)).Summary;
        Assert.Equal(MatchOutcome.Won, hostView.Outcome);
        Assert.Equal(MatchOutcome.Lost, guestView.Outcome);
        Assert.Equal("tetris", hostView.GameKey);
        Assert.Equal((1, 1), (hostView.Wins, hostView.Losses)); // verified rounds won and lost

        var record = await RecordAsync(host, "tetris");
        Assert.Equal((1, 0, 0, 1, 1), (record!.Wins, record.Losses, record.Draws, record.RoundsWon, record.RoundsLost));
        Assert.Equal(1, (await RecordAsync(guest, "tetris"))!.Losses);

        var board = await host.Http.GetFromJsonAsync<LeaderboardDto>("/leaderboards/tetris?top=100");
        int hostRank = board!.Entries.Single(e => e.Player.Id == host.Id).Rank;
        int guestRank = board.Entries.Single(e => e.Player.Id == guest.Id).Rank;
        Assert.True(hostRank < guestRank);
        Assert.Contains(await host.Http.GetFromJsonAsync<List<LeaderboardGameDto>>("/leaderboards") ?? [], g => g.GameKey == "tetris");

        // Ending the match afterwards changes nothing, and records are not counted twice.
        await EndAsync(id, guest.Id);
        Assert.Equal(1, (await RecordAsync(host, "tetris"))!.Wins);
        var detail = await DetailAsync(host, id);
        Assert.Equal(guest.Id, detail.EndedBy!.Id);
        Assert.Equal(1234, detail.BytesRelayed);
    }

    [DockerFact]
    public async Task One_Sided_Results_Never_Count()
    {
        await using var host = await server.SignInAsync("liar");
        await using var guest = await server.SignInAsync("honest");
        var id = await CreateMatchAsync(host, guest, "TETRIS");

        (await host.Http.PostAsJsonAsync($"/matches/{id}/results",
            new ReportResultRequest(0, ResultKind.Set, Pvp("tetris", 5, "host", 5, 0)))).EnsureSuccessStatusCode();
        await EndAsync(id, host.Id);

        var detail = await DetailAsync(host, id);
        Assert.Equal(MatchOutcome.Undecided, detail.Summary.Outcome);
        Assert.False(Assert.Single(detail.Summary.Results).Verified);
        Assert.Null(await RecordAsync(host, "tetris"));

        // Disagreeing reports are not verified either.
        var id2 = await CreateMatchAsync(host, guest, "TETRIS");
        (await host.Http.PostAsJsonAsync($"/matches/{id2}/results", new ReportResultRequest(0, ResultKind.Set, Pvp("tetris", 5, "host", 5, 0)))).EnsureSuccessStatusCode();
        (await guest.Http.PostAsJsonAsync($"/matches/{id2}/results", new ReportResultRequest(0, ResultKind.Set, Pvp("tetris", 5, "guest", 0, 5)))).EnsureSuccessStatusCode();
        Assert.Equal(MatchOutcome.Undecided, (await DetailAsync(guest, id2)).Summary.Outcome);
    }

    [DockerFact]
    public async Task Without_A_Set_The_Rounds_Decide_When_The_Match_Ends()
    {
        await using var host = await server.SignInAsync("ash");
        await using var guest = await server.SignInAsync("gary");
        var id = await CreateMatchAsync(host, guest, "POKEMON RED");

        await BothReportAsync(host, guest, id, 0, ResultKind.Battle, Pvp("pokemon-gen1", 1, "host", 1, 0));
        await BothReportAsync(host, guest, id, 1, ResultKind.Battle, Pvp("pokemon-gen1", 2, "guest", 1, 1));
        await BothReportAsync(host, guest, id, 2, ResultKind.Battle, Pvp("pokemon-gen1", 3, "guest", 1, 2));
        Assert.Equal(MatchOutcome.Undecided, (await DetailAsync(guest, id)).Summary.Outcome);

        await EndAsync(id, host.Id);
        var guestView = (await DetailAsync(guest, id)).Summary;
        Assert.Equal(MatchOutcome.Won, guestView.Outcome);
        Assert.Equal((2, 1), (guestView.Wins, guestView.Losses));
        Assert.Equal(1, (await RecordAsync(guest, "pokemon-gen1"))!.Wins);
        Assert.Equal(1, (await RecordAsync(host, "pokemon-gen1"))!.Losses);
    }

    [DockerFact]
    public async Task Only_The_Two_Players_Can_See_A_Match()
    {
        await using var host = await server.SignInAsync("p1");
        await using var guest = await server.SignInAsync("p2");
        await using var stranger = await server.SignInAsync("nosy");
        var id = await CreateMatchAsync(host, guest, "TETRIS");
        Assert.Equal(HttpStatusCode.OK, (await guest.Http.GetAsync($"/me/matches/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Http.GetAsync($"/me/matches/{id}")).StatusCode);
    }
}
