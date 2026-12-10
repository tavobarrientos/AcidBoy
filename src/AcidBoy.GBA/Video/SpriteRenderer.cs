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

        for (int index = 0; index < 128; index++)
        {
            int at = index * 8;
            int attr0 = _oam[at] | (_oam[at + 1] << 8);
            bool affine = (attr0 & 0x0100) != 0;
            bool doubleSize = (attr0 & 0x0200) != 0;
            if (!affine && doubleSize) continue; // disabled
            int mode = (attr0 >> 10) & 3;
            int shape = attr0 >> 14;
            if (mode == 3 || shape == 3) continue; // prohibited

            int attr1 = _oam[at + 2] | (_oam[at + 3] << 8);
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

            int attr2 = _oam[at + 4] | (_oam[at + 5] << 8);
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
                DecodeRow(row, width, tile, tileStep, rowStride, eightBpp);
                DrawRegular(in sprite, x, width, (attr1 & 0x1000) != 0);
            }
        }
    }

    /// <summary>Decodes sprite row <paramref name="row"/> into <see cref="_row"/>, eight pixels per tile.</summary>
    private void DecodeRow(int row, int width, int tile, int tileStep, int rowStride, bool eightBpp)
    {
        int tileRow = tile + (row >> 3) * rowStride;
        int fine = row & 7;
        for (int tx = 0, px = 0; px < width; tx++, px += 8)
        {
            int address = ((tileRow + tx * tileStep) & 0x3FF) * 32;
            if (eightBpp)
            {
                address += fine * 8;
                for (int i = 0; i < 8; i++)
                    _row[px + i] = _vram[ObjVramBase + ((address + i) & ObjVramMask)];
            }
            else
            {
                address = ObjVramBase + ((address + fine * 4) & ObjVramMask);
                for (int i = 0; i < 4; i++)
                {
                    byte pair = _vram[address + i];
                    _row[px + 2 * i] = (byte)(pair & 0xF);
                    _row[px + 2 * i + 1] = (byte)(pair >> 4);
                }
            }
        }
    }

    private void DrawRegular(in SpriteLine sprite, int x, int width, bool hFlip)
    {
        for (int sx = sprite.Start; sx < sprite.End; sx++)
        {
            int local = sprite.Sample(sx, x);
            if (hFlip) local = width - 1 - local;
            int color = _row[local];
            if (color != 0) Plot(in sprite, sx, color);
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
