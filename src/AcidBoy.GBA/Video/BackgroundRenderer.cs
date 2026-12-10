using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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
/// <para>
/// VRAM and palette RAM are read through <see cref="Unsafe"/> without bounds checks; each read says why its index is
/// in range (VRAM is 0x18000 bytes, palette RAM 0x400). Halfwords are read in the host's byte order, which is little
/// endian on every platform the apps run on, as on the GBA.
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

        // Map entries: rowBase + 62 + 0x800 is at most 0xF800 + 0x7C0 + 0x1000 + 0x83E, inside VRAM.
        ref byte vram = ref MemoryMarshal.GetArrayDataReference(_vram);
        ref ushort color = ref MemoryMarshal.GetArrayDataReference(output.Color);
        int sx = _regs.BgHofs[bg] & widthMask;
        int x = 0;

        // A tile cut by the left edge is decoded aside and its visible part copied; whole tiles go straight into the
        // line; then the tile cut by the right edge.
        int fine = sx & 7;
        if (fine != 0)
        {
            ref ushort pixels = ref MemoryMarshal.GetArrayDataReference(_tileRow);
            DecodeTextRow(ReadHalf(ref vram, TextEntry(rowBase, sx)), charBase, tileRow, colors256, ref pixels);
            x = 8 - fine;
            for (int i = 0; i < x; i++) Unsafe.Add(ref color, i) = Unsafe.Add(ref pixels, fine + i);
            sx = (sx + x) & widthMask;
        }
        for (; x <= Lcd.Width - 8; x += 8, sx = (sx + 8) & widthMask)
            DecodeTextRow(ReadHalf(ref vram, TextEntry(rowBase, sx)), charBase, tileRow, colors256, ref Unsafe.Add(ref color, x));
        if (x < Lcd.Width)
        {
            ref ushort pixels = ref MemoryMarshal.GetArrayDataReference(_tileRow);
            DecodeTextRow(ReadHalf(ref vram, TextEntry(rowBase, sx)), charBase, tileRow, colors256, ref pixels);
            for (int i = 0; x + i < Lcd.Width; i++) Unsafe.Add(ref color, x + i) = Unsafe.Add(ref pixels, i);
        }

        if (mosaic) ApplyHorizontalMosaic(output.Color);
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
        // With px and py in [0, size): map bytes up to 0xF800 + 0x3FFF, tile bytes up to 0xC000 + 255 * 64 + 63, so
        // OBJ VRAM is out of reach here; palette indexes are 0-255.
        ref byte vram = ref MemoryMarshal.GetArrayDataReference(_vram);
        ref byte map = ref Unsafe.Add(ref vram, screenBase);
        ref byte tiles = ref Unsafe.Add(ref vram, charBase);
        ref ushort palette = ref Unsafe.As<byte, ushort>(ref MemoryMarshal.GetArrayDataReference(_palette));
        ref ushort color = ref MemoryMarshal.GetArrayDataReference(output.Color);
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
                Unsafe.Add(ref color, x) = BgLine.Transparent;
                continue;
            }
            int tile = Unsafe.Add(ref map, ((py >> 3) << tilesShift) + (px >> 3));
            int index = Unsafe.Add(ref tiles, tile * 64 + (py & 7) * 8 + (px & 7));
            Unsafe.Add(ref color, x) = index == 0 ? BgLine.Transparent : (ushort)(Unsafe.Add(ref palette, index) & 0x7FFF);
        }

        if (mosaic) ApplyHorizontalMosaic(output.Color);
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

    /// <summary>
    /// One bitmap row, unscaled. Rows end at most at 0xA000 + 0x9600 bytes (mode 4) or 0x12C00 bytes (modes 3 and 5,
    /// 0xA000 + 0xA000 for mode 5's second page): inside VRAM. Widths are multiples of 8.
    /// </summary>
    private void CopyBitmapRow(int mode, int page, int row, int width, int height, ushort[] color)
    {
        if ((uint)row >= (uint)height)
        {
            Array.Fill(color, BgLine.Transparent);
            return;
        }
        ref byte vram = ref MemoryMarshal.GetArrayDataReference(_vram);
        ref ushort dst = ref MemoryMarshal.GetArrayDataReference(color);
        if (mode == 4)
        {
            ref byte src = ref Unsafe.Add(ref vram, page + row * width);
            ref ushort palette = ref Unsafe.As<byte, ushort>(ref MemoryMarshal.GetArrayDataReference(_palette));
            for (int x = 0; x < width; x += 8)
            {
                ulong indexes = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, x));
                if (indexes == 0)
                {
                    FillTransparent(ref Unsafe.Add(ref dst, x));
                    continue;
                }
                for (int i = 0; i < 8; i++, indexes >>= 8)
                {
                    int index = (int)(indexes & 0xFF);
                    Unsafe.Add(ref dst, x + i) = index == 0 ? BgLine.Transparent : (ushort)(Unsafe.Add(ref palette, index) & 0x7FFF);
                }
            }
        }
        else
        {
            // Four direct colors per word, bit 15 cleared in each.
            ref ulong src = ref Unsafe.As<byte, ulong>(ref Unsafe.Add(ref vram, page + row * width * 2));
            ref ulong words = ref Unsafe.As<ushort, ulong>(ref dst);
            for (int i = 0; i < width / 4; i++)
                Unsafe.WriteUnaligned(ref Unsafe.As<ulong, byte>(ref Unsafe.Add(ref words, i)),
                    Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ulong, byte>(ref Unsafe.Add(ref src, i))) & 0x7FFF_7FFF_7FFF_7FFFUL);
        }
        if (width < Lcd.Width) Array.Fill(color, BgLine.Transparent, width, Lcd.Width - width);
    }

    /// <summary>The VRAM offset of the map entry for column <paramref name="sx"/> (0-511) of a text map row.</summary>
    private static int TextEntry(int rowBase, int sx) => rowBase + ((sx >> 3) & 31) * 2 + (sx >= 256 ? 0x800 : 0);

    private static ushort ReadHalf(ref byte memory, int at) => Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref memory, at));

    /// <summary>
    /// Decodes one 8-pixel row of the tile a text map entry names (GBATEK "LCD VRAM Character Data": 4bpp rows are 4
    /// bytes, low nibble first; 8bpp rows are 8 bytes), flipped as the entry says, into the 8 colors at
    /// <paramref name="pixels"/>. A row with no opaque pixel is filled with <see cref="BgLine.Transparent"/> at once.
    /// </summary>
    private void DecodeTextRow(ushort entry, int charBase, int tileRow, bool colors256, ref ushort pixels)
    {
        int tile = entry & 0x3FF;
        int row = (entry & 0x800) != 0 ? 7 - tileRow : tileRow;
        int flip = (entry & 0x400) != 0 ? 7 : 0; // pixel i lands at i ^ 7 when flipped horizontally
        ref byte vram = ref MemoryMarshal.GetArrayDataReference(_vram);
        ref ushort palette = ref Unsafe.As<byte, ushort>(ref MemoryMarshal.GetArrayDataReference(_palette));
        if (colors256)
        {
            int at = charBase + tile * 64 + row * 8;
            // at + 7 < BgVramEnd once checked; palette indexes are 0-255.
            ulong data = at < BgVramEnd ? Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref vram, at)) : 0;
            if (data == 0)
            {
                FillTransparent(ref pixels);
                return;
            }
            for (int i = 0; i < 8; i++, data >>= 8)
            {
                int index = (int)(data & 0xFF);
                Unsafe.Add(ref pixels, i ^ flip) = index == 0
                    ? BgLine.Transparent
                    : (ushort)(Unsafe.Add(ref palette, index) & 0x7FFF);
            }
        }
        else
        {
            int at = charBase + tile * 32 + row * 4;
            // at + 3 < BgVramEnd once checked; bank + index is at most 0xF0 + 15.
            uint data = at < BgVramEnd ? Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref vram, at)) : 0;
            if (data == 0)
            {
                FillTransparent(ref pixels);
                return;
            }
            int bank = (entry >> 8) & 0xF0; // palette bank (bits 12-15) times 16
            for (int i = 0; i < 8; i++, data >>= 4)
            {
                int index = (int)(data & 0xF);
                Unsafe.Add(ref pixels, i ^ flip) = index == 0
                    ? BgLine.Transparent
                    : (ushort)(Unsafe.Add(ref palette, bank + index) & 0x7FFF);
            }
        }
    }

    /// <summary>Eight transparent pixels, as two 64-bit stores.</summary>
    private static void FillTransparent(ref ushort pixels)
    {
        const ulong Four = 0x8000_8000_8000_8000UL;
        Unsafe.WriteUnaligned(ref Unsafe.As<ushort, byte>(ref pixels), Four);
        Unsafe.WriteUnaligned(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref pixels, 4)), Four);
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
