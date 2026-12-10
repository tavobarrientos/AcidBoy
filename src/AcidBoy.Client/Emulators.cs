using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GBA;

namespace AcidBoy.Client;

/// <summary>The cores the apps know, composed here because the facade can't reference them.</summary>
public static class Emulators
{
    /// <summary>A factory with every core, tried in order.</summary>
    public static EmulatorFactory Default { get; } = new(new GameBoyCore());

    /// <summary>
    /// <see cref="Default"/> plus the cores still in development: today the Game Boy Advance core, which runs test
    /// ROMs but no games yet (no tile video, audio or saves). For development only, through the desktop's
    /// <c>--experimental-gba</c>; it joins <see cref="Default"/> once the GBA core plays games.
    /// </summary>
    public static EmulatorFactory WithExperimental { get; } = new(new GameBoyCore(), new GbaCore());
}
