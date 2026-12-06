using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// A key grid for typing with a controller, for when there is no keyboard (Steam Deck in Gaming
/// Mode). The D-pad moves a cursor that wraps at the edges, confirm presses the key under it.
/// The editing logic is separate from drawing so it can be tested.
/// </summary>
internal sealed class OnScreenKeyboard
{
    public enum KeyKind { Character, Shift, Space, Backspace, Done }

    public readonly record struct Key(KeyKind Kind, string Lower, string Upper, string Label);

    private static readonly Key[][] Layout =
    [
        Characters("1234567890", "!#$%&*()+="),
        Characters("qwertyuiop", "QWERTYUIOP"),
        Characters("asdfghjkl@", "ASDFGHJKL'"),
        Characters("zxcvbnm.-_", "ZXCVBNM,?;"),
        [
            new Key(KeyKind.Shift, "", "", "Shift"),
            new Key(KeyKind.Character, ":", "\"", ":"),
            new Key(KeyKind.Character, "/", "\\", "/"),
            new Key(KeyKind.Space, " ", " ", "Space"),
            new Key(KeyKind.Backspace, "", "", "Del"),
            new Key(KeyKind.Done, "", "", "OK"),
        ],
    ];

    private static Key[] Characters(string lower, string upper) =>
        [.. lower.Select((c, i) => new Key(KeyKind.Character, c.ToString(), upper[i].ToString(), c.ToString()))];

    public int Row { get; private set; } = 1;
    public int Column { get; private set; }
    public bool Shift { get; private set; }

    public static int RowCount => Layout.Length;
    public static int ColumnsIn(int row) => Layout[row].Length;

    public Key Current => Layout[Row][Column];

    /// <summary>Moves the cursor one key; it wraps around the edges.</summary>
    public void Move(int dx, int dy)
    {
        if (dx != 0)
        {
            int count = Layout[Row].Length;
            Column = ((Column + dx) % count + count) % count;
        }
        if (dy != 0)
        {
            int from = Layout[Row].Length;
            Row = ((Row + dy) % Layout.Length + Layout.Length) % Layout.Length;
            int to = Layout[Row].Length;
            // Keep the cursor under the same part of the keyboard when row widths differ.
            Column = Math.Clamp((Column * 2 + 1) * to / (from * 2), 0, to - 1);
        }
    }

    public void ToggleShift() => Shift = !Shift;

    /// <summary>Presses the key under the cursor. Returns the edited text; <paramref name="done"/> is set by OK.</summary>
    public string Press(string text, int maxLength, out bool done)
    {
        done = false;
        var key = Current;
        switch (key.Kind)
        {
            case KeyKind.Shift:
                ToggleShift();
                return text;
            case KeyKind.Backspace:
                return text.Length > 0 ? TextEditing.RemoveLast(text) : text;
            case KeyKind.Done:
                done = true;
                return text;
            default:
                string typed = Shift ? key.Upper : key.Lower;
                if (key.Kind == KeyKind.Character && Shift && char.IsLetter(typed[0])) Shift = false; // one capital, like a phone
                return TextEditing.Append(text, typed, maxLength, unicode: false);
        }
    }

    // ------------------------------------------------------------------ drawing

    private const int KeyHeight = 34;
    private const int Gap = 4;

    /// <summary>The height <see cref="Draw"/> needs.</summary>
    public static int Height => Layout.Length * (KeyHeight + Gap) + Gap;

    public void Draw(Rectangle area)
    {
        Raylib.DrawRectangleRounded(area, 0.05f, 8, UiStyle.Panel);
        Raylib.DrawRectangleLinesEx(area, 1, UiStyle.PanelEdge);
        for (int row = 0; row < Layout.Length; row++)
        {
            var keys = Layout[row];
            float keyWidth = (area.Width - Gap * (keys.Length + 1)) / keys.Length;
            float y = area.Y + Gap + row * (KeyHeight + Gap);
            for (int column = 0; column < keys.Length; column++)
            {
                var key = keys[column];
                var rect = new Rectangle(area.X + Gap + column * (keyWidth + Gap), y, keyWidth, KeyHeight);
                bool selected = row == Row && column == Column;
                bool active = key.Kind == KeyKind.Shift && Shift;
                Raylib.DrawRectangleRounded(rect, 0.25f, 6,
                    selected ? UiStyle.Highlight : active ? UiStyle.PanelEdge : new Color(38, 40, 52, 255));
                string label = key.Kind == KeyKind.Character ? (Shift ? key.Upper : key.Lower) : key.Label;
                int size = key.Kind == KeyKind.Character ? 20 : 16;
                int width = UiText.Measure(label, size);
                UiText.Draw(label, (int)(rect.X + (rect.Width - width) / 2), (int)(rect.Y + (KeyHeight - size) / 2), size,
                    selected ? UiStyle.SelectedText : UiStyle.Text);
            }
        }
    }
}
