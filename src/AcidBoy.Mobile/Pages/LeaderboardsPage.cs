using AcidBoy.Mobile.Game.Link;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>The player's own record in each game, and the games that have a leaderboard; both open the leaderboard.</summary>
internal sealed class LeaderboardsPage(LinkManager link) : OnlineSubPage("Leaderboards")
{
    protected override void Load()
    {
        Client.LoadRecords();
        Client.LoadLeaderboardGames();
    }

    protected override void Build(VerticalStackLayout body)
    {
        body.Children.Add(Section("My records"));
        if (Client.Records.Count == 0)
            body.Children.Add(Hint(Empty("No results yet: win a verified match in a supported game.")));
        else
            body.Children.Add(ListRows.Group(Client.Records.Select(record =>
                (View)ListRows.Row($"{record.GameName} · {OnlineText.Tally(record.Wins, record.Losses, record.Draws)}",
                    OnlineText.Details(record), tap: () => OpenBoard(record.GameKey)))));

        body.Children.Add(Section("Games"));
        if (Client.LeaderboardGames.Count == 0) body.Children.Add(Hint(Empty("No results yet.")));
        else
            body.Children.Add(ListRows.Group(Client.LeaderboardGames.Select(game =>
                (View)ListRows.Row(game.GameName, OnlineText.Count(game.Players, "player", "players"), tap: () => OpenBoard(game.GameKey)))));
    }

    private void OpenBoard(string gameKey) => Client.LoadLeaderboard(gameKey, board =>
    {
        if (IsShown) Open(() => new LeaderboardPage(board, link));
    });
}
