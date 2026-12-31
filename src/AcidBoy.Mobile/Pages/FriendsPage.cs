using AcidBoy.Mobile.Game.Link;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>Friends and friend requests, and looking up players by name to add them.</summary>
internal sealed class FriendsPage : OnlineSubPage
{
    private readonly LinkManager _link;
    private readonly Entry _name;
    private (string Name, IReadOnlyList<AccountDto> Players)? _found;

    public FriendsPage(LinkManager link) : base("Friends")
    {
        _link = link;
        _name = new Entry
        {
            Placeholder = "Find a player by name", Keyboard = Keyboard.Plain, MaxLength = 32, ReturnType = ReturnType.Search,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
        };
        _name.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        _name.Completed += (_, _) => Find();
        Header.Children.Add(ListRows.InputRow(_name, ListRows.SmallButton("Find", Find)));
    }

    protected override void Load() => Client.LoadFriends();

    private void Find()
    {
        string name = (_name.Text ?? "").Trim();
        if (name.Length < 2)
        {
            ShowMessage("Type at least 2 letters of their name.");
            return;
        }
        ShowMessage("");
        Client.SearchPlayers(name, players =>
        {
            if (!IsShown) return;
            _found = (name, players);
            Rebuild();
        });
    }

    protected override void Build(VerticalStackLayout body)
    {
        if (_found is var (name, players))
        {
            body.Children.Add(Section($"Players named \"{name}\""));
            if (players.Count == 0) body.Children.Add(Hint("Nobody found."));
            else body.Children.Add(ListRows.Group(players.Select(FoundRow)));
        }

        body.Children.Add(Section("Friends"));
        if (Client.Friends.Count == 0)
        {
            body.Children.Add(Hint(Empty("No friends yet: find a player above, or tap one you meet in a channel.")));
            return;
        }
        body.Children.Add(ListRows.Group(OnlineText.InOrder(Client.Friends).Select(FriendRow)));
    }

    private View FoundRow(AccountDto player)
    {
        if (Client.Friends.Find(f => f.Account.Id == player.Id) is { } friend)
            return ListRows.Row(player.DisplayName, OnlineText.Status(friend), tap: () => OpenPlayer(player));
        return ListRows.Row(player.DisplayName, trailing: ListRows.SmallButton("Add", () => Client.AddFriend(player), primary: true));
    }

    private View FriendRow(FriendDto friend)
    {
        var player = friend.Account;
        bool asks = friend is { Status: FriendshipStatus.Pending, Incoming: true };
        return ListRows.Row(player.DisplayName, OnlineText.Status(friend),
            trailing: asks ? ListRows.SmallButton("Accept", () => Client.AddFriend(player), primary: true) : null,
            tap: () => OpenPlayer(player), dot: friend.Status == FriendshipStatus.Accepted && friend.Presence != PresenceStatus.Offline);
    }

    private void OpenPlayer(AccountDto player) => Open(() => new PlayerPage(player, _link));
}
