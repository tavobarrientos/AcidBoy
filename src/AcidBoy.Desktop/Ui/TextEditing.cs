using System.Globalization;
using System.Text;

namespace AcidBoy.Desktop.Ui;

/// <summary>Editing helpers for one-line text fields that may contain accents and other scripts.</summary>
internal static class TextEditing
{
    /// <summary>
    /// Appends typed or pasted text, dropping control characters (pasted newlines become nothing) and,
    /// without <paramref name="unicode"/>, everything outside printable ASCII.
    /// </summary>
    public static string Append(string text, string typed, int maxLength, bool unicode)
    {
        var builder = new StringBuilder(text);
        foreach (var rune in typed.EnumerateRunes())
        {
            if (Rune.IsControl(rune) || (!unicode && rune.Value >= 127)) continue;
            if (builder.Length + rune.Utf16SequenceLength > maxLength) break;
            builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    /// <summary>Removes the last character as the reader sees it (an accented letter, a surrogate pair).</summary>
    public static string RemoveLast(string text)
    {
        if (text.Length == 0) return text;
        var info = new StringInfo(text);
        return info.LengthInTextElements <= 1 ? "" : info.SubstringByTextElements(0, info.LengthInTextElements - 1);
    }
}
