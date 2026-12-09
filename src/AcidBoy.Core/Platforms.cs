namespace AcidBoy.Core;

/// <summary>The family of consoles an <see cref="IEmulatorCore"/> emulates.</summary>
public enum ConsoleFamily
{
    /// <summary>Game Boy, Game Boy Color and Super Game Boy.</summary>
    GameBoy,

    /// <summary>Game Boy Advance.</summary>
    GameBoyAdvance,
}

/// <summary>
/// The console a game is made for, as the library and the No-Intro database know it. Stored as a number in
/// <c>library.json</c>, so the values must never change.
/// </summary>
public enum GamePlatform
{
    /// <summary>A Game Boy cartridge (monochrome, possibly Super Game Boy enhanced).</summary>
    GameBoy = 0,

    /// <summary>A Game Boy Color or dual-mode cartridge.</summary>
    GameBoyColor = 1,

    /// <summary>A Game Boy Advance cartridge.</summary>
    GameBoyAdvance = 2,
}

/// <summary>How the frontend should correct the colors of a frame for the console's screen.</summary>
public enum ColorCorrection
{
    /// <summary>The frame is shown as is (monochrome and Super Game Boy pictures).</summary>
    None,

    /// <summary>The Game Boy Color's LCD.</summary>
    Gbc,

    /// <summary>The Game Boy Advance's LCD.</summary>
    Gba,
}

/// <summary>Where the game's picture sits inside the frame buffer, in pixels (a border may surround it).</summary>
public readonly record struct ScreenArea(int X, int Y, int Width, int Height);
