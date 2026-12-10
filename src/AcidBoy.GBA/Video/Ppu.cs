namespace AcidBoy.GBA.Video;

/// <summary>
/// Draws one scanline: asks the background and sprite renderers for the layers DISPCNT's mode enables, then lets the
/// compositor combine them. Called by <see cref="Lcd"/> at each visible line's HBlank. Nothing allocates per line.
/// CONTRACT (phase 4, T0); agent C owns the orchestration.
/// </summary>
public sealed class Ppu
{
    private const ushort ForcedBlank = 0x0080, ObjEnable = 0x1000, ObjWindowEnable = 0x8000;

    private readonly BgLine[] _bgs = [new(), new(), new(), new()];
    private readonly ObjLine _obj = new();

    public Ppu(IoRegisters io, byte[] palette, byte[] vram, byte[] oam)
    {
        Registers = new VideoRegisters(io);
        Backgrounds = new BackgroundRenderer(Registers, vram, palette);
        Sprites = new SpriteRenderer(Registers, vram, palette, oam);
        Compositor = new Compositor(Registers, palette);
    }

    public VideoRegisters Registers { get; }
    public BackgroundRenderer Backgrounds { get; }
    public SpriteRenderer Sprites { get; }
    public Compositor Compositor { get; }

    /// <summary>Draws <paramref name="line"/> (0-159) into <paramref name="row"/>, then steps the affine reference points.</summary>
    public void RenderLine(int line, ushort dispCnt, Span<uint> row)
    {
        if ((dispCnt & ForcedBlank) != 0)
        {
            row.Fill(0xFFFF_FFFF);
            Registers.StepReferences();
            return;
        }

        int mode = dispCnt & 7;
        int bgEnabled = (dispCnt >> 8) & mode switch
        {
            0 => 0b1111,
            1 => 0b0111,
            2 => 0b1100,
            3 or 4 or 5 => 0b0100,
            _ => 0, // modes 6 and 7 are prohibited
        };
        for (int bg = 0; bg < 4; bg++)
        {
            if ((bgEnabled & (1 << bg)) == 0) continue;
            if (mode >= 3) Backgrounds.RenderBitmap(mode, dispCnt, line, _bgs[bg]);
            else if (mode == 0 || bg < 2) Backgrounds.RenderText(bg, line, _bgs[bg]);
            else Backgrounds.RenderAffine(bg, line, _bgs[bg]);
        }

        bool objEnabled = (dispCnt & (ObjEnable | ObjWindowEnable)) != 0;
        if (objEnabled) Sprites.Render(line, dispCnt, _obj);

        Compositor.Compose(line, dispCnt, bgEnabled, _bgs, objEnabled, _obj, row);
        Registers.StepReferences();
    }

    /// <summary>VBlank starts: the affine reference points reload.</summary>
    public void OnVBlank() => Registers.LatchReferences();
}
