using AcidBoy.Client.Link;
using AcidBoy.Mobile.Game.Link;
using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// AcidBoy Online, from the pause menu: sign in to the server in use, then meet players in a channel or a private
/// room and challenge one to link. When both agree, the play page plugs the cable into the server's relay and comes
/// back to the game. The page follows the client (<see cref="OnlineClient.Version"/>) and rebuilds when it changes.
/// </summary>
internal sealed class OnlinePage : ContentPage
{
    private readonly OnlineService _online = App.Online;
    private readonly LinkManager _link;
    private readonly Label _status = Theme.Text("", 15);
    private readonly Label _message = Theme.Text("", 13, soft: true);
    private readonly VerticalStackLayout _body = new() { Spacing = 10 };
    private readonly Entry _userName, _password, _repeat, _inviteCode;
    private readonly IDispatcherTimer _timer;
    private int _shownVersion = -1;
    private bool _shownLinked;
    private string? _shownLinkStatus;
    private OnlineState _shownState = (OnlineState)(-1);

    public OnlinePage(LinkManager link)
    {
        _link = link;
        Title = "Online";
        Theme.Background(this);

        // Kept across rebuilds, so what the player typed survives the page following the client.
        _userName = MakeEntry("Username", Keyboard.Plain, 24);
        _password = MakeEntry("Password", Keyboard.Plain, 128, password: true);
        _repeat = MakeEntry("Repeat the password (new accounts)", Keyboard.Plain, 128, password: true);
        _inviteCode = MakeEntry("Invite code", Keyboard.Plain, LobbyLimits.InviteCodeLength);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 8, 20, 32), Spacing = 10,
                Children = { _status, _message, _body },
            },
        };

        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) => Refresh();
    }

    private OnlineClient Client => _online.Client;
    private Guid? Me => Client.Account?.Id;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _online.Message += OnMessage;
        _message.Text = "";
        if (Client.Server is not null && Client.State is OnlineState.SignedOut or OnlineState.Offline && Client.Providers.Count == 0)
            Client.LoadProviders();
        if (Client.IsOnline && Client.Lobby is null) Client.LoadChannels();
        Refresh(force: true);
        _timer.Start();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _online.Message -= OnMessage;
        _timer.Stop();
    }

    private void OnMessage(string message) => _message.Text = message;

    private void Refresh(bool force = false)
    {
        _status.Text = StatusText();
        _message.IsVisible = _message.Text is { Length: > 0 } message && !_status.Text.Contains(message, StringComparison.Ordinal);
        bool linked = _link.Host.Linked;
        string? linkStatus = OnlineLink is null ? null : _link.Status; // the Linked row follows the mode and start progress
        if (!force && Client.Version == _shownVersion && linked == _shownLinked && Client.State == _shownState && linkStatus == _shownLinkStatus)
            return;
        if (Client.State == OnlineState.Online && _shownState != OnlineState.Online && Client.Lobby is null) Client.LoadChannels();
        (_shownVersion, _shownLinked, _shownState, _shownLinkStatus) = (Client.Version, linked, Client.State, linkStatus);
        _body.Children.Clear();
        if (Client.Server is null) BuildNoServer();
        else if (Client.State is OnlineState.SigningIn or OnlineState.Connecting)
            _body.Children.Add(Theme.SecondaryButton("Cancel", Client.CancelSignIn));
        else if (Client.State is OnlineState.SignedOut or OnlineState.Offline) BuildSignIn();
        else BuildOnline(linked);
    }

    private string StatusText() => Client.Server is null ? "Add a server to play online." : Client.State switch
    {
        OnlineState.SignedOut => Client.LastError ?? $"Not signed in ({_online.ServerName}).",
        OnlineState.SigningIn => "Signing in...",
        OnlineState.Connecting => $"Connecting to {_online.ServerName}...",
        OnlineState.Online => $"Online as {Client.Account?.DisplayName} ({_online.ServerName}).",
        OnlineState.Offline => Client.LastError ?? "Offline.",
        _ => "",
    };

    // ------------------------------------------------------------------ servers and sign-in

    private void BuildNoServer()
    {
        _body.Children.Add(Hint("Play with people anywhere through an AcidBoy Online server: a friend's, a community's or your own."));
        _body.Children.Add(Theme.PrimaryButton("Add a server", OpenServers));
    }

    private void BuildSignIn()
    {
        if (Client.Info?.Motd is { Length: > 0 } motd) _body.Children.Add(Hint(motd));
        if (Client.State == OnlineState.Offline)
            _body.Children.Add(Theme.PrimaryButton("Reconnect", Client.Reconnect));

        // Browser and development sign-ins as rows; the password form, when the server has one, below them.
        var rows = new List<View>();
        foreach (var provider in Client.Providers)
        {
            var p = provider;
            if (p.Id == AuthProviders.Dev)
                rows.Add(ListRows.Row("Sign in with a name", "Development servers only", tap: async () =>
                {
                    string? name = await DisplayPromptAsync("Sign in", "Any name; the same name signs in to the same account.",
                        "Sign in", "Cancel", maxLength: 32);
                    if (name?.Trim() is { Length: >= 2 } trimmed) Client.SignInDev(trimmed);
                }));
            else if (p.Id != AuthProviders.Password)
                rows.Add(ListRows.Row($"Sign in with {p.Name}", "Opens your browser", tap: () => Client.SignIn(p.Id, new WebAuthBrowser())));
        }
        if (Client.Providers.Count == 0)
            rows.Add(ListRows.Row("Retry", "Ask the server for its sign-in choices again", tap: Client.LoadProviders));
        if (rows.Count > 0)
        {
            _body.Children.Add(Section("Sign in"));
            _body.Children.Add(ListRows.Group(rows));
        }
        if (Client.Providers.Any(p => p.Id == AuthProviders.Password)) BuildPasswordSignIn();
        BuildServerRows(signOut: false);
    }

    private void BuildPasswordSignIn()
    {
        bool register = Client.Info?.PasswordRegistration == true;
        _body.Children.Add(Section("Username and password"));
        if (Client.Server is { } server && OnlineClient.IsInsecure(server))
            _body.Children.Add(Hint("Warning: this server doesn't use https; the password is sent unencrypted."));
        _body.Children.Add(ListRows.Group(register ? [Padded(_userName), Padded(_password), Padded(_repeat)] : [Padded(_userName), Padded(_password)]));
        _body.Children.Add(Theme.PrimaryButton("Sign in", () =>
        {
            if (Credentials() is not var (name, password)) return;
            Client.SignInPassword(name, password);
            _password.Text = "";
        }));
        if (!register) return;
        _body.Children.Add(Theme.SecondaryButton("Create an account", () =>
        {
            if (Credentials() is not var (name, password)) return;
            if (password.Length < 8) _message.Text = "The password needs at least 8 characters.";
            else if (password != _repeat.Text) _message.Text = "The passwords don't match.";
            else
            {
                Client.Register(name, password);
                _password.Text = _repeat.Text = "";
            }
        }));
    }

    private (string Name, string Password)? Credentials()
    {
        string name = _userName.Text?.Trim() ?? "", password = _password.Text ?? "";
        if (name.Length < 3) _message.Text = "The username has at least 3 characters.";
        else if (password.Length == 0) _message.Text = "Enter the password.";
        else return (name, password);
        return null;
    }

    private async void OpenServers()
    {
        if (Navigation.NavigationStack.LastOrDefault() is OnlineServersPage) return; // a double tap
        await Navigation.PushAsync(new OnlineServersPage());
    }

    // ------------------------------------------------------------------ online

    /// <summary>The cable's AcidBoy Online link, or null.</summary>
    private NetworkLink? OnlineLink =>
        _link.Host.Network is { } net && net.Description.StartsWith(LinkManager.OnlinePrefix, StringComparison.Ordinal) ? net : null;

    private void BuildOnline(bool linked)
    {
        if (OnlineLink is not null)
            _body.Children.Add(ListRows.Group([ListRows.Row("Linked", _link.Status, ListRows.SmallButton("Unplug", () => _link.Disconnect()))]));

        if (Client.IncomingChallenges.Count > 0 || Client.OutgoingChallenge is not null)
        {
            var rows = new List<View>();
            foreach (var challenge in Client.IncomingChallenges)
            {
                var c = challenge;
                var buttons = new HorizontalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        ListRows.SmallButton("Decline", () => Client.RespondToChallenge(c, accept: false)),
                        ListRows.SmallButton("Accept", () => Accept(c), primary: true),
                    },
                };
                rows.Add(ListRows.Row(c.From.DisplayName, $"Wants to link{(c.FromGame?.Title is { Length: > 0 } title ? $" · {title}" : "")}", buttons));
            }
            if (Client.OutgoingChallenge is { } outgoing)
                rows.Add(ListRows.Row(outgoing.To.DisplayName, "Waiting for an answer...", ListRows.SmallButton("Cancel", Client.CancelChallenge)));
            _body.Children.Add(Section("Challenges"));
            _body.Children.Add(ListRows.Group(rows));
        }

        if (Client.Lobby is { } lobby) BuildLobby(lobby, linked);
        else BuildChannels();

        _body.Children.Add(Section("You"));
        _body.Children.Add(ListRows.Group(
        [
            ListRows.Row("Friends", OnlineText.FriendsSummary(Client.Friends), tap: () => Open(() => new FriendsPage(_link)),
                dot: Client.Friends.Any(f => f is { Status: FriendshipStatus.Pending, Incoming: true })),
            ListRows.Row("Match history", "Who you linked with and how it went", tap: () => Open(() => new MatchHistoryPage(_link))),
            ListRows.Row("Leaderboards", "Your records and each game's best players", tap: () => Open(() => new LeaderboardsPage(_link))),
        ]));
        BuildServerRows(signOut: true);
    }

    /// <summary>The server list and, when signed in, signing out.</summary>
    private void BuildServerRows(bool signOut)
    {
        var rows = new List<View> { ListRows.Row("Online servers", _online.ServerName, tap: OpenServers) };
        if (signOut)
            rows.Add(ListRows.Row("Sign out", Client.Account?.DisplayName, trailing: new ContentView(), destructive: true, tap: async () =>
            {
                if (Client.Server is { } server
                    && await DisplayAlertAsync("Sign out?", $"You'll need to sign in to {_online.ServerName} again.", "Sign out", "Cancel"))
                    await _online.SignOutAsync(server);
            }));
        _body.Children.Add(Section("Account"));
        _body.Children.Add(ListRows.Group(rows));
    }

    private void Accept(ChallengeDto challenge)
    {
        if (_link.Host.Linked) _link.Disconnect(); // one cable: the online match replaces the current link
        Client.RespondToChallenge(challenge, accept: true);
    }

    private void BuildChannels()
    {
        _body.Children.Add(SectionWith("Channels", ListRows.SmallButton("Refresh", Client.LoadChannels)));
        _body.Children.Add(Hint("Public lobbies: meet players and challenge them to link up."));
        _body.Children.Add(Client.Channels.Count == 0
            ? Hint("Loading...")
            : ListRows.Group(Client.Channels.Select(channel =>
            {
                var c = channel;
                string players = c.MemberCount == 1 ? "1 player" : $"{c.MemberCount} players";
                return (View)ListRows.Row(c.Name, c.Description is { Length: > 0 } about ? $"{players} · {about}" : players,
                    tap: () => Client.JoinChannel(c.Id));
            })));

        _body.Children.Add(Section("Private room"));
        _body.Children.Add(Hint("Only players with the invite code can join."));
        _body.Children.Add(ListRows.Group([ListRows.Row("Create a room", "You get an invite code to share", tap: () => Client.CreateRoom(null))]));
        _body.Children.Add(ListRows.InputRow(_inviteCode, ListRows.SmallButton("Join", () => JoinRoom(null))));
    }

    /// <summary>Joins the room a friend invited this player to.</summary>
    public void Join(RoomInviteDto invite)
    {
        _inviteCode.Text = invite.InviteCode;
        JoinRoom(null);
    }

    /// <summary>Joins the room with the typed code, asking for its password if it has one.</summary>
    private void JoinRoom(string? password)
    {
        string code = (_inviteCode.Text ?? "").Trim().ToUpperInvariant();
        if (code.Length != LobbyLimits.InviteCodeLength)
        {
            _message.Text = $"Invite codes have {LobbyLimits.InviteCodeLength} characters.";
            return;
        }
        Client.JoinRoom(code, password, failed: async error =>
        {
            if (!error.Contains("password", StringComparison.OrdinalIgnoreCase))
            {
                _message.Text = error;
                return;
            }
            string? typed = await DisplayPromptAsync("Join room", password is null ? "This room has a password." : error, "Join", "Cancel", maxLength: 32);
            if (!string.IsNullOrEmpty(typed)) JoinRoom(typed);
        });
    }

    private void BuildLobby(LobbyDto lobby, bool linked)
    {
        _body.Children.Add(Section(lobby.Name));
        _body.Children.Add(Hint(lobby.InviteCode is { } code
            ? $"Invite code: {code}{(lobby.HasPassword ? " (password protected)" : "")}. Share it with the players you want here."
            : linked ? "Unplug the link cable to challenge a player."
            : "Challenge a player to link your games, for trades, battles and versus games."));

        int unread = _online.Unread.In(lobby);
        _body.Children.Add(ListRows.Group([ListRows.Row("Chat",
            unread > 0 ? $"{unread} new" : OnlineText.Count(Client.Chat.Count(c => !OnlineClient.IsNotice(c)), "message", "messages"),
            tap: () => Open(() => new ChatPage()), dot: unread > 0)]));

        var rows = new List<View>();
        bool otherGames = false;
        foreach (var member in Client.Members.OrderBy(m => m.AccountId == Me ? 0 : 1).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            bool me = member.AccountId == Me;
            string game = member.Status == PresenceStatus.InMatch ? "Linked" : member.Game?.Title is { Length: > 0 } title ? title : "No game";
            if (me)
            {
                rows.Add(ListRows.Row(member.DisplayName, game, ListRows.Tag("You")));
                continue;
            }
            var m = member;
            var challenge = ListRows.SmallButton("Challenge", () => Client.Challenge(new AccountDto(m.AccountId, m.DisplayName, null)), primary: true);
            // A GBA game links online only with the same game (the link is mirrored): the others can't be challenged.
            bool sameGameRule = OnlineGames.Problem(_link.Host.Session.Core.Family, _link.Host.Session.RomSha1, m.Game) is not null;
            otherGames |= sameGameRule;
            challenge.IsEnabled = m.Status != PresenceStatus.InMatch && Client.OutgoingChallenge is null && !linked && !sameGameRule;
            if (!challenge.IsEnabled) challenge.Opacity = 0.4;
            rows.Add(ListRows.Row(member.DisplayName, game, challenge,
                tap: () => Open(() => new PlayerPage(new AccountDto(m.AccountId, m.DisplayName, null), _link))));
        }
        rows.Add(ListRows.Row(lobby.InviteCode is null ? "Leave the channel" : "Leave the room", trailing: new ContentView(),
            destructive: true, tap: Client.LeaveLobby));
        _body.Children.Add(ListRows.Group(rows));
        if (otherGames) _body.Children.Add(Hint($"{OnlineGames.SameGame}: players with another game can't be challenged."));
    }

    /// <summary>Opens a page over this one, unless a double tap already did.</summary>
    private async void Open(Func<Page> page)
    {
        if (Navigation.NavigationStack.LastOrDefault() == this) await Navigation.PushAsync(page());
    }

    // ------------------------------------------------------------------ building blocks

    private static Label Section(string text) => SettingsPage.Section(text);

    private static Label Hint(string text) => Theme.Text(text, 13, soft: true);

    /// <summary>A section heading with a small action on the right.</summary>
    private static Grid SectionWith(string text, View action)
    {
        var label = Section(text);
        var grid = new Grid
        {
            Margin = label.Margin, ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        label.Margin = 0;
        label.VerticalOptions = action.VerticalOptions = LayoutOptions.Center;
        grid.Add(label);
        grid.Add(action, 1);
        return grid;
    }

    /// <summary>A text box inside a row group.</summary>
    private static ContentView Padded(Entry entry) => new() { Content = ListRows.Detach(entry), Padding = new Thickness(12, 2) };

    private static Entry MakeEntry(string placeholder, Keyboard keyboard, int maxLength, bool password = false)
    {
        var entry = new Entry
        {
            Placeholder = placeholder, Keyboard = keyboard, MaxLength = maxLength, IsPassword = password,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
        };
        entry.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        return entry;
    }
}
