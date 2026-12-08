using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The AcidBoy Online servers, from Settings and the Online page: one row per server (the one in use marked), whose
/// actions (use, sign out, remove) open from a tap; below, an address box to add one (checked with the server first).
/// </summary>
internal sealed class OnlineServersPage : ContentPage
{
    private readonly OnlineService _online = App.Online;
    private readonly ContentView _servers = new();
    private readonly Entry _address;
    private readonly Label _addStatus = Theme.Text("", 13, soft: true);
    private readonly Button _add;
    private readonly IDispatcherTimer _timer;
    private readonly HashSet<string> _signedIn = new(StringComparer.OrdinalIgnoreCase);
    private int _shownVersion = -1;
    private bool _checking;

    public OnlineServersPage()
    {
        Title = "Online servers";
        Theme.Background(this);

        _address = new Entry
        {
            Placeholder = "acidboy.example.com", Keyboard = Keyboard.Url, ReturnType = ReturnType.Go,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, MaxLength = 200,
        };
        _address.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        _address.Completed += (_, _) => Add();
        _add = ListRows.SmallButton("Add", Add, primary: true);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 8, 20, 32), Spacing = 10,
                Children =
                {
                    Theme.Text("Anyone can run an AcidBoy Online server: a friend's, a community's or your own. Add the ones you play on; "
                        + "each keeps its own sign-in.", 13, soft: true),
                    _servers,
                    SettingsPage.Section("Add a server"),
                    ListRows.InputRow(_address, _add),
                    _addStatus,
                },
            },
        };

        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) =>
        {
            if (_online.Client.Version != _shownVersion) Rebuild();
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _timer.Start();
        await LoadSignInsAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _timer.Stop();
    }

    private async Task LoadSignInsAsync()
    {
        _signedIn.Clear();
        foreach (var server in MobileSettings.OnlineServers)
            if (await OnlineService.IsSignedInAsync(new Uri(server.Url)))
                _signedIn.Add(server.Url);
        Rebuild();
    }

    private void Rebuild()
    {
        var client = _online.Client;
        _shownVersion = client.Version;
        var servers = MobileSettings.OnlineServers;
        if (servers.Count == 0)
        {
            _servers.Content = Theme.Text("No servers yet. Add one below.", 15);
            return;
        }
        _servers.Content = ListRows.Group(servers.Select(server =>
        {
            var uri = new Uri(server.Url);
            bool current = client.Server == uri;
            string signIn = current && client.Account is { } account ? $"Signed in as {account.DisplayName}"
                : _signedIn.Contains(server.Url) || (current && client.State is OnlineState.SigningIn or OnlineState.Connecting) ? "Signed in"
                : "Not signed in";
            return (View)ListRows.Row(DisplayName(server), $"{uri.Authority} · {signIn}", current ? ListRows.Tag("In use") : null,
                async () => await ChooseAsync(server), dot: current);
        }));
    }

    private static string DisplayName(SavedOnlineServer server) => server.Name is { Length: > 0 } name ? name : new Uri(server.Url).Authority;

    /// <summary>The actions for one server, in a sheet: the ones that apply, and Remove.</summary>
    private async Task ChooseAsync(SavedOnlineServer server)
    {
        var uri = new Uri(server.Url);
        bool current = _online.Client.Server == uri;
        bool signedIn = _signedIn.Contains(server.Url) || (current && _online.Client.Account is not null);
        var actions = new List<string>();
        if (!current) actions.Add("Use this server");
        if (signedIn) actions.Add("Sign out");
        string? choice = await DisplayActionSheetAsync($"{DisplayName(server)} · {uri.Authority}", "Cancel", "Remove", actions.ToArray());
        switch (choice)
        {
            case "Use this server": await UseAsync(uri); break;
            case "Sign out": await SignOutAsync(uri); break;
            case "Remove": await RemoveAsync(server); break;
        }
    }

    private async Task UseAsync(Uri server)
    {
        await _online.SwitchToAsync(server);
        Rebuild();
    }

    private async Task SignOutAsync(Uri server)
    {
        await _online.SignOutAsync(server);
        _signedIn.Remove(server.AbsoluteUri);
        Rebuild();
    }

    private async Task RemoveAsync(SavedOnlineServer server)
    {
        string name = server.Name ?? new Uri(server.Url).Authority;
        if (!await DisplayAlertAsync($"Remove {name}?", "The server and your sign-in on it are removed from this phone.", "Remove", "Cancel"))
            return;
        await _online.RemoveServerAsync(new Uri(server.Url));
        _signedIn.Remove(server.Url);
        Rebuild();
    }

    /// <summary>Checks that a compatible AcidBoy server answers at the address, then adds it and switches to it.</summary>
    private void Add()
    {
        if (_checking) return;
        if (OnlineClient.ParseServerUrl(_address.Text) is not { } uri)
        {
            _addStatus.Text = "Enter a server address.";
            return;
        }
        _checking = true;
        _add.IsEnabled = false;
        _addStatus.Text = $"Checking {uri.Authority}...";
        _online.Client.Probe(uri, (info, error) =>
        {
            _checking = false;
            _add.IsEnabled = true;
            if (info is null)
            {
                _addStatus.Text = error ?? "Not an AcidBoy server.";
                return;
            }
            _online.AddServer(uri, info.Name);
            _address.Text = "";
            _addStatus.Text = $"Added {info.Name}." + (info.Motd is { Length: > 0 } motd ? $" {motd}" : "");
            Rebuild();
        });
    }
}
