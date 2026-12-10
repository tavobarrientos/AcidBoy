namespace AcidBoy.Core;

/// <summary>
/// A controller button. Masks use one bit per button (<c>1 &lt;&lt; (int)button</c>), so the ordinals never change.
/// The Game Boy has the first <see cref="Buttons.GameBoyCount"/> and ignores <see cref="L"/> and <see cref="R"/>.
/// </summary>
public enum Button
{
    Right, Left, Up, Down,
    A, B, Select, Start,
    L, R,
}

/// <summary>Button counts, for loops and masks over <see cref="Button"/>.</summary>
public static class Buttons
{
    /// <summary>Every button, L and R included.</summary>
    public const int Count = 10;

    /// <summary>The Game Boy's buttons: Right to Start.</summary>
    public const int GameBoyCount = 8;

    /// <summary>
    /// How many of the buttons, from <see cref="Button.Right"/> on, a console family has: 8 for the Game Boy, 10 (with
    /// L and R) for the Game Boy Advance.
    /// </summary>
    public static int For(ConsoleFamily family) => family switch
    {
        ConsoleFamily.GameBoyAdvance => Count,
        _ => GameBoyCount,
    };

    /// <summary>True when the console family has the L and R shoulder buttons.</summary>
    public static bool HasShoulders(ConsoleFamily family) => For(family) > GameBoyCount;
}
