using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// A one-line text field (e.g. the address to join). Enter submits; the callback returns an
/// error message to keep the screen open, or null to close it.
/// </summary>
internal sealed class TextInputScreen : MenuScreen
{
    private readonly Func<string, string?> _submit;
    private readonly string _hint;
    private readonly int _maxLength;
    private string _text;
    private string? _error;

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

    protected override string HelpText => "Type   Backspace: delete   Ctrl+V: paste   Enter: OK   Esc: cancel";

    protected override bool HandleInput(MenuSystem menu, UiInput input)
    {
        if (input.Back) return false; // default handling closes the screen

        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl)
                    || Raylib.IsKeyDown(KeyboardKey.LeftSuper) || Raylib.IsKeyDown(KeyboardKey.RightSuper);
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.V))
            Append(Raylib.GetClipboardText_() ?? "");
        else if (!ctrl)
            Append(UiText.HasUnicode ? input.TypedUnicode : input.TypedText);

        if (input.Parent && _text.Length > 0) _text = TextEditing.RemoveLast(_text);
        if (Raylib.IsKeyPressed(KeyboardKey.Delete)) _text = "";

        if (input.Confirm)
        {
            _error = _submit(_text.Trim());
            if (_error is null) menu.Pop();
        }
        return true;
    }

    private void Append(string text)
    {
        _text = TextEditing.Append(_text, text, _maxLength, UiText.HasUnicode);
        if (text.Length > 0) _error = null;
    }
}
