namespace AcidBoy.Client.Skins;

/// <summary>A rectangle in a skin layout's reference coordinates (or, once placed, in pixels).</summary>
public readonly record struct SkinRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public float CenterX => X + Width / 2;
    public float CenterY => Y + Height / 2;
}

/// <summary>Extra touch area around an element, per side, in reference units.</summary>
public readonly record struct SkinInsets(float Left, float Top, float Right, float Bottom)
{
    public static readonly SkinInsets None = new(0, 0, 0, 0);
}

public enum SkinElementType
{
    /// <summary>The directions: a D-pad, or the joystick when the player chose it.</summary>
    DPad,
    /// <summary>A console button (<see cref="SkinElement.Input"/>).</summary>
    Button,
    /// <summary>Opens the pause menu. Every layout has one.</summary>
    Pause,
    /// <summary>Hold to fast-forward, double-tap to keep it on.</summary>
    FastForward,
}

/// <summary>What a <see cref="SkinElementType.Button"/> presses. <see cref="L"/> and <see cref="R"/> need skin format 2.</summary>
public enum SkinInput { None, A, B, Select, Start, AB, L, R }

public enum SkinShape { Circle, Rect, Pill }

/// <summary>Where a layout sits in a region of another shape: it is scaled to fit, then aligned on the long axis.</summary>
public enum SkinAlign { Center, Top, Bottom }

/// <summary>Directions a D-pad image can light up separately.</summary>
public enum SkinDirection { Up, Down, Left, Right }

/// <summary>
/// One control in a layout. Without <see cref="Image"/> it is drawn with the app's own vector style in the skin's
/// <see cref="SkinColors"/>; with an image and no <see cref="PressedImage"/>, it is tinted with the accent while pressed.
/// </summary>
public sealed record SkinElement(
    SkinElementType Type, SkinRect Rect, SkinInput Input = SkinInput.None, SkinShape Shape = SkinShape.Circle,
    string? Image = null, string? PressedImage = null, string? Label = null, SkinInsets Extend = default,
    IReadOnlyDictionary<SkinDirection, string>? DirectionImages = null)
{
    /// <summary>The image files this element names.</summary>
    public IEnumerable<string> ImageNames()
    {
        if (Image is not null) yield return Image;
        if (PressedImage is not null) yield return PressedImage;
        if (DirectionImages is not null)
            foreach (var name in DirectionImages.Values) yield return name;
    }
}

/// <summary>A skin's look for one orientation, in its own reference coordinates (<see cref="Width"/> by <see cref="Height"/>).</summary>
/// <param name="IntegerScale">Scale the picture by whole numbers when that fills at least 2x (every pixel the same size).</param>
public sealed record SkinLayout(
    float Width, float Height, SkinRect Screen, IReadOnlyList<SkinElement> Elements, SkinAlign Align = SkinAlign.Center,
    string? Background = null, bool IntegerScale = true)
{
    public IEnumerable<string> ImageNames()
    {
        if (Background is not null) yield return Background;
        foreach (var element in Elements)
            foreach (var name in element.ImageNames()) yield return name;
    }
}

/// <summary>Colors as 0xAARRGGBB; null keeps the app's own (light or dark theme).</summary>
public sealed record SkinColors(uint? Fill = null, uint? Edge = null, uint? Ink = null, uint? Accent = null,
                                uint? OnAccent = null, uint? Background = null)
{
    public static readonly SkinColors None = new();
}

/// <summary>A skin pack's <c>skin.json</c>: its name and a layout for portrait, landscape or both.</summary>
public sealed record SkinDefinition(
    int Format, string Id, string Name, string? Author, SkinColors Colors, SkinLayout? Portrait, SkinLayout? Landscape)
{
    /// <summary>
    /// The newest pack format this version reads. Format 2 added the <c>l</c> and <c>r</c> inputs; a pack without a
    /// <c>format</c> is format 1.
    /// </summary>
    public const int CurrentFormat = 2;

    /// <summary>The layout for an orientation, or the other one when the skin has only one.</summary>
    public SkinLayout LayoutFor(bool landscape) =>
        (landscape ? Landscape ?? Portrait : Portrait ?? Landscape)
        ?? throw new InvalidOperationException("A skin has at least one layout.");

    /// <summary>Every image file the skin names, once each.</summary>
    public IReadOnlyList<string> ImageNames() =>
        new[] { Portrait, Landscape }.OfType<SkinLayout>().SelectMany(l => l.ImageNames()).Distinct(StringComparer.Ordinal).ToList();
}

/// <summary>A skin pack that can't be used, with a message for the player.</summary>
public sealed class SkinException(string message) : Exception(message);
