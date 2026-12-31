using System.Globalization;
using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;
using Microsoft.Maui.Controls.PlatformConfiguration.AndroidSpecific;
using AndroidPlatform = Microsoft.Maui.Controls.PlatformConfiguration.Android;
using Entry = Microsoft.Maui.Controls.Entry;
using MauiApplication = Microsoft.Maui.Controls.Application;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The chat of the channel or room the player is in: the desktop's chat overlay as a page. New lines are added to the
/// ones shown instead of rebuilding the page, so the text box keeps its text and the keyboard stays up between
/// messages. It follows the newest line unless the player scrolled up to read older ones.
/// </summary>
internal sealed class ChatPage : ContentPage
{
    // As on the desktop, darkened for the light theme: a player keeps their color in both apps.
    private static readonly Color[] DarkNames = Colors("#78C8FF", "#FFAA6E", "#B4E678", "#F08CC8", "#FFDC6E", "#A0A0FF", "#6EE1C8", "#FF8282");
    private static readonly Color[] LightNames = Colors("#0B63A5", "#A34A00", "#4B7A00", "#A32774", "#7A5C00", "#4A43C4", "#00715A", "#B3261E");

    private readonly OnlineService _online = App.Online;
    private readonly string? _target;
    private readonly Label _players = Theme.Text("", 13, soft: true);
    private readonly Label _message = Theme.Text("", 13, soft: true);
    private readonly Label _empty = Theme.Text("No messages yet. Say hi!", 15, soft: true);
    private readonly VerticalStackLayout _lines = new() { Spacing = 6 };
    private readonly ScrollView _scroll;
    private readonly Entry _draft;
    private readonly IDispatcherTimer _timer;
    private readonly List<ChatMessageDto> _shown = []; // one per child of _lines
    private bool _follow = true, _leaving;

    public ChatPage()
    {
        _target = Client.Lobby?.Target;
        Title = Client.Lobby?.Name ?? "Chat";
        Theme.Background(this);

        _draft = new Entry
        {
            Placeholder = "Type a message", Keyboard = Keyboard.Chat, MaxLength = LobbyLimits.MaxChatLength,
            ReturnType = ReturnType.Send,
        };
        _draft.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        _draft.Completed += (_, _) => Send();

        _scroll = new ScrollView { Content = new VerticalStackLayout { Children = { _empty, _lines } } };
        _scroll.Scrolled += (_, e) => _follow = e.ScrollY >= _scroll.ContentSize.Height - _scroll.Height - 40;
        // After the new lines are laid out, or the keyboard took part of the page.
        _lines.SizeChanged += (_, _) => FollowNewest();
        _scroll.SizeChanged += (_, _) => FollowNewest();

        var grid = new Grid
        {
            Padding = new Thickness(20, 8, 20, 12), RowSpacing = 8,
            SafeAreaEdges = SafeAreaEdges.All, // the text box stays above the keyboard and the navigation bar
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto)],
        };
        grid.Add(new VerticalStackLayout { Spacing = 4, Children = { _players, _message } });
        grid.Add(_scroll, 0, 1);
        grid.Add(ListRows.InputRow(_draft, ListRows.SmallButton("Send", Send, primary: true)), 0, 2);
        Content = grid;

        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.Tick += (_, _) => Refresh();
    }

    private OnlineClient Client => _online.Client;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        SetKeyboardMode(WindowSoftInputModeAdjust.Resize); // Android's default slides the whole page up, title included
        _online.Unread.Open();
        _online.Message += OnMessage;
        ShowMessage("");
        Refresh();
        _timer.Start();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _timer.Stop();
        _online.Message -= OnMessage;
        _online.Unread.Close();
        SetKeyboardMode(WindowSoftInputModeAdjust.Pan);
    }

    private static void SetKeyboardMode(WindowSoftInputModeAdjust mode) =>
        MauiApplication.Current?.On<AndroidPlatform>().UseWindowSoftInputModeAdjust(mode);

    private void OnMessage(string message) => ShowMessage(message);

    private void ShowMessage(string text)
    {
        _message.Text = text;
        _message.IsVisible = text.Length > 0;
    }

    private void Send()
    {
        string text = (_draft.Text ?? "").Trim();
        if (text.Length == 0) return;
        if (!Client.IsOnline)
        {
            ShowMessage("Not connected to the server"); // the text stays, to send it once connected
            return;
        }
        Client.SendChat(text);
        _draft.Text = "";
        ShowMessage("");
        _follow = true;
        FollowNewest();
    }

    private async void Refresh()
    {
        if (Client.Lobby is not { } lobby || lobby.Target != _target)
        {
            if (_leaving || Navigation.NavigationStack.LastOrDefault() != this) return;
            _leaving = true;
            await Navigation.PopAsync(); // left, kicked or disconnected
            return;
        }
        string players = OnlineText.Count(Client.Members.Count, "player", "players") + " here";
        _players.Text = Client.State == OnlineState.Connecting ? "Reconnecting..."
            : lobby.InviteCode is { } code ? $"{players} · invite code {code}" : players;
        ShowNewLines();
    }

    /// <summary>Drops the lines the client let go of (it keeps the newest ones) and adds the ones that came since.</summary>
    private void ShowNewLines()
    {
        var chat = Client.Chat;
        while (_shown.Count > 0 && (chat.Count == 0 || !ReferenceEquals(_shown[0], chat[0])))
        {
            _shown.RemoveAt(0);
            _lines.Children.RemoveAt(0);
        }
        for (int i = _shown.Count; i < chat.Count; i++)
        {
            _shown.Add(chat[i]);
            _lines.Children.Add(Line(chat[i]));
        }
        _empty.IsVisible = _shown.Count == 0;
    }

    private void FollowNewest()
    {
        if (_follow && _shown.Count > 0) _ = _scroll.ScrollToAsync(0, Math.Max(0, _lines.Height - _scroll.Height), animated: false);
    }

    private Label Line(ChatMessageDto line)
    {
        string time = line.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        if (OnlineClient.IsNotice(line)) return Theme.Text($"{time}  — {line.Text}", 13, soft: true);

        bool mine = line.FromId == Client.Account?.Id;
        int color = (line.FromId.GetHashCode() & 0x7FFFFFFF) % DarkNames.Length;
        var when = new Span { Text = time + "  ", FontSize = 12 };
        when.SetAppThemeColor(Span.TextColorProperty, Theme.Light.Soft, Theme.Dark.Soft);
        var name = new Span { Text = (mine ? "You" : line.FromName) + ": ", FontFamily = Theme.FontBold, FontSize = 15 };
        name.SetAppThemeColor(Span.TextColorProperty, mine ? Theme.Light.Accent : LightNames[color], mine ? Theme.Dark.Accent : DarkNames[color]);
        var text = new Span { Text = line.Text, FontFamily = Theme.Font, FontSize = 15 };
        text.SetAppThemeColor(Span.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        return new Label { FormattedText = new FormattedString { Spans = { when, name, text } }, LineBreakMode = LineBreakMode.WordWrap };
    }

    private static Color[] Colors(params string[] hex) => hex.Select(Color.FromArgb).ToArray();
}
