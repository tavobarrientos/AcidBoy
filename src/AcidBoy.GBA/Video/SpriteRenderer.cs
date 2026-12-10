namespace AcidBoy.GBA.Video;

/// <summary>
/// Draws the sprites that cross one scanline into an <see cref="ObjLine"/>. GBATEK "LCD OBJ - Overview", "LCD OBJ -
/// OAM Attributes", "LCD OBJ - OAM Rotation/Scaling Parameters" and "LCD OBJ - VRAM Character (Tile) Mapping".
/// CONTRACT (phase 4, T0): agent B fills it in.
/// </summary>
public sealed class SpriteRenderer
{
    private readonly VideoRegisters _regs;
    private readonly byte[] _vram;
    private readonly byte[] _palette;
    private readonly byte[] _oam;

    public SpriteRenderer(VideoRegisters regs, byte[] vram, byte[] palette, byte[] oam)
    {
        _regs = regs;
        _vram = vram;
        _palette = palette;
        _oam = oam;
    }

    /// <summary>
    /// Fills <paramref name="output"/> for <paramref name="line"/>. Only called when DISPCNT enables OBJ (bit 12) or the
    /// OBJ window (bit 15); <paramref name="dispCnt"/> gives the mapping mode (bit 6), the bitmap-mode tile limit and
    /// "H-Blank Interval Free" (bit 5).
    /// </summary>
    public void Render(int line, ushort dispCnt, ObjLine output)
    {
        output.Clear(); // TODO (B)
    }
}
