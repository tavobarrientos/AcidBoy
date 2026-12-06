using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// A one-line text field (e.g. the address to join). Enter submits; the callback returns an
/// error message to keep the screen open, or null to close it. When the last input came from a
/// controller, an on-screen keyboard appears under the field so a Steam Deck can type without a
/// keyboard.
/// </summary>
internal sealed class TextInputScreen : MenuScreen
{
    private readonly Func<string, string?> _submit;
    private readonly string _hint;
    private readonly int _maxLength;
    private readonly OnScreenKeyboard _keyboard = new();
    private string _text;
    private string? _error;
    private bool _showKeyboard;
    private string _padHelp = "";

    /// <param name="mask">Shows '*' for each character, for passwords.</param>
    public TextInputScreen(string title, string label, string initial, string hint, Func<string, string?> submit, int maxLength = 100,
        bool mask = false)
        : base(title)
    {
        _submit = submit;
        _hint = hint;
        _maxLength = maxLength;
        _text = initial;
        Items.Add(new MenuItem
        {
            Label = label,
            Value = () => (mask ? new string('*', _text.Length) : _text) + (Raylib.GetTime() % 1.0 < 0.5 ? "_" : " "),
        });
    }

    public override string? Subtitle => _error ?? _hint;

    protected override string HelpText => _showKeyboard
        ? _padHelp
        : "Type   Backspace: delete   Ctrl+V: paste   Enter: OK   Esc: cancel";

    protected override bool HandleInput(MenuSystem menu, UiInput input)
    {
        _showKeyboard = input.LastInputWasPad;
        _padHelp = $"{input.PadConfirmName}: press key   {input.PadName(Input.PadInput.West)}: delete   " +
                   $"{input.PadName(Input.PadInput.North)}: shift   {input.PadName(Input.PadInput.Start)}: OK   {input.PadCancelName}: cancel";
        if (input.Back) return false; // default handling closes the screen

        if (_showKeyboard)
        {
            HandleKeyboard(menu, input);
            return true;
        }

        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl)
                    || Raylib.IsKeyDown(KeyboardKey.LeftSuper) || Raylib.IsKeyDown(KeyboardKey.RightSuper);
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.V))
            Append(Raylib.GetClipboardText_() ?? "");
        else if (!ctrl)
            Append(UiText.HasUnicode ? input.TypedUnicode : input.TypedText);

        if (input.Parent && _text.Length > 0) _text = TextEditing.RemoveLast(_text);
        if (Raylib.IsKeyPressed(KeyboardKey.Delete)) _text = "";

        if (input.Confirm) Submit(menu);
        return true;
    }

    private void HandleKeyboard(MenuSystem menu, UiInput input)
    {
        if (input.Left) _keyboard.Move(-1, 0);
        if (input.Right) _keyboard.Move(+1, 0);
        if (input.Up) _keyboard.Move(0, -1);
        if (input.Down) _keyboard.Move(0, +1);
        if (input.PadNorth) _keyboard.ToggleShift();
        if (input.Parent && _text.Length > 0) _text = TextEditing.RemoveLast(_text);

        bool done = input.PadStart;
        if (input.Confirm)
        {
            string before = _text;
            _text = _keyboard.Press(_text, _maxLength, out bool ok);
            done |= ok;
            if (_text != before) _error = null;
        }
        if (done) Submit(menu);
    }

    private void Submit(MenuSystem menu)
    {
        _error = _submit(_text.Trim());
        if (_error is null) menu.Pop();
    }

    public override void Draw()
    {
        base.Draw();
        if (!_showKeyboard) return;
        int screenWidth = Raylib.GetRenderWidth(), screenHeight = Raylib.GetRenderHeight();
        float width = Math.Min(720, screenWidth - 32);
        int height = OnScreenKeyboard.Height;
        _keyboard.Draw(new Rectangle((screenWidth - width) / 2f, Math.Max(16, screenHeight - height - 16), width, height));
    }

    private void Append(string text)
    {
        _text = TextEditing.Append(_text, text, _maxLength, UiText.HasUnicode);
        if (text.Length > 0) _error = null;
    }
}
