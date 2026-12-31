using AcidBoy.Mobile.Game.Link;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>One game's best players.</summary>
internal sealed class LeaderboardPage(LeaderboardDto board, LinkManager link) : OnlineSubPage(board.GameName)
{
    protected override void Build(VerticalStackLayout body)
    {
        body.Children.Add(Hint("Ranked by verified match wins."));
        if (board.Entries.Count == 0) body.Children.Add(Hint("Nobody yet."));
        else body.Children.Add(ListRows.Group(board.Entries.Select(EntryRow)));
    }

    private View EntryRow(LeaderboardEntryDto entry)
    {
        bool me = entry.Player.Id == Me;
        return ListRows.Row($"{entry.Rank}. {entry.Player.DisplayName}",
            $"{OnlineText.Tally(entry.Wins, entry.Losses, entry.Draws)} · {entry.WinRate:P0} won",
            trailing: me ? ListRows.Tag("You") : null, tap: me ? null : () => Open(() => new PlayerPage(entry.Player, link)));
    }
}
