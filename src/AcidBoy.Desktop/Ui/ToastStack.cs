using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// Notifications stacked in the top-right corner over the running game. A prompt (a link challenge,
/// a room invite) can be answered with Y / N without opening the menu; the newest open prompt gets
/// the keys.
/// </summary>
internal sealed class ToastStack
{
    private const int MaxShown = 4;
    private const int TextSize = 16;
    private const int Padding = 10;

    private sealed record Toast(string Text, double Until, Action? Accept, Action? Decline, Func<bool>? StillOpen)
    {
        public bool IsPrompt => Accept is not null;
    }

    private readonly List<Toast> _toasts = [];

    /// <summary>
    /// How to answer with a controller (through the menu, since in-game buttons belong to the game),
    /// shown instead of the Y / N keys while a controller is in use; null shows the keys.
    /// </summary>
    public string? PadHint { get; set; }

    public void Show(string text, double seconds = 5)
    {
        _toasts.RemoveAll(t => !t.IsPrompt && t.Text == text); // don't stack duplicates
        _toasts.Add(new Toast(text, Raylib.GetTime() + seconds, null, null, null));
    }

    /// <summary>Shows a question; it disappears when answered, when it expires, or when <paramref name="stillOpen"/> turns false.</summary>
    public void ShowPrompt(string text, Action accept, Action decline, Func<bool> stillOpen, double seconds) =>
        _toasts.Add(new Toast(text, Raylib.GetTime() + seconds, accept, decline, stillOpen));

    /// <summary>Answers the newest prompt with Y or N. Returns true if a key was used.</summary>
    public bool HandleKeys()
    {
        Expire();
        var prompt = _toasts.LastOrDefault(t => t.IsPrompt);
        if (prompt is null) return false;
        if (Raylib.IsKeyPressed(KeyboardKey.Y))
        {
            _toasts.Remove(prompt);
            prompt.Accept!();
            return true;
        }
        if (Raylib.IsKeyPressed(KeyboardKey.N))
        {
            _toasts.Remove(prompt);
            prompt.Decline?.Invoke();
            return true;
        }
        return false;
    }

    private void Expire()
    {
        double now = Raylib.GetTime();
        _toasts.RemoveAll(t => t.Until <= now || t.StillOpen?.Invoke() == false);
    }

    public void Draw()
    {
        Expire();
        if (_toasts.Count == 0) return;
        int screenWidth = Raylib.GetRenderWidth();
        int maxWidth = Math.Min(420, screenWidth - 24);
        double now = Raylib.GetTime();
        int y = 12;
        var newestPrompt = _toasts.LastOrDefault(t => t.IsPrompt);

        foreach (var toast in _toasts.TakeLast(MaxShown).Reverse())
        {
            var lines = UiText.Wrap(toast.Text, TextSize, maxWidth - Padding * 2);
            if (toast == newestPrompt) lines.Add(PadHint ?? "Y: accept     N: decline");
            int width = Math.Min(maxWidth, lines.Max(l => UiText.Measure(l, TextSize)) + Padding * 2);
            int height = lines.Count * (TextSize + 4) + Padding * 2 - 4;
            int x = screenWidth - width - 12;

            // Fade out during the last half second.
            float alpha = (float)Math.Clamp((toast.Until - now) / 0.5, 0, 1);
            var background = toast.IsPrompt ? new Color(22, 70, 62, (int)(235 * alpha)) : new Color(20, 21, 28, (int)(225 * alpha));
            Raylib.DrawRectangleRounded(new Rectangle(x, y, width, height), 0.2f, 6, background);
            if (toast.IsPrompt)
                Raylib.DrawRectangleRoundedLinesEx(new Rectangle(x, y, width, height), 0.2f, 6, 1, Fade(UiStyle.Highlight, alpha));

            for (int i = 0; i < lines.Count; i++)
            {
                bool keys = toast == newestPrompt && i == lines.Count - 1;
                UiText.Draw(lines[i], x + Padding, y + Padding + i * (TextSize + 4), TextSize,
                    Fade(keys ? UiStyle.Highlight : UiStyle.Title, alpha));
            }
            y += height + 8;
        }
    }

    private static Color Fade(Color color, float alpha) => new(color.R, color.G, color.B, (int)(color.A * alpha));
}
