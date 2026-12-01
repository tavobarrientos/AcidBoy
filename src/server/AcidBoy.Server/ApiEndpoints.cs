using AcidBoy.Online;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Lobby;
using AcidBoy.Server.Matches;

namespace AcidBoy.Server;

public static class ApiEndpoints
{
    public const int MaxResultPayload = 4096;

    public static void MapApiEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("").RequireAuthorization();

        api.MapGet("/me/matches", async (HttpContext context, MatchService matches, int? page, CancellationToken ct) =>
            await matches.HistoryAsync(context.User.AccountId(), Math.Max(page ?? 0, 0), 20, ct));

        // Only the match's two players can see it.
        api.MapGet("/me/matches/{matchId:guid}", async (Guid matchId, HttpContext context, MatchService matches, CancellationToken ct) =>
            await matches.DetailAsync(context.User.AccountId(), matchId, ct) is { } detail ? Results.Ok(detail) : Results.NotFound());

        api.MapGet("/me/records", async (HttpContext context, MatchService matches, CancellationToken ct) =>
            await matches.RecordsAsync(context.User.AccountId(), ct));

        api.MapGet("/leaderboards", async (LeaderboardService boards, CancellationToken ct) => await boards.GamesAsync(ct));

        api.MapGet("/leaderboards/{gameKey}", async (string gameKey, int? top, LeaderboardService boards, CancellationToken ct) =>
            gameKey.Length is 0 or > 32 ? Results.NotFound() : Results.Ok(await boards.TopAsync(gameKey, top ?? 50, ct)));

        api.MapPost("/matches/{matchId:guid}/results", async (Guid matchId, ReportResultRequest report, HttpContext context, MatchService matches, CancellationToken ct) =>
        {
            if (report.Sequence is < 0 or > 10_000 || report.Payload.Length > MaxResultPayload || !IsJsonObject(report.Payload))
                return Results.BadRequest("Invalid result.");
            return await matches.ReportResultAsync(matchId, context.User.AccountId(), report, ct) switch
            {
                MatchService.ReportOutcome.Recorded => Results.NoContent(),
                MatchService.ReportOutcome.NotFound => Results.NotFound(),
                MatchService.ReportOutcome.NotAPlayer => Results.Forbid(),
                _ => Results.Conflict(),
            };
        });

        api.MapGet("/me/friends", async (HttpContext context, FriendService friends, CancellationToken ct) =>
            await friends.ListAsync(context.User.AccountId(), ct));

        // Sends a request, or accepts the other player's pending request.
        api.MapPost("/me/friends/{accountId:guid}", async (Guid accountId, HttpContext context, FriendService friends, CancellationToken ct) =>
            await friends.RequestAsync(context.User.AccountId(), accountId, ct) switch
            {
                FriendService.RequestOutcome.NotFound => Results.NotFound(),
                FriendService.RequestOutcome.Self => Results.BadRequest("You cannot befriend yourself."),
                FriendService.RequestOutcome.TooMany => Results.BadRequest($"You can have at most {FriendService.MaxFriends} friends and requests."),
                var outcome => Results.Ok(outcome.ToString()),
            });

        // Removes a friend, declines a request or withdraws one.
        api.MapDelete("/me/friends/{accountId:guid}", async (Guid accountId, HttpContext context, FriendService friends, CancellationToken ct) =>
            await friends.RemoveAsync(context.User.AccountId(), accountId, ct) ? Results.NoContent() : Results.NotFound());

        api.MapGet("/accounts", async (string? name, HttpContext context, FriendService friends, CancellationToken ct) =>
            await friends.SearchAsync(context.User.AccountId(), name ?? "", ct));
    }

    private static bool IsJsonObject(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
