using AcidBoy.Desktop.Ui;

namespace AcidBoy.Tests.Desktop;

public class OnScreenKeyboardTests
{
    /// <summary>Moves the cursor to the key showing <paramref name="label"/> (lowercase layout).</summary>
    private static void GoTo(OnScreenKeyboard keyboard, string label)
    {
        for (int row = 0; row < OnScreenKeyboard.RowCount; row++)
        {
            for (int column = 0; column < OnScreenKeyboard.ColumnsIn(row); column++)
            {
                while (keyboard.Row != row) keyboard.Move(0, 1);
                while (keyboard.Column != column) keyboard.Move(1, 0);
                if (keyboard.Current.Label == label) return;
            }
        }
        throw new InvalidOperationException($"No key {label}");
    }

    private static string Type(OnScreenKeyboard keyboard, string text, params string[] keys)
    {
        foreach (string key in keys)
        {
            GoTo(keyboard, key);
            text = keyboard.Press(text, 100, out _);
        }
        return text;
    }

    [Fact]
    public void StartsOnTheFirstLetterRow()
    {
        var keyboard = new OnScreenKeyboard();
        Assert.Equal("q", keyboard.Current.Label);
    }

    [Fact]
    public void WrapsAroundTheEdges()
    {
        var keyboard = new OnScreenKeyboard();
        keyboard.Move(-1, 0);
        Assert.Equal("p", keyboard.Current.Label);
        keyboard.Move(1, 0);
        Assert.Equal("q", keyboard.Current.Label);

        keyboard.Move(0, -1);
        keyboard.Move(0, -1); // past the digits to the bottom row
        Assert.Equal(OnScreenKeyboard.RowCount - 1, keyboard.Row);
        keyboard.Move(0, 1);
        Assert.Equal(0, keyboard.Row);
    }

    [Fact]
    public void KeepsTheColumnAcrossRowsOfDifferentWidths()
    {
        var keyboard = new OnScreenKeyboard();
        GoTo(keyboard, "."); // the 10-key row above the 6-key bottom row
        keyboard.Move(0, 1);
        Assert.Equal(OnScreenKeyboard.KeyKind.Backspace, keyboard.Current.Kind);
        keyboard.Move(0, -1);
        Assert.Equal(".", keyboard.Current.Label); // and back to where it was
    }

    [Fact]
    public void TypesDeletesAndSpaces()
    {
        var keyboard = new OnScreenKeyboard();
        string text = Type(keyboard, "", "h", "i", "Space", "1", "Del");
        Assert.Equal("hi ", text);
    }

    [Fact]
    public void ShiftCapitalizesOneLetter()
    {
        var keyboard = new OnScreenKeyboard();
        GoTo(keyboard, "Shift");
        string text = keyboard.Press("", 100, out _);
        Assert.True(keyboard.Shift);
        text = Type(keyboard, text, "a", "b");
        Assert.Equal("Ab", text);
        Assert.False(keyboard.Shift);
    }

    [Fact]
    public void ShiftGivesSymbolsOnTheDigitRow()
    {
        var keyboard = new OnScreenKeyboard();
        GoTo(keyboard, "1");
        keyboard.ToggleShift();
        Assert.Equal("!", keyboard.Press("", 100, out _));
        Assert.True(keyboard.Shift); // stays on for symbols
    }

    [Fact]
    public void StopsAtTheMaximumLength()
    {
        var keyboard = new OnScreenKeyboard();
        GoTo(keyboard, "x");
        Assert.Equal("ab", keyboard.Press("ab", 2, out _));
    }

    [Fact]
    public void OkReportsDone()
    {
        var keyboard = new OnScreenKeyboard();
        GoTo(keyboard, "OK");
        Assert.Equal("text", keyboard.Press("text", 100, out bool done));
        Assert.True(done);
    }

    [Fact]
    public void TypesAnAddress()
    {
        var keyboard = new OnScreenKeyboard();
        Assert.Equal("10.0.0.2:5738", Type(keyboard, "", "1", "0", ".", "0", ".", "0", ".", "2", ":", "5", "7", "3", "8"));
    }
}
