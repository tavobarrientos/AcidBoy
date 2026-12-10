using System.Buffers.Binary;

namespace AcidBoy.GBA.Video;

/// <summary>
/// Draws one background's scanline into a <see cref="BgLine"/>. GBATEK "LCD I/O BG Control", "LCD VRAM BG Screen
/// Data Format (BG Map)", "LCD VRAM Character Data", "LCD I/O BG Rotation/Scaling", "LCD VRAM Bitmap BG Modes" and
/// "LCD I/O Mosaic Function". Priority is the compositor's job: this only fills the line, with
/// <see cref="BgLine.Transparent"/> where the background has no pixel.
/// <para>
/// Text backgrounds decode each tile row once for its 8 pixels; affine backgrounds and transformed bitmaps step the
/// sample point by PA/PC per pixel. Horizontal mosaic is a pass over the finished line; vertical mosaic picks the
/// line (text) or backs the reference point up to the mosaic block's first line (affine and bitmap). Nothing
/// allocates.
/// </para>
/// </summary>
public sealed class BackgroundRenderer
{
    private const ushort FrameSelect = 0x0010;
    private const ushort MosaicEnable = 0x0040, Colors256 = 0x0080, Wraparound = 0x2000;

    /// <summary>In the tile modes, VRAM from 0x10000 holds OBJ tiles, which backgrounds can't read (GBATEK "LCD VRAM Overview").</summary>
    private const int BgVramEnd = 0x10000;

    private readonly VideoRegisters _regs;
    private readonly byte[] _vram;
    private readonly byte[] _palette;
    private readonly ushort[] _tileRow = new ushort[8];

    public BackgroundRenderer(VideoRegisters regs, byte[] vram, byte[] palette)
    {
        _regs = regs;
        _vram = vram;
        _palette = palette;
    }

    /// <summary>A text (regular) background, BG0-3 in mode 0, BG0-1 in modes 1 and 2.</summary>
    public void RenderText(int bg, int line, BgLine output)
    {
        ushort cnt = _regs.BgCnt[bg];
        bool mosaic = (cnt & MosaicEnable) != 0;
        int size = cnt >> 14;
        int widthMask = (size & 1) != 0 ? 511 : 255;
        int heightMask = (size & 2) != 0 ? 511 : 255;
        int charBase = ((cnt >> 2) & 3) * 0x4000;
        bool colors256 = (cnt & Colors256) != 0;

        // GBATEK "LCD VRAM BG Screen Data Format": a map is 32x32-entry screen blocks of 2 KB, side by side for 512
        // wide (size 1, 3) and stacked for 512 high (size 2: block 1 below block 0; size 3: blocks 2 and 3 below).
        int y = ((mosaic ? MosaicLine(line) : line) + _regs.BgVofs[bg]) & heightMask;
        int rowBase = ((cnt >> 8) & 0x1F) * 0x800 + ((y >> 3) & 31) * 64;
        if (y >= 256) rowBase += size == 3 ? 0x1000 : 0x800;
        int tileRow = y & 7;

        var color = output.Color;
        var pixels = _tileRow;
        int sx = _regs.BgHofs[bg] & widthMask;
        int x = 0;
        while (x < Lcd.Width)
        {
            int at = rowBase + ((sx >> 3) & 31) * 2 + (sx >= 256 ? 0x800 : 0);
            DecodeTextRow(ReadHalf(_vram, at), charBase, tileRow, colors256, pixels);
            int fine = sx & 7;
            int count = Math.Min(8 - fine, Lcd.Width - x);
            for (int i = 0; i < count; i++) color[x + i] = pixels[fine + i];
            x += count;
            sx = (sx + count) & widthMask;
        }

        if (mosaic) ApplyHorizontalMosaic(color);
    }

    /// <summary>An affine background (BG2 in modes 1 and 2, BG3 in mode 2), sampled from the internal reference point.</summary>
    public void RenderAffine(int bg, int line, BgLine output)
    {
        int i = bg - 2;
        ushort cnt = _regs.BgCnt[bg];
        bool mosaic = (cnt & MosaicEnable) != 0;
        int sizeBits = cnt >> 14;
        int size = 128 << sizeBits, mask = size - 1;
        int tilesShift = 4 + sizeBits; // log2 of the map's width in tiles
        bool wrap = (cnt & Wraparound) != 0;
        int charBase = ((cnt >> 2) & 3) * 0x4000;
        int screenBase = ((cnt >> 8) & 0x1F) * 0x800;
        Reference(i, mosaic, line, out int rx, out int ry);
        int pa = _regs.Pa[i], pc = _regs.Pc[i];

        // GBATEK "LCD VRAM BG Screen Data Format": affine maps are one byte per tile, tiles always 256 colors.
        // charBase + 255 * 64 + 63 stays below 0x10000, so OBJ VRAM is out of reach here.
        var color = output.Color;
        for (int x = 0; x < Lcd.Width; x++, rx += pa, ry += pc)
        {
            int px = rx >> 8, py = ry >> 8;
            if (wrap)
            {
                px &= mask;
                py &= mask;
            }
            else if ((uint)px >= (uint)size || (uint)py >= (uint)size)
            {
                color[x] = BgLine.Transparent;
                continue;
            }
            int tile = _vram[screenBase + ((py >> 3) << tilesShift) + (px >> 3)];
            int index = _vram[charBase + tile * 64 + (py & 7) * 8 + (px & 7)];
            color[x] = index == 0 ? BgLine.Transparent : PaletteColor(index);
        }

        if (mosaic) ApplyHorizontalMosaic(color);
    }

    /// <summary>
    /// BG2 in the bitmap modes 3, 4 and 5, sampled through BG2's affine transform as hardware does. With the
    /// identity transform (and any whole-pixel reference row) each line is a straight copy of a bitmap row.
    /// </summary>
    public void RenderBitmap(int mode, ushort dispCnt, int line, BgLine output)
    {
        if (mode is < 3 or > 5)
        {
            output.Clear();
            return;
        }

        bool mosaic = (_regs.BgCnt[2] & MosaicEnable) != 0;
        Reference(0, mosaic, line, out int rx, out int ry);
        int pa = _regs.Pa[0], pc = _regs.Pc[0];
        int width = mode == 5 ? 160 : Lcd.Width, height = mode == 5 ? 128 : Lcd.Height;
        int page = mode != 3 && (dispCnt & FrameSelect) != 0 ? 0xA000 : 0;
        var color = output.Color;

        if (pa == 0x100 && pc == 0 && rx == 0 && (ry & 0xFF) == 0)
            CopyBitmapRow(mode, page, ry >> 8, width, height, color);
        else
        {
            for (int x = 0; x < Lcd.Width; x++, rx += pa, ry += pc)
            {
                int px = rx >> 8, py = ry >> 8;
                if ((uint)px >= (uint)width || (uint)py >= (uint)height)
                    color[x] = BgLine.Transparent;
                else if (mode == 4)
                {
                    int index = _vram[page + py * width + px];
                    color[x] = index == 0 ? BgLine.Transparent : PaletteColor(index);
                }
                else
                    color[x] = (ushort)(ReadHalf(_vram, page + (py * width + px) * 2) & 0x7FFF);
            }
        }

        if (mosaic) ApplyHorizontalMosaic(color);
    }

    internal static ushort ReadHalf(byte[] memory, int at) => (ushort)(memory[at] | (memory[at + 1] << 8));

    private void CopyBitmapRow(int mode, int page, int row, int width, int height, ushort[] color)
    {
        if ((uint)row >= (uint)height)
        {
            Array.Fill(color, BgLine.Transparent);
            return;
        }
        if (mode == 4)
        {
            int at = page + row * width;
            for (int x = 0; x < width; x++)
            {
                int index = _vram[at + x];
                color[x] = index == 0 ? BgLine.Transparent : PaletteColor(index);
            }
        }
        else
        {
            int at = page + row * width * 2;
            for (int x = 0; x < width; x++, at += 2) color[x] = (ushort)(ReadHalf(_vram, at) & 0x7FFF);
        }
        if (width < Lcd.Width) Array.Fill(color, BgLine.Transparent, width, Lcd.Width - width);
    }

    /// <summary>
    /// Decodes one 8-pixel row of the tile a text map entry names (GBATEK "LCD VRAM Character Data": 4bpp rows are 4
    /// bytes, low nibble first; 8bpp rows are 8 bytes), flipped as the entry says.
    /// </summary>
    private void DecodeTextRow(ushort entry, int charBase, int tileRow, bool colors256, ushort[] pixels)
    {
        int tile = entry & 0x3FF;
        int row = (entry & 0x800) != 0 ? 7 - tileRow : tileRow;
        int flip = (entry & 0x400) != 0 ? 7 : 0; // pixel i lands at i ^ 7 when flipped horizontally
        if (colors256)
        {
            int at = charBase + tile * 64 + row * 8;
            if (at >= BgVramEnd)
            {
                Array.Fill(pixels, BgLine.Transparent);
                return;
            }
            for (int i = 0; i < 8; i++)
            {
                int index = _vram[at + i];
                pixels[i ^ flip] = index == 0 ? BgLine.Transparent : PaletteColor(index);
            }
        }
        else
        {
            int at = charBase + tile * 32 + row * 4;
            if (at >= BgVramEnd)
            {
                Array.Fill(pixels, BgLine.Transparent);
                return;
            }
            uint data = BinaryPrimitives.ReadUInt32LittleEndian(_vram.AsSpan(at, 4));
            int bank = (entry >> 8) & 0xF0; // palette bank (bits 12-15) times 16
            for (int i = 0; i < 8; i++, data >>= 4)
            {
                int index = (int)(data & 0xF);
                pixels[i ^ flip] = index == 0 ? BgLine.Transparent : PaletteColor(bank + index);
            }
        }
    }

    private ushort PaletteColor(int index) => (ushort)(ReadHalf(_palette, index * 2) & 0x7FFF);

    /// <summary>The first line of the vertical mosaic block <paramref name="line"/> is in (GBATEK "LCD I/O Mosaic Function").</summary>
    private int MosaicLine(int line) => line - line % (((_regs.Mosaic >> 4) & 0xF) + 1);

    /// <summary>
    /// The affine reference point for this line. With vertical mosaic it backs up to the block's first line, since
    /// the internal reference point has moved by PB/PD on every line since then.
    /// </summary>
    private void Reference(int i, bool mosaic, int line, out int rx, out int ry)
    {
        rx = _regs.InternalX[i];
        ry = _regs.InternalY[i];
        if (!mosaic) return;
        int back = line - MosaicLine(line);
        rx -= _regs.Pb[i] * back;
        ry -= _regs.Pd[i] * back;
    }

    /// <summary>Horizontal mosaic: each block of H pixels, from x = 0, repeats its first pixel.</summary>
    private void ApplyHorizontalMosaic(ushort[] color)
    {
        int size = (_regs.Mosaic & 0xF) + 1;
        if (size == 1) return;
        ushort held = 0;
        for (int x = 0, left = 0; x < color.Length; x++, left--)
        {
            if (left == 0)
            {
                held = color[x];
                left = size;
            }
            color[x] = held;
        }
    }
}
