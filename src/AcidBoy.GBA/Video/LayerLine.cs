namespace AcidBoy.GBA.Video;

/// <summary>
/// One scanline of a background: 240 BGR555 colors, with <see cref="Transparent"/> (bit 15) marking pixels the
/// layer doesn't cover. CONTRACT (phase 4, T0).
/// </summary>
public sealed class BgLine
{
    public const ushort Transparent = 0x8000;

    public readonly ushort[] Color = new ushort[Lcd.Width];

    public void Clear() => Array.Fill(Color, Transparent);
}

/// <summary>
/// One scanline of sprites: the frontmost opaque sprite pixel's color (<see cref="BgLine.Transparent"/> where none),
/// its priority (0-3) and flags, and the OBJ window mask, which window-mode sprites set without drawing.
/// CONTRACT (phase 4, T0).
/// </summary>
public sealed class ObjLine
{
    /// <summary>The pixel comes from a semi-transparent sprite (mode 1): it always alpha blends when it can.</summary>
    public const byte SemiTransparent = 1;

    public readonly ushort[] Color = new ushort[Lcd.Width];
    public readonly byte[] Priority = new byte[Lcd.Width];
    public readonly byte[] Flags = new byte[Lcd.Width];
    public readonly bool[] Window = new bool[Lcd.Width];

    public void Clear()
    {
        Array.Fill(Color, BgLine.Transparent);
        Array.Fill(Priority, (byte)4);
        Array.Clear(Flags);
        Array.Clear(Window);
    }
}
