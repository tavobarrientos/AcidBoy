using System.Globalization;
using AcidBoy.Desktop.Ui;
using AcidBoy.Online;
using Raylib_cs;

namespace AcidBoy.Desktop.Online;

/// <summary>
/// Lobby chat drawn over the running game. Closed, it shows new messages briefly in the bottom-left
/// corner plus an unread count; open (the chat key, T by default), it shows the history and an input
/// line that stays open between messages. The game keeps running while the player types, but its
/// buttons are released so typing does not press them.
/// </summary>
internal sealed class ChatOverlay
{
    private const int TextSize = 17;
    private const int LineHeight = TextSize + 5;
    private const int Padding = 10;
    private const double PeekSeconds = 8;
    private const int PeekLines = 4;

    private static readonly Color[] NameColors =
    [
        new(120, 200, 255, 255), new(255, 170, 110, 255), new(180, 230, 120, 255), new(240, 140, 200, 255),
        new(255, 220, 110, 255), new(160, 160, 255, 255), new(110, 225, 200, 255), new(255, 130, 130, 255),
    ];

    private readonly OnlineClient _client;
    private readonly Func<string> _keyName;
    private readonly List<(ChatMessageDto Line, double Until)> _peek = [];
    private string _draft = "";
    private readonly OnScreenKeyboard _keyboard = new();
    private bool _showKeyboard; // the last input came from a controller
    private string _padHelp = "";
    private int _scroll; // rendered lines scrolled up from the newest

    public ChatOverlay(OnlineClient client, Func<string> keyName)
    {
        _client = client;
        _keyName = keyName;
        client.ChatArrived += OnArrived;
    }

    public bool IsOpen { get; private set; }

    /// <summary>Messages from other players since the chat was last open.</summary>
    public int Unread { get; private set; }

    /// <summary>Chat needs a channel or room to talk in.</summary>
    public bool CanOpen => _client.IsOnline && _client.Lobby is not null;

    public void Open()
    {
        if (!CanOpen) return;
        IsOpen = true;
        Unread = 0;
        _peek.Clear();
        _scroll = 0;
    }

    public void Close() => IsOpen = false;

    private void OnArrived(ChatMessageDto line)
    {
        if (IsOpen)
        {
            if (_scroll > 0) _scroll += 1; // keep the view still while reading older lines
            return;
        }
        bool mine = line.FromId == _client.Account?.Id;
        if (!mine && !OnlineClient.IsNotice(line)) Unread++;
        if (!mine) _peek.Add((line, Raylib.GetTime() + PeekSeconds));
        if (_peek.Count > PeekLines) _peek.RemoveAt(0);
    }

    public void Update(UiInput input)
    {
        if (!CanOpen)
        {
            Close();
            return;
        }
        if (input.Back)
        {
            Close();
            return;
        }

        _showKeyboard = input.LastInputWasPad;
        if (_showKeyboard)
        {
            _padHelp = $"{input.PadConfirmName}: key   {input.PadName(Input.PadInput.Start)}: send   {input.PadCancelName}: back to the game";
            UpdateKeyboard(input);
            return;
        }

        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl)
                    || Raylib.IsKeyDown(KeyboardKey.LeftSuper) || Raylib.IsKeyDown(KeyboardKey.RightSuper);
        string typed = ctrl && Raylib.IsKeyPressed(KeyboardKey.V) ? Raylib.GetClipboardText_() ?? ""
            : ctrl ? "" : UiText.HasUnicode ? input.TypedUnicode : input.TypedText;
        _draft = TextEditing.Append(_draft, typed, LobbyLimits.MaxChatLength, UiText.HasUnicode);

        if (Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace))
            _draft = TextEditing.RemoveLast(_draft);
        if (Raylib.IsKeyPressed(KeyboardKey.Delete)) _draft = "";

        if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter))
        {
            if (!Send()) return;
        }

        int page = Math.Max(1, VisibleLines(Panel()) - 1);
        if (Raylib.IsKeyPressed(KeyboardKey.PageUp) || Raylib.IsKeyPressedRepeat(KeyboardKey.PageUp)) _scroll += page;
        if (Raylib.IsKeyPressed(KeyboardKey.PageDown) || Raylib.IsKeyPressedRepeat(KeyboardKey.PageDown)) _scroll -= page;
        if (input.Wheel != 0) _scroll += (int)(input.Wheel * 3);
        if (Raylib.IsKeyPressed(KeyboardKey.End)) _scroll = 0;
        _scroll = Math.Max(0, _scroll); // the upper bound is applied when drawing
    }

    /// <summary>Sends the draft. An empty line closes the chat instead; returns false then.</summary>
    private bool Send()
    {
        string text = _draft.Trim();
        if (text.Length == 0)
        {
            Close(); // OK on an empty line goes back to the game
            return false;
        }
        _client.SendChat(text);
        _draft = "";
        _scroll = 0;
        return true;
    }

    /// <summary>Typing with a controller: the D-pad moves on the on-screen keyboard, shoulders scroll.</summary>
    private void UpdateKeyboard(UiInput input)
    {
        if (input.Left) _keyboard.Move(-1, 0);
        if (input.Right) _keyboard.Move(+1, 0);
        if (input.Up) _keyboard.Move(0, -1);
        if (input.Down) _keyboard.Move(0, +1);
        if (input.PadNorth) _keyboard.ToggleShift();
        if (input.Parent) _draft = TextEditing.RemoveLast(_draft);

        bool send = input.PadStart;
        if (input.Confirm)
        {
            _draft = _keyboard.Press(_draft, LobbyLimits.MaxChatLength, out bool done);
            send |= done;
        }
        if (send && !Send()) return;

        int page = Math.Max(1, VisibleLines(Panel()) - 1);
        if (input.PageUp) _scroll += page;
        if (input.PageDown) _scroll = Math.Max(0, _scroll - page);
    }

    // ------------------------------------------------------------------ drawing

    public void Draw()
    {
        if (IsOpen)
        {
            DrawPanel();
            if (_showKeyboard) DrawKeyboard();
        }
        else DrawPeek();
    }

    private static Rectangle Panel()
    {
        int width = Raylib.GetRenderWidth(), height = Raylib.GetRenderHeight();
        float w = Math.Min(640, width - 24);
        float h = Math.Clamp(height * 0.6f, 160, 460);
        return new Rectangle(12, height - h - 12, w, h);
    }

    private static int VisibleLines(Rectangle panel) => Math.Max(1, (int)((panel.Height - 34 - 40 - Padding) / LineHeight));

    private void DrawPanel()
    {
        var panel = Panel();
        Raylib.DrawRectangleRounded(panel, 0.04f, 8, new Color(14, 15, 20, 225));
        Raylib.DrawRectangleRoundedLinesEx(panel, 0.04f, 8, 1, UiStyle.PanelEdge);

        // Header: where you are and who is here.
        var lobby = _client.Lobby!;
        string title = lobby.InviteCode is { } code ? $"{lobby.Name}  ·  code {code}" : lobby.Name;
        int x = (int)panel.X + Padding;
        UiText.Draw(UiStyle.Fit(title, 18, (int)panel.Width - 180), x, (int)panel.Y + 8, 18, UiStyle.Title);
        string players = _client.Members.Count == 1 ? "1 player" : $"{_client.Members.Count} players";
        UiText.Draw(players, (int)(panel.X + panel.Width - Padding - UiText.Measure(players, 15)), (int)panel.Y + 10, 15, UiStyle.Dim);
        Raylib.DrawLine((int)panel.X + 1, (int)panel.Y + 34, (int)(panel.X + panel.Width - 1), (int)panel.Y + 34, UiStyle.PanelEdge);

        // History, newest at the bottom.
        int textWidth = (int)panel.Width - Padding * 2;
        var rendered = Render(_client.Chat, textWidth);
        int visible = VisibleLines(panel);
        _scroll = Math.Min(_scroll, Math.Max(0, rendered.Count - visible));
        int end = rendered.Count - _scroll;            // one past the newest line shown
        int start = Math.Max(0, end - visible);
        int bottom = (int)(panel.Y + panel.Height - 40 - Padding); // lines stack upwards from here
        int top = bottom - visible * LineHeight;
        for (int i = start; i < end; i++)
            DrawLine(rendered[i], x, bottom - (end - i) * LineHeight);
        if (rendered.Count == 0)
            UiText.Draw("No messages yet. Say hi!", x, top + (visible - 1) * LineHeight, TextSize, UiStyle.Dim);
        if (_scroll > 0)
        {
            string more = "PgDn / End: newer messages";
            UiText.Draw(more, (int)(panel.X + panel.Width - Padding - UiText.Measure(more, 13)), top - 16, 13, UiStyle.Highlight);
        }

        // Input line.
        var box = new Rectangle(panel.X + 8, panel.Y + panel.Height - 40, panel.Width - 16, 30);
        Raylib.DrawRectangleRounded(box, 0.3f, 6, new Color(34, 36, 48, 255));
        string caret = Raylib.GetTime() % 1.0 < 0.5 ? "|" : "";
        int maxInput = (int)box.Width - 20;
        string shown = UiStyle.FitStart(_draft, TextSize, maxInput - 8);
        if (_draft.Length == 0)
            UiText.Draw(_showKeyboard ? _padHelp : "Type a message.  Enter: send   Esc: back to the game", (int)box.X + 10, (int)box.Y + 6, 15, UiStyle.Disabled);
        else
            UiText.Draw(shown, (int)box.X + 10, (int)box.Y + 5, TextSize, UiStyle.Title);
        UiText.Draw(caret, (int)box.X + 10 + (_draft.Length == 0 ? 0 : UiText.Measure(shown, TextSize)) + 1, (int)box.Y + 5, TextSize, UiStyle.Highlight);
    }

    /// <summary>The on-screen keyboard: right of the chat when there is room, otherwise along the top.</summary>
    private void DrawKeyboard()
    {
        var panel = Panel();
        int screenWidth = Raylib.GetRenderWidth(), screenHeight = Raylib.GetRenderHeight();
        int height = OnScreenKeyboard.Height;
        float right = panel.X + panel.Width + 12;
        float width = Math.Min(560, screenWidth - right - 12);
        var area = width >= 360
            ? new Rectangle(right, screenHeight - height - 12, width, height)
            : new Rectangle(12, 12, panel.Width, height);
        _keyboard.Draw(area);
    }

    private void DrawPeek()
    {
        double now = Raylib.GetTime();
        _peek.RemoveAll(p => p.Until <= now);
        int height = Raylib.GetRenderHeight();
        int width = Math.Min(520, Raylib.GetRenderWidth() - 24);
        int y = height - 12;

        if (Unread > 0 && _client.Lobby is not null)
        {
            string badge = $"{_keyName()}: chat  ({Unread} new)";
            int w = UiText.Measure(badge, 15) + 16;
            y -= 24;
            Raylib.DrawRectangleRounded(new Rectangle(12, y, w, 22), 0.5f, 6, new Color(22, 70, 62, 230));
            UiText.Draw(badge, 20, y + 3, 15, UiStyle.Title);
            y -= 6;
        }

        var lines = new List<(RenderedLine Line, float Alpha)>();
        foreach (var (line, until) in _peek)
        {
            float alpha = (float)Math.Clamp((until - now) / 1.0, 0, 1);
            foreach (var rendered in Render([line], width - 16)) lines.Add((rendered, alpha));
        }
        foreach (var (line, alpha) in lines.TakeLast(6).Reverse())
        {
            y -= LineHeight;
            Raylib.DrawRectangle(12, y - 2, width, LineHeight, new Color(0, 0, 0, (int)(150 * alpha)));
            DrawLine(line, 20, y, alpha);
        }
    }

    // ------------------------------------------------------------------ layout

    /// <summary>One screen line: the first line of a message has the time and name, wrapped lines only text.</summary>
    private sealed record RenderedLine(string? Time, string? Name, Color NameColor, string Text, bool Notice);

    private List<RenderedLine> Render(IEnumerable<ChatMessageDto> chat, int width)
    {
        var lines = new List<RenderedLine>();
        int timeWidth = UiText.Measure("00:00  ", 14);
        foreach (var message in chat)
        {
            string time = message.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            if (OnlineClient.IsNotice(message))
            {
                var parts = UiText.Wrap($"— {message.Text}", TextSize, width - timeWidth);
                for (int i = 0; i < parts.Count; i++)
                    lines.Add(new RenderedLine(i == 0 ? time : null, null, default, parts[i], true));
                continue;
            }

            bool mine = message.FromId == _client.Account?.Id;
            string name = mine ? "You" : message.FromName;
            string prefix = name + ": ";
            // Wrap with the name in front so the first line leaves room for it.
            var wrapped = UiText.Wrap(prefix + message.Text, TextSize, width - timeWidth);
            for (int i = 0; i < wrapped.Count; i++)
            {
                string text = i == 0 && wrapped[0].StartsWith(prefix, StringComparison.Ordinal) ? wrapped[0][prefix.Length..] : wrapped[i];
                lines.Add(i == 0
                    ? new RenderedLine(time, name, mine ? UiStyle.Highlight : ColorFor(message.FromId), text, false)
                    : new RenderedLine(null, null, default, text, false));
            }
        }
        return lines;
    }

    private static void DrawLine(RenderedLine line, int x, int y, float alpha = 1)
    {
        int timeWidth = UiText.Measure("00:00  ", 14);
        if (line.Time is not null) UiText.Draw(line.Time, x, y + 2, 14, Fade(UiStyle.Disabled, alpha));
        x += timeWidth;
        if (line.Notice)
        {
            UiText.Draw(line.Text, x, y, TextSize, Fade(UiStyle.Dim, alpha));
            return;
        }
        if (line.Name is not null)
        {
            string prefix = line.Name + ": ";
            UiText.Draw(prefix, x, y, TextSize, Fade(line.NameColor, alpha));
            x += UiText.Measure(prefix, TextSize);
        }
        UiText.Draw(line.Text, x, y, TextSize, Fade(UiStyle.Text, alpha));
    }

    private static Color ColorFor(Guid id) => NameColors[(id.GetHashCode() & 0x7FFFFFFF) % NameColors.Length];

    private static Color Fade(Color color, float alpha) => new(color.R, color.G, color.B, (int)(color.A * alpha));
}
