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
        if (!force && Client.Version == _shownVersion && linked == _shownLinked && Client.State == _shownState) return;
        if (Client.State == OnlineState.Online && _shownState != OnlineState.Online && Client.Lobby is null) Client.LoadChannels();
        (_shownVersion, _shownLinked, _shownState) = (Client.Version, linked, Client.State);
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

        foreach (var provider in Client.Providers)
        {
            var p = provider;
            switch (p.Id)
            {
                case AuthProviders.Password:
                    BuildPasswordSignIn();
                    break;
                case AuthProviders.Dev:
                    _body.Children.Add(Theme.SecondaryButton("Sign in with a name (development server)", async () =>
                    {
                        string? name = await DisplayPromptAsync("Sign in", "Any name; the same name signs in to the same account.",
                            "Sign in", "Cancel", maxLength: 32);
                        if (name?.Trim() is { Length: >= 2 } trimmed) Client.SignInDev(trimmed);
                    }));
                    break;
                default:
                    _body.Children.Add(Theme.SecondaryButton($"Sign in with {p.Name}", () => Client.SignIn(p.Id, new WebAuthBrowser())));
                    break;
            }
        }
        if (Client.Providers.Count == 0)
            _body.Children.Add(Theme.SecondaryButton("Retry", Client.LoadProviders));
        _body.Children.Add(Section("Servers"));
        _body.Children.Add(Theme.SecondaryButton("Online servers", OpenServers));
    }

    private void BuildPasswordSignIn()
    {
        bool register = Client.Info?.PasswordRegistration == true;
        _body.Children.Add(Section("Username and password"));
        if (Client.Server is { } server && OnlineClient.IsInsecure(server))
            _body.Children.Add(Hint("Warning: this server doesn't use https; the password is sent unencrypted."));
        _body.Children.Add(_userName);
        _body.Children.Add(_password);
        _body.Children.Add(Theme.PrimaryButton("Sign in", () =>
        {
            if (Credentials() is not var (name, password)) return;
            Client.SignInPassword(name, password);
            _password.Text = "";
        }));
        if (!register) return;
        _body.Children.Add(_repeat);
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

    private void BuildOnline(bool linked)
    {
        if (_link.Host.Network is { } net && net.Description.StartsWith(LinkManager.OnlinePrefix, StringComparison.Ordinal))
        {
            _body.Children.Add(Hint(_link.Status));
            _body.Children.Add(Theme.SecondaryButton("Unplug link cable", () => _link.Disconnect()));
        }

        foreach (var challenge in Client.IncomingChallenges)
        {
            var c = challenge;
            string game = c.FromGame?.Title is { Length: > 0 } title ? $" ({title})" : "";
            _body.Children.Add(Theme.Text($"{c.From.DisplayName}{game} wants to link with you.", 15, bold: true));
            _body.Children.Add(Row(
                Theme.PrimaryButton("Accept", () => Accept(c)),
                Theme.SecondaryButton("Decline", () => Client.RespondToChallenge(c, accept: false))));
        }
        if (Client.OutgoingChallenge is { } outgoing)
        {
            _body.Children.Add(Hint($"Waiting for {outgoing.To.DisplayName} to answer..."));
            _body.Children.Add(Theme.SecondaryButton("Cancel challenge", Client.CancelChallenge));
        }

        if (Client.Lobby is { } lobby) BuildLobby(lobby, linked);
        else BuildChannels();

        _body.Children.Add(Section("Account"));
        _body.Children.Add(Theme.SecondaryButton("Online servers", OpenServers));
        _body.Children.Add(Theme.SecondaryButton("Sign out", async () =>
        {
            if (Client.Server is { } server
                && await DisplayAlertAsync("Sign out?", $"You'll need to sign in to {_online.ServerName} again.", "Sign out", "Cancel"))
                await _online.SignOutAsync(server);
        }));
    }

    private void Accept(ChallengeDto challenge)
    {
        if (_link.Host.Linked) _link.Disconnect(); // one cable: the online match replaces the current link
        Client.RespondToChallenge(challenge, accept: true);
    }

    private void BuildChannels()
    {
        _body.Children.Add(Section("Channels"));
        _body.Children.Add(Hint("Public lobbies: meet players and challenge them to link up."));
        foreach (var channel in Client.Channels)
        {
            var c = channel;
            string players = c.MemberCount == 1 ? "1 player" : $"{c.MemberCount} players";
            _body.Children.Add(Theme.SecondaryButton($"{c.Name} · {players}", () => Client.JoinChannel(c.Id)));
        }
        _body.Children.Add(Theme.SecondaryButton(Client.Channels.Count == 0 ? "Load channels" : "Refresh", Client.LoadChannels));

        _body.Children.Add(Section("Private room"));
        _body.Children.Add(Hint("Only players with the invite code can join."));
        _body.Children.Add(Theme.SecondaryButton("Create a room", () => Client.CreateRoom(null)));
        _body.Children.Add(_inviteCode);
        _body.Children.Add(Theme.SecondaryButton("Join with the invite code", () => JoinRoom(null)));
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
            : "Challenge a player to link your games, for trades, battles and versus games."));

        foreach (var member in Client.Members.OrderBy(m => m.AccountId == Me ? 0 : 1).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            bool me = member.AccountId == Me;
            string game = member.Status == PresenceStatus.InMatch ? "linked" : member.Game?.Title is { Length: > 0 } title ? title : "no game";
            var text = Theme.Text(me ? $"{member.DisplayName} (you) · {game}" : $"{member.DisplayName} · {game}", 15);
            text.VerticalOptions = LayoutOptions.Center;
            if (me)
            {
                _body.Children.Add(text);
                continue;
            }
            var m = member;
            var challenge = Theme.SecondaryButton("Challenge", () => Client.Challenge(new AccountDto(m.AccountId, m.DisplayName, null)));
            challenge.IsEnabled = m.Status != PresenceStatus.InMatch && Client.OutgoingChallenge is null && !linked;
            var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)] };
            row.Add(text);
            row.Add(challenge, 1);
            _body.Children.Add(row);
        }
        if (linked) _body.Children.Add(Hint("Unplug the link cable to challenge a player."));
        _body.Children.Add(Theme.SecondaryButton(lobby.InviteCode is null ? "Leave the channel" : "Leave the room", Client.LeaveLobby));
    }

    // ------------------------------------------------------------------ building blocks

    private static Label Section(string text) => SettingsPage.Section(text);

    private static Label Hint(string text) => Theme.Text(text, 13, soft: true);

    private static Grid Row(View left, View right)
    {
        var grid = new Grid { ColumnSpacing = 12, ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)] };
        grid.Add(left);
        grid.Add(right, 1);
        return grid;
    }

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
