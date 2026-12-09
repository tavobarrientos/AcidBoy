using AcidBoy.Core;
using AcidBoy.GB;

namespace AcidBoy.Client;

/// <summary>The cores the apps know, composed here because the facade can't reference them.</summary>
public static class Emulators
{
    /// <summary>A factory with every core, tried in order.</summary>
    public static EmulatorFactory Default { get; } = new(new GameBoyCore());
}
