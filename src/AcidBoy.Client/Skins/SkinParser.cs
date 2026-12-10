using System.Globalization;
using System.Text.Json;

namespace AcidBoy.Client.Skins;

/// <summary>
/// Reads a skin pack's <c>skin.json</c> (see <c>docs/emulator/mobile-skins.md</c>). It reads the document by hand rather
/// than through serialization, so it works in trimmed mobile builds and can say exactly what is wrong.
/// Unknown fields are ignored, so newer packs of the same format still load.
/// </summary>
public static class SkinParser
{
    /// <summary>The image formats a skin may use.</summary>
    public static readonly IReadOnlyList<string> ImageExtensions = [".png", ".jpg", ".jpeg", ".webp"];

    /// <summary>
    /// Parses and checks a <c>skin.json</c>. <paramref name="fileExists"/> says whether a file is in the pack (paths
    /// as written in the JSON, after <see cref="NormalizePath"/>); null skips that check.
    /// </summary>
    /// <exception cref="SkinException">The pack can't be used; the message says why.</exception>
    public static SkinDefinition Parse(Stream json, Func<string, bool>? fileExists = null)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new SkinException($"skin.json isn't valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new SkinException("skin.json must hold an object.");

            int format = root.TryGetProperty("format", out var f) ? Integer(f, "format") : 1;
            if (format < 1) throw new SkinException("\"format\" must be 1 or more.");
            if (format > SkinDefinition.CurrentFormat)
                throw new SkinException($"This skin needs a newer AcidBoy (skin format {format}; this version reads up to {SkinDefinition.CurrentFormat}).");

            string id = NormalizeId(String(root, "id", required: true)!);
            string name = String(root, "name") is { Length: > 0 } n ? n.Trim() : id;
            string? author = String(root, "author")?.Trim();
            var colors = root.TryGetProperty("colors", out var c) ? Colors(c) : SkinColors.None;

            var portrait = root.TryGetProperty("portrait", out var p) && p.ValueKind != JsonValueKind.Null ? Layout(p, "portrait", SkinAlign.Bottom, format, fileExists) : null;
            var landscape = root.TryGetProperty("landscape", out var l) && l.ValueKind != JsonValueKind.Null ? Layout(l, "landscape", SkinAlign.Center, format, fileExists) : null;
            if (portrait is null && landscape is null) throw new SkinException("The skin needs a \"portrait\" or a \"landscape\" layout.");

            return new SkinDefinition(format, id, name, string.IsNullOrEmpty(author) ? null : author, colors, portrait, landscape);
        }
    }

    /// <summary>
    /// A skin id: lowercase letters, digits, '.', '-' and '_', 1 to 64 of them, starting with a letter or digit. It
    /// names the folder the skin is installed in, so nothing else is allowed.
    /// </summary>
    public static string NormalizeId(string id)
    {
        string trimmed = id.Trim().ToLowerInvariant();
        if (!IsValidId(trimmed))
            throw new SkinException($"\"{id}\" isn't a valid skin id: use 1 to 64 letters, digits, '.', '-' or '_', starting with a letter or digit.");
        return trimmed;
    }

    public static bool IsValidId(string id) =>
        id.Length is >= 1 and <= 64 && char.IsAsciiLetterOrDigit(id[0])
        && id.All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch is '.' or '-' or '_');

    /// <summary>
    /// A file name inside a pack: forward slashes, no leading "./". Null for names that would leave the pack (rooted,
    /// "..", a drive letter) or are empty.
    /// </summary>
    public static string? NormalizePath(string path)
    {
        string normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        if (normalized.Length == 0 || normalized.StartsWith('/') || normalized.Contains(':')) return null;
        var parts = normalized.Split('/');
        if (parts.Any(part => part is "" or "." or "..")) return null;
        return normalized;
    }

    // ------------------------------------------------------------------ pieces

    private static SkinLayout Layout(JsonElement json, string name, SkinAlign defaultAlign, int format, Func<string, bool>? fileExists)
    {
        if (json.ValueKind != JsonValueKind.Object) throw new SkinException($"\"{name}\" must be an object.");
        var size = Numbers(json, "size", 2, name);
        if (size is null) throw new SkinException($"\"{name}\" needs a \"size\": [width, height].");
        float width = size[0], height = size[1];
        if (width <= 0 || height <= 0) throw new SkinException($"\"{name}.size\" must be positive.");

        var screen = Rect(json, "screen", name) ?? throw new SkinException($"\"{name}\" needs a \"screen\": [x, y, width, height].");

        var align = String(json, "align") switch
        {
            null => defaultAlign,
            "center" => SkinAlign.Center,
            "top" => SkinAlign.Top,
            "bottom" => SkinAlign.Bottom,
            var other => throw new SkinException($"\"{name}.align\" is \"{other}\"; use \"center\", \"top\" or \"bottom\"."),
        };
        bool integerScale = !json.TryGetProperty("integerScale", out var integer) || integer.ValueKind != JsonValueKind.False;
        string? background = Image(json, "background", name, fileExists);

        var elements = new List<SkinElement>();
        if (json.TryGetProperty("elements", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array) throw new SkinException($"\"{name}.elements\" must be a list.");
            int index = 0;
            foreach (var item in list.EnumerateArray()) elements.Add(Element(item, $"{name}.elements[{index++}]", format, fileExists));
        }

        foreach (var single in new[] { SkinElementType.DPad, SkinElementType.Pause, SkinElementType.FastForward })
            if (elements.Count(e => e.Type == single) > 1)
                throw new SkinException($"\"{name}\" has more than one {TypeName(single)}.");
        if (!elements.Exists(e => e.Type == SkinElementType.Pause))
            throw new SkinException($"\"{name}\" needs a \"pause\" element, or the game can't be paused.");

        return new SkinLayout(width, height, screen, elements, align, background, integerScale);
    }

    private static SkinElement Element(JsonElement json, string name, int format, Func<string, bool>? fileExists)
    {
        if (json.ValueKind != JsonValueKind.Object) throw new SkinException($"\"{name}\" must be an object.");
        var type = String(json, "type", required: true, name) switch
        {
            "dpad" => SkinElementType.DPad,
            "button" => SkinElementType.Button,
            "pause" => SkinElementType.Pause,
            "fastForward" => SkinElementType.FastForward,
            var other => throw new SkinException($"\"{name}.type\" is \"{other}\"; use \"dpad\", \"button\", \"pause\" or \"fastForward\"."),
        };
        var rect = Rect(json, "rect", name) ?? throw new SkinException($"\"{name}\" needs a \"rect\": [x, y, width, height].");

        var input = SkinInput.None;
        if (type == SkinElementType.Button)
        {
            input = String(json, "input", required: true, name) switch
            {
                "a" => SkinInput.A,
                "b" => SkinInput.B,
                "select" => SkinInput.Select,
                "start" => SkinInput.Start,
                "ab" => SkinInput.AB,
                "l" => SkinInput.L,
                "r" => SkinInput.R,
                var other => throw new SkinException($"\"{name}.input\" is \"{other}\"; use \"a\", \"b\", \"select\", \"start\", \"ab\", \"l\" or \"r\"."),
            };
            if (input is SkinInput.L or SkinInput.R && format < 2)
                throw new SkinException($"\"{name}.input\" is \"{(input == SkinInput.L ? "l" : "r")}\", which needs \"format\": 2 in skin.json (this skin is format {format}).");
        }

        var shape = String(json, "shape") switch
        {
            null => type != SkinElementType.Button ? SkinShape.Circle : input switch
            {
                SkinInput.Select or SkinInput.Start => SkinShape.Pill,
                SkinInput.L or SkinInput.R => SkinShape.Rect,
                _ => SkinShape.Circle,
            },
            "circle" => SkinShape.Circle,
            "rect" => SkinShape.Rect,
            "pill" => SkinShape.Pill,
            var other => throw new SkinException($"\"{name}.shape\" is \"{other}\"; use \"circle\", \"rect\" or \"pill\"."),
        };

        var extend = SkinInsets.None;
        if (Numbers(json, "extend", 4, name) is { } e)
        {
            if (e.Any(v => v < 0)) throw new SkinException($"\"{name}.extend\" can't be negative.");
            extend = new SkinInsets(e[0], e[1], e[2], e[3]);
        }

        Dictionary<SkinDirection, string>? directions = null;
        if (type == SkinElementType.DPad && json.TryGetProperty("pressed", out var pressed))
        {
            if (pressed.ValueKind != JsonValueKind.Object) throw new SkinException($"\"{name}.pressed\" must be an object of up/down/left/right images.");
            directions = [];
            foreach (var (key, direction) in new[] { ("up", SkinDirection.Up), ("down", SkinDirection.Down), ("left", SkinDirection.Left), ("right", SkinDirection.Right) })
                if (Image(pressed, key, $"{name}.pressed", fileExists) is { } image) directions[direction] = image;
        }

        return new SkinElement(type, rect, input, shape,
            Image(json, "image", name, fileExists), Image(json, "pressedImage", name, fileExists),
            String(json, "label"), extend, directions);
    }

    private static string TypeName(SkinElementType type) => type switch
    {
        SkinElementType.DPad => "\"dpad\"",
        SkinElementType.Pause => "\"pause\"",
        SkinElementType.FastForward => "\"fastForward\"",
        _ => "\"button\"",
    };

    private static SkinColors Colors(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) throw new SkinException("\"colors\" must be an object.");
        return new SkinColors(Color(json, "fill"), Color(json, "edge"), Color(json, "ink"), Color(json, "accent"),
            Color(json, "onAccent"), Color(json, "background"));
    }

    private static uint? Color(JsonElement json, string key)
    {
        if (String(json, key) is not { } text) return null;
        return ParseColor(text) ?? throw new SkinException($"\"colors.{key}\" is \"{text}\"; use #RGB, #RRGGBB or #AARRGGBB.");
    }

    /// <summary>#RGB, #RRGGBB or #AARRGGBB as 0xAARRGGBB; null when it isn't one.</summary>
    public static uint? ParseColor(string text)
    {
        string hex = text.Trim();
        if (!hex.StartsWith('#')) return null;
        hex = hex[1..];
        if (hex.Length == 3) hex = string.Concat(hex.Select(ch => $"{ch}{ch}"));
        if (hex.Length == 6) hex = "FF" + hex;
        if (hex.Length != 8) return null;
        return uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value) ? value : null;
    }

    private static string? Image(JsonElement json, string key, string name, Func<string, bool>? fileExists)
    {
        if (String(json, key, required: false, name) is not { } raw) return null;
        string path = NormalizePath(raw) ?? throw new SkinException($"\"{name}.{key}\" (\"{raw}\") must be a file inside the skin.");
        if (!ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            throw new SkinException($"\"{name}.{key}\" (\"{raw}\") must be a PNG, JPEG or WebP image.");
        if (fileExists is not null && !fileExists(path)) throw new SkinException($"The skin has no file \"{path}\" (named by \"{name}.{key}\").");
        return path;
    }

    private static SkinRect? Rect(JsonElement json, string key, string name)
    {
        if (Numbers(json, key, 4, name) is not { } n) return null;
        if (n[2] <= 0 || n[3] <= 0) throw new SkinException($"\"{name}.{key}\" must have a positive width and height.");
        return new SkinRect(n[0], n[1], n[2], n[3]);
    }

    private static float[]? Numbers(JsonElement json, string key, int count, string name)
    {
        if (!json.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count)
            throw new SkinException($"\"{name}.{key}\" must be a list of {count} numbers.");
        var numbers = new float[count];
        int i = 0;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetSingle(out float number) || !float.IsFinite(number))
                throw new SkinException($"\"{name}.{key}\" must be a list of {count} numbers.");
            numbers[i++] = number;
        }
        return numbers;
    }

    private static int Integer(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : throw new SkinException($"\"{name}\" must be a whole number.");

    private static string? String(JsonElement json, string key, bool required = false, string? owner = null)
    {
        string where = owner is null ? key : $"{owner}.{key}";
        if (!json.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null)
            return required ? throw new SkinException($"\"{where}\" is missing.") : null;
        if (value.ValueKind != JsonValueKind.String) throw new SkinException($"\"{where}\" must be text.");
        return value.GetString();
    }
}
