using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AcidBoy.GBA.Video;

/// <summary>
/// Draws the sprites that cross one scanline into an <see cref="ObjLine"/>. GBATEK "LCD OBJ - Overview", "LCD OBJ -
/// OAM Attributes", "LCD OBJ - OAM Rotation/Scaling Parameters", "LCD OBJ - VRAM Character (Tile) Mapping" and
/// "LCD I/O Mosaic Function".
/// <para>
/// Sprites are visited in OAM order. A pixel takes the first opaque sprite with the lowest priority value, so ties go
/// to the lower OAM index; transparent texels never hide a sprite behind them. OBJ window sprites only set the window
/// mask. Each sprite on the line spends part of the line's rendering budget; once it is spent the rest are dropped.
/// </para>
/// <para>
/// OAM, VRAM and palette RAM are read through <see cref="Unsafe"/> without bounds checks, in the host's (little endian)
/// byte order; each read says why its index is in range. Screen columns stay in <c>[0, 240)</c>.
/// </para>
/// </summary>
public sealed class SpriteRenderer
{
    private const ushort ObjEnable = 0x1000, ObjWindowEnable = 0x8000, OneDimensional = 0x0040, HBlankFree = 0x0020;
    private const int ObjVramBase = 0x10000, ObjVramMask = 0x7FFF;
    private const int Budget = 1210, HBlankFreeBudget = 954;

    // GBATEK "OBJ Attribute 0/1": width and height by shape (rows: square, horizontal, vertical) and size.
    private static readonly byte[] Widths = [8, 16, 32, 64, 16, 32, 32, 64, 8, 8, 16, 32];
    private static readonly byte[] Heights = [8, 16, 32, 64, 8, 8, 16, 32, 16, 32, 32, 64];

    private readonly VideoRegisters _regs;
    private readonly byte[] _vram;
    private readonly byte[] _palette;
    private readonly byte[] _oam;

    /// <summary>One sprite row of palette indexes (0 = transparent), decoded a tile row at a time.</summary>
    private readonly byte[] _row = new byte[64];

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
        output.Clear();

        bool drawObj = (dispCnt & ObjEnable) != 0;
        bool drawWindow = (dispCnt & ObjWindowEnable) != 0;
        bool oneDimensional = (dispCnt & OneDimensional) != 0;
        bool bitmapMode = (dispCnt & 7) >= 3;
        int budget = (dispCnt & HBlankFree) != 0 ? HBlankFreeBudget : Budget;
        int cycles = 0;

        ushort mosaic = _regs.Mosaic;
        int mosaicH = ((mosaic >> 8) & 0xF) + 1;
        int mosaicV = ((mosaic >> 12) & 0xF) + 1;

        // OAM is 0x400 bytes: 128 entries of 8, attributes at 0, 2 and 4.
        ref ushort oam = ref Unsafe.As<byte, ushort>(ref MemoryMarshal.GetArrayDataReference(_oam));
        for (int index = 0; index < 128; index++)
        {
            int at = index * 4;
            int attr0 = Unsafe.Add(ref oam, at);
            // No sprite is drawn over more than 128 lines: most of those off this line go here.
            if (((line - attr0) & 0xFF) >= 128) continue;
            bool affine = (attr0 & 0x0100) != 0;
            bool doubleSize = (attr0 & 0x0200) != 0;
            if (!affine && doubleSize) continue; // disabled
            int mode = (attr0 >> 10) & 3;
            int shape = attr0 >> 14;
            if (mode == 3 || shape == 3) continue; // prohibited

            int attr1 = Unsafe.Add(ref oam, at + 1);
            int sizeIndex = shape * 4 + (attr1 >> 14);
            int width = Widths[sizeIndex], height = Heights[sizeIndex];
            int drawnWidth = doubleSize ? width * 2 : width;
            int drawnHeight = doubleSize ? height * 2 : height;

            int row = (line - (attr0 & 0xFF)) & 0xFF; // Y wraps at 256
            if (row >= drawnHeight) continue;

            // GBATEK "LCD OBJ - Overview": the per-line budget of OBJ rendering cycles.
            cycles += affine ? 10 + 2 * drawnWidth : width;
            if (cycles > budget) break;

            if (mode == 2 ? !drawWindow : !drawObj) continue;

            int attr2 = Unsafe.Add(ref oam, at + 2);
            int tile = attr2 & 0x3FF;
            if (bitmapMode && tile < 512) continue; // the bitmap overlaps OBJ tiles 0-511

            int x = attr1 & 0x1FF;
            if (x >= 256) x -= 512;
            int start = Math.Max(x, 0), end = Math.Min(x + drawnWidth, Lcd.Width);
            if (start >= end) continue;

            bool mosaicOn = (attr0 & 0x1000) != 0;
            if (mosaicOn) row = Math.Max(row - line % mosaicV, 0);

            bool eightBpp = (attr0 & 0x2000) != 0;
            int priority = (attr2 >> 10) & 3;
            int paletteBase = eightBpp ? 0x200 : 0x200 + ((attr2 >> 12) << 5);
            // GBATEK "LCD OBJ - VRAM Character (Tile) Mapping": 2D is 32 tiles per row; 8bpp tiles take two numbers.
            int tileStep = eightBpp ? 2 : 1;
            int rowStride = oneDimensional ? (width >> 3) * tileStep : 32;
            if (eightBpp && !oneDimensional) tile &= ~1;

            var sprite = new SpriteLine(output, mode, priority, paletteBase, mosaicOn ? mosaicH : 1, start, end);
            if (affine)
            {
                int matrix = ((attr1 >> 9) & 0x1F) * 32;
                DrawAffine(in sprite, x, row, width, height, drawnWidth, drawnHeight, matrix, tile, tileStep, rowStride,
                    eightBpp);
            }
            else
            {
                if ((attr1 & 0x2000) != 0) row = height - 1 - row;
                if (DecodeRow(row, width, tile, tileStep, rowStride, eightBpp))
                    DrawRegular(in sprite, x, width, (attr1 & 0x1000) != 0);
            }
        }
    }

    /// <summary>
    /// Decodes sprite row <paramref name="row"/> into <see cref="_row"/>, eight pixels per tile, a tile row per
    /// word. False when the row has no opaque pixel.
    /// </summary>
    private bool DecodeRow(int row, int width, int tile, int tileStep, int rowStride, bool eightBpp)
    {
        ref byte vram = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_vram), ObjVramBase);
        ref byte pixels = ref MemoryMarshal.GetArrayDataReference(_row);
        int tileRow = tile + (row >> 3) * rowStride;
        int fine = row & 7;
        ulong any = 0;
        for (int tx = 0, px = 0; px < width; tx++, px += 8) // width <= 64 = _row.Length
        {
            int address = ((tileRow + tx * tileStep) & 0x3FF) * 32;
            ulong data;
            if (eightBpp)
            {
                // A multiple of 8 below 0x8000 after the mask: the 8 bytes stay in OBJ VRAM.
                data = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref vram, (address + fine * 8) & ObjVramMask));
            }
            else
            {
                // A multiple of 4 below 0x8000 after the mask. Nibble k (low nibble first) goes to byte k.
                data = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref vram, (address + fine * 4) & ObjVramMask));
                data = (data | (data << 16)) & 0x0000_FFFF_0000_FFFFUL;
                data = (data | (data << 8)) & 0x00FF_00FF_00FF_00FFUL;
                data = (data | (data << 4)) & 0x0F0F_0F0F_0F0F_0F0FUL;
            }
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref pixels, px), data);
            any |= data;
        }
        return any != 0;
    }

    private void DrawRegular(in SpriteLine sprite, int x, int width, bool hFlip)
    {
        ref byte pixels = ref MemoryMarshal.GetArrayDataReference(_row);
        int start = sprite.Start, end = sprite.End;
        // Columns of the sprite: sx - x is in [0, width) for sx in [start, end), and so is width - 1 - (sx - x).
        int first = hFlip ? width - 1 + x : -x, step = hFlip ? -1 : 1;
        ObjLine output = sprite.Output;
        if (sprite.MosaicH != 1)
        {
            for (int sx = start; sx < end; sx++)
            {
                int local = sprite.Sample(sx, x);
                if (hFlip) local = width - 1 - local;
                int color = Unsafe.Add(ref pixels, local);
                if (color != 0) Plot(in sprite, sx, color);
            }
        }
        else if (sprite.Mode == 2)
        {
            bool[] window = output.Window;
            for (int sx = start; sx < end; sx++)
                if (Unsafe.Add(ref pixels, first + step * sx) != 0) window[sx] = true;
        }
        else
        {
            ref ushort palette = ref Unsafe.Add(ref Unsafe.As<byte, ushort>(ref MemoryMarshal.GetArrayDataReference(_palette)), sprite.PaletteBase >> 1);
            ref ushort outColor = ref MemoryMarshal.GetArrayDataReference(output.Color);
            ref byte outPriority = ref MemoryMarshal.GetArrayDataReference(output.Priority);
            ref byte outFlags = ref MemoryMarshal.GetArrayDataReference(output.Flags);
            int priority = sprite.Priority;
            byte flags = sprite.Mode == 1 ? ObjLine.SemiTransparent : (byte)0;
            for (int sx = start; sx < end; sx++)
            {
                int color = Unsafe.Add(ref pixels, first + step * sx);
                // An earlier sprite with priority <= this one is in front.
                if (color == 0 || priority >= Unsafe.Add(ref outPriority, sx)) continue;
                // PaletteBase / 2 + color is at most 0x100 + 0xF0 + 15 (4bpp) or 0x100 + 255 (8bpp): palette RAM has 0x200 halfwords.
                Unsafe.Add(ref outColor, sx) = (ushort)(Unsafe.Add(ref palette, color) & 0x7FFF);
                Unsafe.Add(ref outPriority, sx) = (byte)priority;
                Unsafe.Add(ref outFlags, sx) = flags;
            }
        }
    }

    /// <summary>
    /// GBATEK "LCD OBJ - OAM Rotation/Scaling Parameters": texels come from the matrix applied around the centre of
    /// the drawn area; anything outside the sprite is transparent.
    /// </summary>
    private void DrawAffine(in SpriteLine sprite, int x, int row, int width, int height, int drawnWidth, int drawnHeight,
        int matrix, int tile, int tileStep, int rowStride, bool eightBpp)
    {
        int pa = (short)(_oam[matrix + 6] | (_oam[matrix + 7] << 8));
        int pb = (short)(_oam[matrix + 14] | (_oam[matrix + 15] << 8));
        int pc = (short)(_oam[matrix + 22] | (_oam[matrix + 23] << 8));
        int pd = (short)(_oam[matrix + 30] | (_oam[matrix + 31] << 8));

        int dy = row - (drawnHeight >> 1);
        int halfDrawnWidth = drawnWidth >> 1;
        // Texture coordinates of the drawn area's column 0, in 8.8 fixed point around the sprite centre.
        int originX = pb * dy - pa * halfDrawnWidth + ((width >> 1) << 8);
        int originY = pd * dy - pc * halfDrawnWidth + ((height >> 1) << 8);

        for (int sx = sprite.Start; sx < sprite.End; sx++)
        {
            int dx = sprite.Sample(sx, x);
            int tx = (originX + pa * dx) >> 8;
            int ty = (originY + pc * dx) >> 8;
            if ((uint)tx >= (uint)width || (uint)ty >= (uint)height) continue;

            int number = (tile + (ty >> 3) * rowStride + (tx >> 3) * tileStep) & 0x3FF;
            int color;
            if (eightBpp)
            {
                color = _vram[ObjVramBase + ((number * 32 + (ty & 7) * 8 + (tx & 7)) & ObjVramMask)];
            }
            else
            {
                int pair = _vram[ObjVramBase + ((number * 32 + (ty & 7) * 4 + ((tx & 7) >> 1)) & ObjVramMask)];
                color = (tx & 1) != 0 ? pair >> 4 : pair & 0xF;
            }

            if (color != 0) Plot(in sprite, sx, color);
        }
    }

    private void Plot(in SpriteLine sprite, int sx, int color)
    {
        ObjLine output = sprite.Output;
        if (sprite.Mode == 2)
        {
            output.Window[sx] = true;
            return;
        }

        if (sprite.Priority >= output.Priority[sx]) return; // an earlier sprite with priority <= this one is in front
        int at = sprite.PaletteBase + color * 2;
        output.Color[sx] = (ushort)((_palette[at] | (_palette[at + 1] << 8)) & 0x7FFF);
        output.Priority[sx] = (byte)sprite.Priority;
        output.Flags[sx] = sprite.Mode == 1 ? ObjLine.SemiTransparent : (byte)0;
    }

    /// <summary>What one sprite draws on the current line, passed by reference to keep the draw loops lean.</summary>
    private readonly struct SpriteLine(ObjLine output, int mode, int priority, int paletteBase, int mosaicH, int start, int end)
    {
        public readonly ObjLine Output = output;
        public readonly int Mode = mode, Priority = priority, PaletteBase = paletteBase, MosaicH = mosaicH;
        public readonly int Start = start, End = end;

        /// <summary>
        /// The column of the drawn area that screen column <paramref name="sx"/> shows. With mosaic, the screen is cut
        /// into blocks <see cref="MosaicH"/> wide and each block repeats its first column (clamped to the sprite).
        /// </summary>
        public int Sample(int sx, int x) => MosaicH == 1 ? sx - x : Math.Max(sx - sx % MosaicH, x) - x;
    }
}
