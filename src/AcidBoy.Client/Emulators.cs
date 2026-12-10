using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GBA;

namespace AcidBoy.Client;

/// <summary>The cores the apps know, composed here because the facade can't reference them.</summary>
public static class Emulators
{
    /// <summary>A factory with every core, tried in order: the Game Boy, then the Game Boy Advance.</summary>
    public static EmulatorFactory Default { get; } = new(new GameBoyCore(), new GbaCore());

    /// <summary>
    /// The same factory as <see cref="Default"/>. The Game Boy Advance core used to be here only, for the desktop's
    /// <c>--experimental-gba</c>; it is a default core now.
    /// </summary>
    public static EmulatorFactory WithExperimental => Default;
}