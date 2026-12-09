namespace AcidBoy.Core;

/// <summary>A running console, as the apps drive it: buttons in, frames and sound out.</summary>
public interface IEmulator
{
    /// <summary>The game in the console.</summary>
    IGameMedia Media { get; }

    /// <summary>The family of consoles this emulator belongs to.</summary>
    ConsoleFamily Family { get; }

    /// <summary>Width of <see cref="FrameBuffer"/>; it may change while running (the Super Game Boy border).</summary>
    int FrameWidth { get; }

    /// <summary>Height of <see cref="FrameBuffer"/>.</summary>
    int FrameHeight { get; }

    /// <summary>
    /// The last completed frame, <see cref="FrameWidth"/> x <see cref="FrameHeight"/> pixels packed as 0xAABBGGRR
    /// (RGBA bytes).
    /// </summary>
    ReadOnlySpan<uint> FrameBuffer { get; }

    /// <summary>Where the game's picture sits inside <see cref="FrameBuffer"/>.</summary>
    ScreenArea ScreenArea { get; }

    /// <summary>The console's frame rate, such as ~59.73 for the Game Boy.</summary>
    double FramesPerSecond { get; }

    /// <summary>The number of controllers <see cref="SetButton"/> accepts.</summary>
    int MaxPlayers { get; }

    /// <summary>Presses or releases a button on controller <paramref name="player"/> (0 to <see cref="MaxPlayers"/> - 1).</summary>
    void SetButton(int player, Button button, bool pressed);

    /// <summary>Runs until the console completes a frame (or one frame's worth of time).</summary>
    void RunFrame();

    /// <summary>The sound made so far.</summary>
    IAudioSource Audio { get; }

    /// <summary>How the frontend should correct the frame's colors for this console's screen.</summary>
    ColorCorrection ColorCorrection { get; }
}
