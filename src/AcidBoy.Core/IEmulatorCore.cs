namespace AcidBoy.Core;

/// <summary>
/// One console family's emulator, as <see cref="EmulatorFactory"/> sees it: it tells its ROMs apart, loads them and
/// builds emulators for them.
/// </summary>
public interface IEmulatorCore
{
    /// <summary>The family of consoles this core emulates.</summary>
    ConsoleFamily Family { get; }

    /// <summary>True when <paramref name="rom"/> looks like a ROM for this core (from its header alone).</summary>
    bool Recognizes(ReadOnlySpan<byte> rom);

    /// <summary>Loads a ROM this core recognizes.</summary>
    /// <param name="time">Wall clock for real-time-clock cartridges (defaults to the system clock).</param>
    IGameMedia Load(byte[] rom, TimeProvider? time = null);

    /// <summary>Builds a powered-on console for media this core loaded. Media can be used again, which keeps its save.</summary>
    IEmulator Create(IGameMedia media, EmulatorOptions options);
}
