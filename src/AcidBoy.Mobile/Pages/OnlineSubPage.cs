using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// A page under <see cref="OnlinePage"/> that follows the client (<see cref="OnlineClient.Version"/>): it rebuilds
/// its rows when something changes, shows the client's messages, and goes back when the player is no longer signed in.
/// Views a player types in go in <see cref="Header"/>, which isn't rebuilt, so they keep the text and the keyboard.
/// </summary>
internal abstract class OnlineSubPage : ContentPage
{
    private readonly OnlineService _online = App.Online;
    private readonly Label _message = Theme.Text("", 13, soft: true);
    private readonly VerticalStackLayout _body = new() { Spacing = 10 };
    private readonly IDispatcherTimer _timer;
    private int _shownVersion = -1;
    private bool _loading, _leaving;

    protected OnlineSubPage(string title)
    {
        Title = title;
        Theme.Background(this);
        _message.IsVisible = false;
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 8, 20, 32), Spacing = 10,
                Children = { _message, Header, _body },
            },
        };
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) => Follow();
    }

    protected OnlineClient Client => _online.Client;
    protected Guid? Me => Client.Account?.Id;

    /// <summary>Above the rows, kept across rebuilds.</summary>
    protected VerticalStackLayout Header { get; } = new() { Spacing = 10 };

    /// <summary>On screen: an answer that comes after the player went back is dropped.</summary>
    protected bool IsShown { get; private set; }

    /// <summary>What to say while a list is empty: it may still be on its way.</summary>
    protected string Empty(string text) => _loading ? "Loading..." : text;

    /// <summary>Asks the server for what the page shows, each time it appears.</summary>
    protected virtual void Load() { }

    /// <summary>The page has nothing to show any more. Losing the connection for a moment isn't a reason to leave.</summary>
    protected virtual bool ShouldLeave => Client.State is OnlineState.SignedOut or OnlineState.SigningIn or OnlineState.Offline;

    /// <summary>Adds the page's rows to an emptied <paramref name="body"/>.</summary>
    protected abstract void Build(VerticalStackLayout body);

    protected override void OnAppearing()
    {
        base.OnAppearing();
        IsShown = true;
        _online.Message += OnMessage;
        _loading = true;
        Load();
        Rebuild();
        _timer.Start();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        IsShown = false;
        _online.Message -= OnMessage;
        _timer.Stop();
    }

    protected void ShowMessage(string text)
    {
        _message.Text = text;
        _message.IsVisible = text.Length > 0;
    }

    private void OnMessage(string message)
    {
        ShowMessage(message);
        if (!_loading) return;
        _loading = false; // perhaps why the list didn't come
        Rebuild();
    }

    private void Follow()
    {
        if (ShouldLeave) _ = LeaveAsync();
        else if (Client.Version != _shownVersion)
        {
            _loading = false;
            Rebuild();
        }
    }

    protected void Rebuild()
    {
        _shownVersion = Client.Version;
        _body.Children.Clear();
        Build(_body);
    }

    /// <summary>Goes back, once, if this page is the one showing.</summary>
    protected async Task LeaveAsync()
    {
        if (_leaving || Navigation.NavigationStack.LastOrDefault() != this) return;
        _leaving = true;
        await Navigation.PopAsync();
    }

    /// <summary>Opens a page over this one; nothing if one was opened already (a double tap) or this one was left.</summary>
    protected async void Open(Func<Page> page)
    {
        if (!_leaving && Navigation.NavigationStack.LastOrDefault() == this) await Navigation.PushAsync(page());
    }

    protected static Label Section(string text) => SettingsPage.Section(text);

    protected static Label Hint(string text) => Theme.Text(text, 13, soft: true);

    /// <summary>A label and its value: nothing to tap.</summary>
    protected static Grid Fact(string label, string value) => ListRows.Row(label, value);
}
