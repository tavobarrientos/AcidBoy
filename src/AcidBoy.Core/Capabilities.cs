namespace AcidBoy.Core;

/// <summary>An emulator whose monochrome games are drawn with a palette the frontend can choose.</summary>
public interface IHasMonochromePalette
{
    /// <summary>The four shades, lightest first, packed as 0xAABBGGRR.</summary>
    uint[] DmgPalette { get; set; }
}

/// <summary>An emulator that can draw a border around the game's picture (the Super Game Boy).</summary>
public interface IHasBorder
{
    /// <summary>Draw the border; ignored when <see cref="HasBorder"/> is false.</summary>
    bool BorderEnabled { get; set; }

    /// <summary>True when the emulated console can draw a border.</summary>
    bool HasBorder { get; }
}

/// <summary>An emulator whose memory can be read without side effects, for automation and result tracking.</summary>
public interface IMemoryInspector
{
    /// <summary>Reads a byte of memory without side effects; the core decides which addresses it allows.</summary>
    byte Peek(uint address);
}

/// <summary>
/// An emulator whose whole state can be saved and loaded between frames. A state is loaded in place, into a console
/// built from the same game and options; it never replays register writes. It includes the cartridge's battery save,
/// which loading restores (and marks dirty).
/// </summary>
public interface ISaveStates
{
    /// <summary>Writes the console's state, as one chunk per component.</summary>
    void SaveState(StateWriter writer);

    /// <summary>Replaces the console's state with one <see cref="SaveState"/> wrote.</summary>
    /// <exception cref="StateException">
    /// The state is for another game, hardware model or BIOS, comes from a newer AcidBoy, or is damaged. The console
    /// is unchanged when the state is refused before any part was applied; a damaged state may leave it half loaded,
    /// so the apps reset the game then.
    /// </exception>
    void LoadState(StateReader reader);
}

/// <summary>
/// An emulator whose clocks (a cartridge's real-time clock) can follow a <see cref="SessionClock"/> instead of the
/// host's time, so a mirrored link runs the same console identically on two devices.
/// </summary>
public interface ISessionClock
{
    /// <summary>
    /// Switches the console's clocks to <paramref name="clock"/>, or back to the host's time with null. The time the
    /// game reads doesn't jump when switching to it: the offset the game set is rebased onto the new clock. Back on the
    /// host's time it catches up with the real time that passed. Call it between frames. A console without such clocks does nothing.
    /// </summary>
    void UseSessionClock(SessionClock? clock);
}

/// <summary>
/// An emulator whose cartridge clock runs on emulated time, so it falls behind the real one while the console isn't
/// running. The apps use it to catch up after loading a save state and after the device slept; the core never does so
/// by itself, because a state must restore exactly (<see cref="ISaveStates"/>). A clock that follows the host's time
/// needs none of this.
/// </summary>
public interface ICatchUpClock
{
    /// <summary>
    /// Moves the cartridge's clock forward by <paramref name="elapsed"/>, in whole seconds. Does nothing for a game
    /// without a clock, a clock the game stopped, or a time that isn't positive. Call it between frames, never on a
    /// linked console.
    /// </summary>
    void CatchUpClock(TimeSpan elapsed);
}
