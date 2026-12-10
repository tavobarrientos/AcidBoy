namespace AcidBoy.Core;

/// <summary>The settings an <see cref="IEmulatorCore"/> builds an emulator with; each core ignores what doesn't apply.</summary>
public sealed record EmulatorOptions
{
    /// <summary>Samples per second the emulator's <see cref="IEmulator.Audio"/> produces.</summary>
    public int AudioSampleRate { get; init; } = 48000;

    /// <summary>"auto" to pick the console from the cartridge, or a model's short name such as "dmg" or "cgb".</summary>
    public string Model { get; init; } = "auto";

    /// <summary>On Super Game Boy models, draw the SNES border around the screen.</summary>
    public bool SgbBorder { get; init; } = true;

    /// <summary>The Game Boy Advance BIOS image to boot, or null to run without one.</summary>
    public string? GbaBiosPath { get; init; }
}
