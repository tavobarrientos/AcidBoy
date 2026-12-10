namespace AcidBoy.GBA.Video;

/// <summary>
/// Draws one background's scanline into a <see cref="BgLine"/>. GBATEK "LCD VRAM Overview", "LCD VRAM BG Screen
/// Data Format (BG Map)", "LCD VRAM Character Data" and "LCD VRAM Bitmap BG Modes". CONTRACT (phase 4, T0): agent A
/// fills in the text and affine modes and mosaic; the bitmap modes are the phase-3 renderer moved here.
/// </summary>
public sealed class BackgroundRenderer
{
    private const ushort FrameSelect = 0x0010;

    private readonly VideoRegisters _regs;
    private readonly byte[] _vram;
    private readonly byte[] _palette;

    public BackgroundRenderer(VideoRegisters regs, byte[] vram, byte[] palette)
    {
        _regs = regs;
        _vram = vram;
        _palette = palette;
    }

    /// <summary>A text (regular) background, BG0-3 in mode 0, BG0-1 in modes 1 and 2.</summary>
    public void RenderText(int bg, int line, BgLine output)
    {
        output.Clear(); // TODO (A): tiles, maps, scrolling, mosaic
    }

    /// <summary>An affine background (BG2 in modes 1 and 2, BG3 in mode 2), sampled from the internal reference point.</summary>
    public void RenderAffine(int bg, int line, BgLine output)
    {
        output.Clear(); // TODO (A): affine maps, wraparound, mosaic
    }

    /// <summary>BG2 in the bitmap modes 3, 4 and 5.</summary>
    public void RenderBitmap(int mode, ushort dispCnt, int line, BgLine output)
    {
        // TODO (A): sample through the BG2 affine transform, as hardware does, and apply mosaic.
        var color = output.Color;
        switch (mode)
        {
            case 3:
            {
                int at = line * Lcd.Width * 2;
                for (int x = 0; x < Lcd.Width; x++, at += 2) color[x] = (ushort)(ReadHalf(_vram, at) & 0x7FFF);
                break;
            }
            case 4:
            {
                int at = ((dispCnt & FrameSelect) != 0 ? 0xA000 : 0) + line * Lcd.Width;
                for (int x = 0; x < Lcd.Width; x++)
                {
                    int index = _vram[at + x];
                    color[x] = index == 0 ? BgLine.Transparent : (ushort)(ReadHalf(_palette, index * 2) & 0x7FFF);
                }
                break;
            }
            case 5:
            {
                const int width5 = 160, height5 = 128;
                output.Clear();
                if (line >= height5) break;
                int at = ((dispCnt & FrameSelect) != 0 ? 0xA000 : 0) + line * width5 * 2;
                for (int x = 0; x < width5; x++, at += 2) color[x] = (ushort)(ReadHalf(_vram, at) & 0x7FFF);
                break;
            }
            default:
                output.Clear();
                break;
        }
    }

    internal static ushort ReadHalf(byte[] memory, int at) => (ushort)(memory[at] | (memory[at + 1] << 8));
}
