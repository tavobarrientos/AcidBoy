using AcidBoy.Core;

namespace AcidBoy.Client;

/// <summary>Named DMG color schemes offered in the settings screen.</summary>
public static class DmgPalettes
{
    public static readonly (string Name, uint[] Colors)[] All =
    [
        ("Green", Ppu.GreenPalette),
        ("Gray", Ppu.GrayPalette),
        ("Pocket", [Ppu.Rgb(0xC4, 0xCF, 0xA1), Ppu.Rgb(0x8B, 0x95, 0x6D), Ppu.Rgb(0x4D, 0x53, 0x3C), Ppu.Rgb(0x1F, 0x1F, 0x1F)]),
        ("Light", [Ppu.Rgb(0xD8, 0xF8, 0xF0), Ppu.Rgb(0x6C, 0xC8, 0xB8), Ppu.Rgb(0x2C, 0x80, 0x78), Ppu.Rgb(0x0C, 0x30, 0x30)]),
    ];

    public static uint[] Get(string name) =>
        All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Colors ?? Ppu.GreenPalette;
}
