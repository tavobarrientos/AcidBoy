using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The AcidBoy Online servers, from Settings and the Online page: add one by address (checked with the server before
/// it is added), pick the one in use, sign out of one, remove one.
/// </summary>
internal sealed class OnlineServersPage : ContentPage
{
    private readonly OnlineService _online = App.Online;
    private readonly VerticalStackLayout _servers = new() { Spacing = 12 };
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
            Placeholder = "acidboy.example.com or https://play.example.org", Keyboard = Keyboard.Url, ReturnType = ReturnType.Go,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, MaxLength = 200,
        };
        _address.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        _address.Completed += (_, _) => Add();
        _add = Theme.PrimaryButton("Add server", Add);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 8, 20, 32), Spacing = 10,
                Children =
                {
                    Theme.Text("Anyone can run an AcidBoy Online server: a friend's, a community's or your own. Add the ones you play on.", 13, soft: true),
                    _servers,
                    SettingsPage.Section("Add a server"),
                    _address,
                    _add,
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
        _servers.Children.Clear();
        var servers = MobileSettings.OnlineServers;
        if (servers.Count == 0) _servers.Children.Add(Theme.Text("No servers yet.", 15));
        foreach (var server in servers)
        {
            var uri = new Uri(server.Url);
            bool current = client.Server == uri;
            bool signedIn = _signedIn.Contains(server.Url) || (current && client.Account is not null);
            string state = current ? client.Account is { } account ? $"In use · signed in as {account.DisplayName}" : "In use"
                : signedIn ? "Signed in" : "";

            var card = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Theme.Text(server.Name is { Length: > 0 } name ? name : uri.Authority, 17, bold: true),
                    Theme.Text(uri.AbsoluteUri, 13, soft: true),
                },
            };
            if (state.Length > 0) card.Children.Add(Theme.Text(state, 13));
            var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            if (!current) buttons.Children.Add(Spaced(Theme.SecondaryButton("Use", async () => await UseAsync(uri))));
            if (signedIn) buttons.Children.Add(Spaced(Theme.SecondaryButton("Sign out", async () => await SignOutAsync(uri))));
            buttons.Children.Add(Spaced(Theme.SecondaryButton("Remove", async () => await RemoveAsync(server))));
            card.Children.Add(buttons);
            _servers.Children.Add(Card(card));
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

    private static Button Spaced(Button button)
    {
        button.Margin = new Thickness(0, 0, 8, 8);
        return button;
    }

    internal static Border Card(View content)
    {
        var card = new Border
        {
            Content = content, StrokeThickness = 1, Padding = new Thickness(18, 14),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
        };
        card.SetAppThemeColor(VisualElement.BackgroundColorProperty, Theme.Light.Panel, Theme.Dark.Panel);
        card.SetAppThemeColor(Border.StrokeProperty, Theme.Light.Line, Theme.Dark.Line);
        return card;
    }
}
