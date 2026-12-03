using AcidBoy.Client;
using AcidBoy.Client.Link;
using AcidBoy.Mobile.Game;
using AcidBoy.Mobile.Game.Link;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The link cable, from the pause menu: a second game on this phone, or Wi-Fi (host, find, or join by address). The status line follows the connection; going back returns to the paused game.
/// </summary>
public sealed class LinkPage : ContentPage
{
    private readonly LinkManager _link;
    private readonly GameEntry _game;
    private readonly Label _status = Theme.Text("", 15);
    private readonly VerticalStackLayout _wifiFound = new() { Spacing = 8 };
    private readonly Label _wifiHint = Theme.Text("", 13, soft: true);
    private readonly Entry _address;
    private readonly Button _disconnect;
    private readonly List<Button> _connectButtons = [];
    private readonly IDispatcherTimer _timer;
    private CancellationTokenSource? _wifiSearch;

    public LinkPage(LinkManager link, GameEntry game)
    {
        _link = link;
        _game = game;
        Title = "Link cable";
        Theme.Background(this);

        _address = new Entry
        {
            Text = MobileSettings.LinkAddress, Placeholder = "192.168.1.5 or name:port", Keyboard = Keyboard.Url,
            ReturnType = ReturnType.Go, HorizontalOptions = LayoutOptions.Fill,
        };
        _address.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        _address.Completed += (_, _) => JoinAddress();

        _disconnect = Theme.SecondaryButton("Disconnect", Disconnect);

        var stack = new VerticalStackLayout
        {
            Padding = new Thickness(20, 8, 20, 32), Spacing = 10,
            Children =
            {
                _status,
                _disconnect,

                Section("On this phone"),
                Hint("Two games side by side, one player each (turn the phone round: the top half faces the other player). "
                     + "The same game uses a second save."),
                Connect(Theme.PrimaryButton("Two games on this phone", async () => await PickSecondGameAsync())),

                Section("Wi-Fi"),
                Hint("Both players on the same network: a phone or a computer running AcidBoy."),
                Connect(Theme.SecondaryButton("Host over Wi-Fi", HostWifi)),
                _wifiFound,
                _wifiHint,
                Connect(Theme.SecondaryButton("Search again", async () => await SearchWifiAsync())),
                Theme.Text("Join by address", 15, bold: true),
                _address,
                Connect(Theme.SecondaryButton("Join", JoinAddress)),
            },
        };

        Content = new ScrollView { Content = stack };

        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(500);
        _timer.Tick += (_, _) => Refresh();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        Refresh();
        _timer.Start();
        if (!_link.Host.Linked) await SearchWifiAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _timer.Stop();
        _wifiSearch?.Cancel();
    }

    private void Refresh()
    {
        _link.Poll();
        _status.Text = _link.Status;
        bool linked = _link.Host.Linked;
        _disconnect.IsVisible = linked;
        foreach (var button in _connectButtons) button.IsEnabled = !linked;
        foreach (var view in _wifiFound.Children)
            if (view is Button button) button.IsEnabled = !linked;
    }

    private Button Connect(Button button)
    {
        _connectButtons.Add(button);
        return button;
    }

    // ------------------------------------------------------------------ on this phone

    private async Task PickSecondGameAsync()
    {
        var games = App.Library.Games;
        if (games.Count == 0) return;
        string[] names = games.Select(g => g.Sha1 == _game.Sha1 ? $"{g.DisplayName} (this game)" : g.DisplayName).ToArray();
        string? choice = await DisplayActionSheetAsync("Second game", "Cancel", null, names);
        int index = Array.IndexOf(names, choice);
        if (index < 0) return;

        var second = games[index];
        try
        {
            // The same game keeps a second save, like the desktop's .2.sav.
            var session = App.Library.Open(second, MobileSettings.GameBoyOptions(AudioSinks.SampleRate), partner: second.Sha1 == _game.Sha1);
            _link.StartLocal(session);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            await DisplayAlertAsync("Could not load the second game", ex.Message, "OK");
            return;
        }
        await Navigation.PopAsync(); // back to the game, with both screens
    }

    // ------------------------------------------------------------------ Wi-Fi

    private async void HostWifi()
    {
        if (_link.HostWifi() is { } error) await DisplayAlertAsync("Link cable", error, "OK");
        Refresh();
    }

    private async void JoinAddress() => await JoinWifiAsync(_address.Text ?? "");

    private async Task JoinWifiAsync(string address)
    {
        if (_link.JoinWifi(address) is { } error) await DisplayAlertAsync("Link cable", error, "OK");
        Refresh();
    }

    private async Task SearchWifiAsync()
    {
        _wifiSearch?.Cancel();
        var search = _wifiSearch = new CancellationTokenSource();
        _wifiHint.Text = "Looking for players on this network...";
        IReadOnlyList<DiscoveredHost> found;
        try
        {
            found = await _link.SearchWifiAsync(search.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        _wifiFound.Children.Clear();
        foreach (var host in found)
        {
            string label = host.SameRom ? $"Join {host.Title} (same game)" : $"Join {host.Title}";
            var button = Theme.SecondaryButton($"{label} · {host.Endpoint}", async () => await JoinWifiAsync(host.Endpoint));
            button.IsEnabled = !_link.Host.Linked;
            _wifiFound.Children.Add(button);
        }
        _wifiHint.Text = found.Count > 0 ? "" : "Nobody is hosting on this network yet. "
            + (DeviceInfo.Platform == DevicePlatform.iOS ? "On iPhone, searching may not work; join by address instead." : "Ask the other player to host, then search again.");
    }

    private void Disconnect()
    {
        _link.Disconnect();
        Refresh();
    }

    private static Label Section(string text)
    {
        var label = Theme.Text(text.ToUpperInvariant(), 13, bold: true);
        label.Margin = new Thickness(0, 18, 0, 2);
        label.SetAppThemeColor(Label.TextColorProperty, Theme.Light.Accent, Theme.Dark.Accent);
        return label;
    }

    private static Label Hint(string text) => Theme.Text(text, 13, soft: true);
}
