namespace AcidBoy.Core;

/// <summary>
/// Color helpers shared by every video path (DMG shades, CGB palettes, SGB palettes and borders).
/// Output pixels are packed as 0xAABBGGRR, i.e. RGBA byte order in memory on little-endian machines.
/// </summary>
public static class ColorConversion
{
    public static uint Rgb(int r, int g, int b) => 0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | (uint)r;

    /// <summary>Converts a 15-bit BGR555 color (as used by the CGB and the SNES) to RGBA.</summary>
    public static uint Rgb555ToRgba(int rgb555)
    {
        int r = rgb555 & 0x1F;
        int g = (rgb555 >> 5) & 0x1F;
        int b = (rgb555 >> 10) & 0x1F;
        return Rgb((r << 3) | (r >> 2), (g << 3) | (g >> 2), (b << 3) | (b >> 2));
    }
}
