using AcidBoy.Mobile.Game.Link;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>The player's past online matches, newest first; each opens in full.</summary>
internal sealed class MatchHistoryPage(LinkManager link) : OnlineSubPage("Match history")
{
    protected override void Load() => Client.LoadHistory();

    protected override void Build(VerticalStackLayout body)
    {
        if (Client.History.Count == 0)
        {
            body.Children.Add(Hint(Empty("No matches yet: challenge a player to link.")));
            return;
        }
        body.Children.Add(ListRows.Group(Client.History.Select(MatchRow)));
    }

    private View MatchRow(MatchSummaryDto match)
    {
        string result = OnlineText.Outcome(match) + (OnlineText.Score(match) is { Length: > 0 } score ? $" {score}" : "");
        return ListRows.Row($"{match.Opponent.DisplayName} · {OnlineText.GameName(match)}", $"{result} · {OnlineText.Started(match)}",
            tap: () => Client.LoadMatch(match.MatchId, detail =>
            {
                if (IsShown) Open(() => new MatchPage(detail, link));
            }));
    }
}
