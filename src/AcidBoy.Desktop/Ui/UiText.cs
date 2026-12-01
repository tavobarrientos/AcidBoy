using System.Numerics;
using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// Text drawing for the whole UI. Raylib's built-in font only covers ASCII, so player names and
/// chat with accents or non-Latin letters would show as '?'. A system TrueType font is loaded with
/// Latin, Greek and Cyrillic glyphs instead; if none is found, the built-in font is used.
/// </summary>
internal static class UiText
{
    private const int BaseSize = 40; // rasterized once at this size, then scaled down smoothly

    private static Font _font;
    private static bool _loaded;

    private static readonly string[] Candidates = OperatingSystem.IsWindows()
        ? [@"C:\Windows\Fonts\segoeui.ttf", @"C:\Windows\Fonts\arial.ttf", @"C:\Windows\Fonts\tahoma.ttf"]
        : OperatingSystem.IsMacOS()
            ? ["/System/Library/Fonts/Supplemental/Arial Unicode.ttf", "/Library/Fonts/Arial Unicode.ttf",
               "/System/Library/Fonts/Supplemental/Arial.ttf", "/System/Library/Fonts/Geneva.ttf"]
            : ["/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/TTF/DejaVuSans.ttf",
               "/usr/share/fonts/dejavu/DejaVuSans.ttf", "/usr/share/fonts/noto/NotoSans-Regular.ttf",
               "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf"];

    /// <summary>Whether a TrueType font with non-ASCII glyphs is in use.</summary>
    public static bool HasUnicode => _loaded;

    /// <summary>Loads the font; call once after the window exists.</summary>
    public static void Load()
    {
        int[] codepoints = Codepoints();
        foreach (string path in Candidates)
        {
            if (!File.Exists(path)) continue;
            var font = Raylib.LoadFontEx(path, BaseSize, codepoints, codepoints.Length);
            if (font.GlyphCount <= 0 || font.Texture.Id == 0) continue;
            Raylib.GenTextureMipmaps(ref font.Texture);
            Raylib.SetTextureFilter(font.Texture, TextureFilter.Trilinear);
            _font = font;
            _loaded = true;
            return;
        }
    }

    public static void Unload()
    {
        if (_loaded) Raylib.UnloadFont(_font);
        _loaded = false;
    }

    private static int[] Codepoints()
    {
        var list = new List<int>();
        void Range(int first, int last)
        {
            for (int c = first; c <= last; c++) list.Add(c);
        }
        Range(0x20, 0x7E);     // ASCII
        Range(0xA0, 0x17F);    // Latin-1 and Latin Extended-A (é, ñ, ü, ł, ő, ...)
        Range(0x370, 0x3FF);   // Greek
        Range(0x400, 0x4FF);   // Cyrillic
        Range(0x2010, 0x2027); // dashes, quotes, bullet, ellipsis
        list.AddRange([0x20AC, 0x2122, 0x2190, 0x2191, 0x2192, 0x2193, 0x2605, 0x2665]); // € ™ arrows ★ ♥
        return [.. list];
    }

    /// <summary>Raylib's default font uses one pixel of spacing per 10 pixels of size.</summary>
    private static float Spacing(int size) => _loaded ? 0 : size / 10f;

    public static void Draw(string text, int x, int y, int size, Color color)
    {
        if (_loaded) Raylib.DrawTextEx(_font, text, new Vector2(x, y), size, Spacing(size), color);
        else Raylib.DrawText(text, x, y, size, color);
    }

    public static int Measure(string text, int size) =>
        _loaded ? (int)Math.Ceiling(Raylib.MeasureTextEx(_font, text, size, Spacing(size)).X) : Raylib.MeasureText(text, size);

    /// <summary>Splits text into lines no wider than <paramref name="maxWidth"/>, breaking at spaces where possible.</summary>
    public static List<string> Wrap(string text, int size, int maxWidth)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' '))
        {
            string candidate = line.Length == 0 ? word : line + " " + word;
            if (Measure(candidate, size) <= maxWidth)
            {
                line = candidate;
                continue;
            }
            if (line.Length > 0) lines.Add(line);
            line = word;
            while (line.Length > 1 && Measure(line, size) > maxWidth) // a single word longer than the line
            {
                int cut = line.Length - 1;
                while (cut > 1 && Measure(line[..cut], size) > maxWidth) cut--;
                lines.Add(line[..cut]);
                line = line[cut..];
            }
        }
        if (line.Length > 0 || lines.Count == 0) lines.Add(line);
        return lines;
    }
}
