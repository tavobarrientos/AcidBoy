namespace AcidBoy.GBA.Video;

/// <summary>
/// Picks each pixel's layer and applies windows and color effects. GBATEK "LCD I/O Window Feature" and "LCD I/O
/// Color Special Effects". CONTRACT (phase 4, T0): agent C fills in windows, blending and brightness; the stub
/// shows the frontmost enabled layer by priority.
/// </summary>
public sealed class Compositor
{
    private readonly VideoRegisters _regs;
    private readonly byte[] _palette;

    public Compositor(VideoRegisters regs, byte[] palette)
    {
        _regs = regs;
        _palette = palette;
    }

    /// <summary>
    /// Writes one line of RGBA into <paramref name="row"/>. <paramref name="bgEnabled"/> has bit n set for each
    /// background drawn this line (the mode's backgrounds that DISPCNT enables), whose pixels are in
    /// <paramref name="bgs"/>[n]; <paramref name="objEnabled"/> says whether <paramref name="obj"/> holds sprites.
    /// </summary>
    public void Compose(int line, ushort dispCnt, int bgEnabled, BgLine[] bgs, bool objEnabled, ObjLine obj, Span<uint> row)
    {
        // TODO (C): windows (WIN0, WIN1, OBJ window, outside), alpha blending, brighten and darken.
        ushort backdrop = (ushort)(BackgroundRenderer.ReadHalf(_palette, 0) & 0x7FFF);
        for (int x = 0; x < row.Length; x++)
        {
            ushort color = backdrop;
            int best = 5;
            if (objEnabled && obj.Color[x] != BgLine.Transparent)
            {
                color = obj.Color[x];
                best = obj.Priority[x];
            }
            for (int bg = 0; bg < 4; bg++)
            {
                if ((bgEnabled & (1 << bg)) == 0) continue;
                ushort c = bgs[bg].Color[x];
                if (c == BgLine.Transparent) continue;
                int priority = _regs.BgCnt[bg] & 3;
                if (priority < best)
                {
                    best = priority;
                    color = c;
                }
            }
            row[x] = Lcd.Color(color);
        }
    }
}
