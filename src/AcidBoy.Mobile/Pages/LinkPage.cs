using AcidBoy.Client;
using AcidBoy.Client.Link;
using AcidBoy.Mobile.Game;
using AcidBoy.Mobile.Game.Link;
using ConsoleFamily = AcidBoy.Core.ConsoleFamily;
using GamePlatform = AcidBoy.Core.GamePlatform;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The link cable, from the pause menu: a second game on this phone, Wi-Fi (host, find, or join by address) or
/// Bluetooth (host or find). The status line follows the connection; going back returns to the paused game.
/// </summary>
public sealed class LinkPage : ContentPage
{
    private readonly LinkManager _link;
    private readonly GameEntry _game;
    private readonly Label _status = Theme.Text("", 15);
    private readonly VerticalStackLayout _wifiFound = new() { Spacing = 8 };
    private readonly VerticalStackLayout _bleFound = new() { Spacing = 8 };
    private readonly Label _wifiHint = Theme.Text("", 13, soft: true);
    private readonly Label _bleHint = Theme.Text("", 13, soft: true);
    private readonly Entry _address;
    private readonly Button _disconnect;
    private readonly List<Button> _connectButtons = [];
    private readonly IDispatcherTimer _timer;
    private CancellationTokenSource? _wifiSearch, _bleSearch;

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

        if (Family != ConsoleFamily.GameBoy)
        {
            // Not yet for Game Boy Advance games: the section shows why, and the radio is never asked for.
            stack.Children.Add(Section("Bluetooth"));
            stack.Children.Add(Hint("Game Boy games only for now. Link Game Boy Advance games on this phone or over Wi-Fi."));
            var host = Theme.SecondaryButton("Host over Bluetooth", () => { });
            var find = Theme.SecondaryButton("Find a phone over Bluetooth", () => { });
            host.IsEnabled = find.IsEnabled = false; // not through Connect, which turns its buttons back on
            stack.Children.Add(host);
            stack.Children.Add(find);
        }
        else if (_link.Ble.IsSupported)
        {
            stack.Children.Add(Section("Bluetooth"));
            stack.Children.Add(Hint("Two phones close together, Android or iPhone, with no network needed."));
            stack.Children.Add(Connect(Theme.SecondaryButton("Host over Bluetooth", async () => await HostBluetoothAsync())));
            stack.Children.Add(Connect(Theme.SecondaryButton("Find a phone over Bluetooth", async () => await SearchBluetoothAsync())));
            stack.Children.Add(_bleFound);
            stack.Children.Add(_bleHint);
        }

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
        _bleSearch?.Cancel();
    }

    private void Refresh()
    {
        _link.Poll();
        _status.Text = _link.Status;
        bool linked = _link.Host.Linked;
        _disconnect.IsVisible = linked;
        foreach (var button in _connectButtons) button.IsEnabled = !linked;
        foreach (var view in _wifiFound.Children.Concat(_bleFound.Children))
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
        // The link cable joins games for the same console (an entry without a console is an older Game Boy one).
        var family = Family;
        var games = App.Library.Games.Where(g => FamilyOf(g.Platform) == family).ToList();
        if (games.Count == 0) return;
        string[] names = games.Select(g => g.Sha1 == _game.Sha1 ? $"{g.DisplayName} (this game)" : g.DisplayName).ToArray();
        string? choice = await DisplayActionSheetAsync("Second game", "Cancel", null, names);
        int index = Array.IndexOf(names, choice);
        if (index < 0) return;

        var second = games[index];
        try
        {
            // The same game keeps a second save, like the desktop's .2.sav.
            var session = App.Library.Open(second, MobileSettings.EmulatorOptions(AudioSinks.SampleRate), partner: second.Sha1 == _game.Sha1);
            _link.StartLocal(session);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException
                                       or InvalidOperationException) // not a game for the same console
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

    // ------------------------------------------------------------------ Bluetooth

    private async Task HostBluetoothAsync()
    {
        if (await _link.Ble.PrepareAsync(host: true) is { } error)
        {
            await DisplayAlertAsync("Bluetooth", error, "OK");
            return;
        }
        _link.HostBluetooth();
        Refresh();
    }

    private async Task SearchBluetoothAsync()
    {
        if (await _link.Ble.PrepareAsync(host: false) is { } error)
        {
            await DisplayAlertAsync("Bluetooth", error, "OK");
            return;
        }
        _bleSearch?.Cancel();
        var search = _bleSearch = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _bleFound.Children.Clear();
        _bleHint.Text = "Looking for phones hosting over Bluetooth...";
        var seen = new HashSet<string>();
        try
        {
            await foreach (var host in _link.Ble.ScanAsync(search.Token))
            {
                if (!seen.Add(host.Id)) continue;
                var button = Theme.SecondaryButton($"Join {host.Name}", () => JoinBluetooth(host));
                button.IsEnabled = !_link.Host.Linked;
                _bleFound.Children.Add(button);
                _bleHint.Text = "";
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException ex)
        {
            _bleHint.Text = ex.Message;
            return;
        }
        if (seen.Count == 0 && !_link.Host.Linked)
            _bleHint.Text = search.IsCancellationRequested && _bleSearch == search
                ? "No phone found. Ask the other player to host over Bluetooth, then search again." : "";
    }

    private void JoinBluetooth(BleHost host)
    {
        _bleSearch?.Cancel(); // the radio connects faster without a scan running
        _link.JoinBluetooth(host);
        Refresh();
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

    /// <summary>The running game's console: the second game must be for it too, and Bluetooth is Game Boy only.</summary>
    private ConsoleFamily Family => _link.Host.Session.Core.Family;

    private static ConsoleFamily FamilyOf(GamePlatform? platform) =>
        platform == GamePlatform.GameBoyAdvance ? ConsoleFamily.GameBoyAdvance : ConsoleFamily.GameBoy;
}
