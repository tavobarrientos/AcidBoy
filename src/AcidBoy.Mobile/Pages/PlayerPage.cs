using AcidBoy.Mobile.Game.Link;
using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>What to do with another player: challenge, befriend, invite to the room.</summary>
internal sealed class PlayerPage(AccountDto player, LinkManager link) : OnlineSubPage(player.DisplayName)
{
    protected override void Build(VerticalStackLayout body)
    {
        var member = Client.Members.Find(m => m.AccountId == player.Id);
        var friend = Client.Friends.Find(f => f.Account.Id == player.Id);
        // Someone from a search or a leaderboard may be neither: the server says if they can't be challenged.
        PresenceStatus? presence = member?.Status ?? (friend is { Status: FriendshipStatus.Accepted } ? friend.Presence : null);

        string about = member is null ? friend is null ? "" : OnlineText.Status(friend)
            : member.Status == PresenceStatus.InMatch ? "Linked"
            : member.Game?.Title is { Length: > 0 } title ? $"Playing {title}" : "No game";
        if (about.Length > 0) body.Children.Add(Hint(about));

        string? problem = link.Host.Linked ? "Unplug the link cable to challenge a player."
            : Client.OutgoingChallenge is { } outgoing ? $"Waiting for {outgoing.To.DisplayName}'s answer."
            : presence == PresenceStatus.InMatch ? $"{player.DisplayName} is linked with someone else."
            : presence == PresenceStatus.Offline ? $"{player.DisplayName} is offline."
            : OnlineGames.Problem(link.Host.Session.Core.Family, link.Host.Session.RomSha1, member?.Game) is { } game ? $"{game}." : null;
        var challenge = Theme.PrimaryButton("Challenge to link", () =>
        {
            Client.Challenge(player);
            _ = LeaveAsync();
        });
        challenge.IsEnabled = problem is null && Client.IsOnline;
        if (!challenge.IsEnabled) challenge.Opacity = 0.4;
        body.Children.Add(challenge);
        body.Children.Add(Hint(problem ?? "Asks to link your games, for trades, battles and versus games."));

        if (friend is { Status: FriendshipStatus.Accepted } && Client.Lobby is { InviteCode: not null } && member is null)
        {
            var invite = Theme.SecondaryButton("Invite to my room", () => Client.InviteToRoom(player));
            invite.IsEnabled = friend.Presence != PresenceStatus.Offline;
            if (!invite.IsEnabled) invite.Opacity = 0.4;
            body.Children.Add(invite);
        }

        body.Children.Add(Section("Friends"));
        var rows = new List<View>();
        if (friend is null)
            rows.Add(ListRows.Row("Add friend", "Sends a friend request", trailing: new ContentView(), tap: () => Client.AddFriend(player)));
        else
        {
            if (friend is { Status: FriendshipStatus.Pending, Incoming: true })
                rows.Add(ListRows.Row("Accept friend request", trailing: new ContentView(), tap: () => Client.AddFriend(player)));
            string remove = friend.Status == FriendshipStatus.Accepted ? "Remove friend"
                : friend.Incoming ? "Decline friend request" : "Cancel friend request";
            rows.Add(ListRows.Row(remove, trailing: new ContentView(), destructive: true, tap: () => _ = RemoveAsync(friend)));
        }
        body.Children.Add(ListRows.Group(rows));
    }

    private async Task RemoveAsync(FriendDto friend)
    {
        if (friend.Status == FriendshipStatus.Accepted
            && !await DisplayAlertAsync("Remove friend?", $"{player.DisplayName} is no longer your friend, nor you theirs.", "Remove", "Cancel"))
            return;
        Client.RemoveFriend(player);
        await LeaveAsync();
    }
}
