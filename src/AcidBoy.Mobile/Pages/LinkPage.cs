using AcidBoy.Client;
using AcidBoy.Mobile.Game;
using AcidBoy.Mobile.Game.Link;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The link cable, from the pause menu: a second game on this phone. The status line follows the connection; going
/// back returns to the paused game.
/// </summary>
public sealed class LinkPage : ContentPage
{
    private readonly LinkManager _link;
    private readonly GameEntry _game;
    private readonly Label _status = Theme.Text("", 15);
    private readonly Button _disconnect;
    private readonly List<Button> _connectButtons = [];
    private readonly IDispatcherTimer _timer;

    public LinkPage(LinkManager link, GameEntry game)
    {
        _link = link;
        _game = game;
        Title = "Link cable";
        Theme.Background(this);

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
            },
        };

        Content = new ScrollView { Content = stack };

        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(500);
        _timer.Tick += (_, _) => Refresh();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Refresh();
        _timer.Start();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _timer.Stop();
    }

    private void Refresh()
    {
        _status.Text = _link.Status;
        bool linked = _link.Host.Linked;
        _disconnect.IsVisible = linked;
        foreach (var button in _connectButtons) button.IsEnabled = !linked;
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
