using AcidBoy.Mobile.Game.Link;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>One match in full: the games, how it ended, and each round, battle or trade with whether both sides saw it.</summary>
internal sealed class MatchPage(MatchDetailDto detail, LinkManager link) : OnlineSubPage($"vs {detail.Summary.Opponent.DisplayName}")
{
    protected override void Build(VerticalStackLayout body)
    {
        var match = detail.Summary;
        string score = match.Outcome == MatchOutcome.Undecided ? "" : $" {match.Wins}-{match.Losses}";
        body.Children.Add(Theme.Text(OnlineText.Outcome(match) + score, 22, bold: true));
        body.Children.Add(ListRows.Group(
        [
            Fact("Your game", match.GameTitle.Length > 0 ? match.GameTitle : "None"),
            Fact("Their game", match.OpponentGameTitle.Length > 0 ? match.OpponentGameTitle : "None"),
            Fact("Started", OnlineText.Started(match)),
            Fact("Length", OnlineText.Duration(match)),
            Fact("Ended", OnlineText.Ending(detail, Me)),
        ]));

        body.Children.Add(Section("Results"));
        if (match.Results.Count == 0) body.Children.Add(Hint("No rounds, battles or trades recorded."));
        else
        {
            body.Children.Add(ListRows.Group(match.Results.Select(result =>
                (View)ListRows.Row(MatchResults.Describe(result, match), result.Verified ? "Verified" : "One side only"))));
            if (match.Results.Any(r => !r.Verified))
                body.Children.Add(Hint("One side only: a single emulator reported it, so it doesn't count."));
        }

        body.Children.Add(Section("Opponent"));
        body.Children.Add(ListRows.Group([ListRows.Row(match.Opponent.DisplayName,
            Client.Friends.Find(f => f.Account.Id == match.Opponent.Id) is { } friend ? OnlineText.Status(friend) : "Challenge or add as a friend",
            tap: () => Open(() => new PlayerPage(match.Opponent, link)))]));
    }
}
