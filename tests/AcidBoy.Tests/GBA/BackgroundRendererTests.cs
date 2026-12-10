using AcidBoy.GBA;
using AcidBoy.GBA.Video;

namespace AcidBoy.Tests.GBA;

public class BackgroundRendererTests
{
    private const ushort T = BgLine.Transparent;

    private readonly IoRegisters _io = new();
    private readonly VideoRegisters _regs;
    private readonly byte[] _vram = new byte[0x18000];
    private readonly byte[] _palette = new byte[0x400];
    private readonly BackgroundRenderer _renderer;
    private readonly BgLine _line = new();

    public BackgroundRendererTests()
    {
        _regs = new VideoRegisters(_io);
        _renderer = new BackgroundRenderer(_regs, _vram, _palette);
        // Palette entry n holds color n + 0x100, with bit 15 set to check it's masked off.
        for (int n = 0; n < 256; n++) SetHalf(_palette, n * 2, (ushort)(0x8000 | (n + 0x100)));
    }

    private static ushort Color(int index) => (ushort)(index + 0x100);

    private static void SetHalf(byte[] memory, int at, ushort value)
    {
        memory[at] = (byte)value;
        memory[at + 1] = (byte)(value >> 8);
    }

    private void SetTile4(int charBase, int tile, Func<int, int, int> index)
    {
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
        {
            int at = charBase + tile * 32 + y * 4 + x / 2;
            int nibble = index(x, y) & 0xF;
            _vram[at] = (byte)(x % 2 == 0 ? (_vram[at] & 0xF0) | nibble : (_vram[at] & 0x0F) | (nibble << 4));
        }
    }

    private void SetTile8(int charBase, int tile, Func<int, int, int> index)
    {
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
            _vram[charBase + tile * 64 + y * 8 + x] = (byte)index(x, y);
    }

    /// <summary>A text map entry in screen block <paramref name="block"/> (2 KB each from the screen base).</summary>
    private void SetMap(int screenBase, int block, int tx, int ty, ushort entry) =>
        SetHalf(_vram, screenBase * 0x800 + block * 0x800 + (ty * 32 + tx) * 2, entry);

    private static ushort Cnt(int charBase = 0, int screenBase = 0, bool colors256 = false, int size = 0, bool mosaic = false, bool wrap = false) =>
        (ushort)((charBase << 2) | (mosaic ? 0x40 : 0) | (colors256 ? 0x80 : 0) | (screenBase << 8) | (wrap ? 0x2000 : 0) | (size << 14));

    private ushort[] Text(int bg, int line)
    {
        _renderer.RenderText(bg, line, _line);
        return _line.Color;
    }

    // Text backgrounds

    [Fact]
    public void Text_4bpp_Tile_Uses_The_Entry_Palette_Bank_And_Color_0_Is_Transparent()
    {
        SetTile4(0, 1, (x, _) => x); // pixel x has index x
        _regs.BgCnt[0] = Cnt(screenBase: 8);
        SetMap(8, 0, 0, 0, 0x3001); // tile 1, palette bank 3
        var c = Text(0, 0);
        Assert.Equal(T, c[0]);
        for (int x = 1; x < 8; x++) Assert.Equal(Color(0x30 + x), c[x]);
        Assert.Equal(T, c[8]); // map entry 0 is tile 0, all zero
    }

    [Fact]
    public void Text_8bpp_Tile_Ignores_The_Palette_Bank()
    {
        SetTile8(0x4000, 2, (x, y) => x == 0 ? 0 : 0x80 + y * 8 + x);
        _regs.BgCnt[1] = Cnt(charBase: 1, screenBase: 4, colors256: true);
        SetMap(4, 0, 1, 0, 0xF002);
        var c = Text(1, 3);
        Assert.Equal(T, c[8]);
        for (int x = 1; x < 8; x++) Assert.Equal(Color(0x80 + 24 + x), c[8 + x]);
    }

    [Fact]
    public void Text_Tiles_Flip_Horizontally_And_Vertically()
    {
        SetTile4(0, 1, (x, y) => y == 0 ? x + 1 : 15); // row 0 counts 1-8 (8 wraps to 8), other rows 15
        _regs.BgCnt[0] = Cnt(screenBase: 2);
        SetMap(2, 0, 0, 0, 0x0401); // H flip
        SetMap(2, 0, 1, 0, 0x0801); // V flip
        SetMap(2, 0, 2, 0, 0x0C01); // both

        var row0 = (ushort[])Text(0, 0).Clone();
        var row7 = Text(0, 7);
        for (int x = 0; x < 8; x++)
        {
            Assert.Equal(Color(8 - x), row0[x]);   // H flip: row 0 reversed
            Assert.Equal(Color(15), row0[8 + x]);  // V flip: row 0 shows row 7
            Assert.Equal(Color(x + 1), row7[8 + x]); // V flip: row 7 shows row 0
            Assert.Equal(Color(8 - x), row7[16 + x]); // both: row 7 shows row 0 reversed
        }
    }

    [Fact]
    public void Text_Fine_Scroll_Clips_The_First_And_Last_Tiles()
    {
        SetTile4(0, 1, (x, _) => x + 1);
        _regs.BgCnt[0] = Cnt(screenBase: 2);
        for (int tx = 0; tx < 32; tx++) SetMap(2, 0, tx, 0, (ushort)(tx % 2 == 0 ? 0x0001 : 0x0401));
        _regs.BgHofs[0] = 3;
        var c = Text(0, 0);
        Assert.Equal(Color(4), c[0]);       // tile 0 from pixel 3
        Assert.Equal(Color(8), c[4]);
        Assert.Equal(Color(8), c[5]);       // tile 1 (flipped) starts at x = 5
        Assert.Equal(Color(1), c[12]);
        Assert.Equal(Color(1), c[13]);      // tile 2 again
        // Screen x 239 is map x 242: tile 30 (not flipped), pixel 2.
        Assert.Equal(Color(3), c[239]);
    }

    [Fact]
    public void Text_Vertical_Scroll_Moves_Rows_And_Wraps_At_256()
    {
        SetTile4(0, 1, (_, y) => y + 1);
        _regs.BgCnt[0] = Cnt(screenBase: 2);
        SetMap(2, 0, 0, 31, 0x0001); // the bottom tile row of the 256-pixel map
        _regs.BgVofs[0] = 250;
        Assert.Equal(Color(3), Text(0, 0)[0]); // map y 250 = tile row 31, pixel row 2
        _regs.BgVofs[0] = 260;
        Assert.Equal(T, Text(0, 0)[0]);        // map y 260 & 255 = 4: tile row 0, empty
        Assert.Equal(Color(3), Text(0, 246)[0]); // (246 + 260) & 255 = 250
    }

    [Theory]
    [InlineData(0, 256, 0, 0)] // 256x256: x 256 wraps to block 0
    [InlineData(1, 256, 0, 1)] // 512x256: block 1 to the right
    [InlineData(1, 0, 256, 0)] // 512x256: y 256 wraps to block 0
    [InlineData(2, 0, 256, 1)] // 256x512: block 1 below
    [InlineData(2, 256, 0, 0)] // 256x512: x 256 wraps
    [InlineData(3, 256, 0, 1)] // 512x512: blocks 0 1 / 2 3
    [InlineData(3, 0, 256, 2)]
    [InlineData(3, 256, 256, 3)]
    public void Text_Sizes_Lay_Out_Screen_Blocks(int size, int hofs, int vofs, int block)
    {
        for (int b = 0; b < 4; b++)
        {
            SetTile4(0, b + 1, (_, _) => b + 1);
            SetMap(8, b, 0, 0, (ushort)(b + 1));
        }
        _regs.BgCnt[2] = Cnt(screenBase: 8, size: size);
        _regs.BgHofs[2] = (ushort)hofs;
        _regs.BgVofs[2] = (ushort)vofs;
        Assert.Equal(Color(block + 1), Text(2, 0)[0]);
    }

    [Fact]
    public void Text_512_Wide_Map_Wraps_At_512()
    {
        SetTile4(0, 1, (_, _) => 1);
        SetTile4(0, 2, (_, _) => 2);
        _regs.BgCnt[0] = Cnt(screenBase: 8, size: 1);
        SetMap(8, 1, 31, 0, 2);   // map x 504-511
        SetMap(8, 0, 0, 0, 1);    // map x 0-7
        _regs.BgHofs[0] = 504;
        var c = Text(0, 0);
        Assert.Equal(Color(2), c[7]);
        Assert.Equal(Color(1), c[8]);
    }

    [Fact]
    public void Text_Tiles_In_Obj_Vram_Are_Transparent()
    {
        _regs.BgCnt[0] = Cnt(charBase: 3, screenBase: 0);
        SetTile4(0xC000, 511, (_, _) => 5); // the last 4bpp tile below 0x10000
        SetTile4(0xC000, 512, (_, _) => 6); // 0x10000: OBJ VRAM
        SetMap(0, 0, 0, 0, 511);
        SetMap(0, 0, 1, 0, 512);
        var c = Text(0, 0);
        Assert.Equal(Color(5), c[0]);
        Assert.Equal(T, c[8]);

        _regs.BgCnt[0] = Cnt(charBase: 3, screenBase: 0, colors256: true);
        SetTile8(0xC000, 255, (_, _) => 7);
        SetMap(0, 0, 0, 0, 255);
        SetMap(0, 0, 1, 0, 256); // 0xC000 + 256 * 64 = 0x10000
        c = Text(0, 0);
        Assert.Equal(Color(7), c[0]);
        Assert.Equal(T, c[8]);
    }

    [Fact]
    public void Text_Horizontal_Mosaic_Repeats_Each_Blocks_First_Pixel()
    {
        SetTile4(0, 1, (x, _) => x + 1);
        _regs.BgCnt[0] = Cnt(screenBase: 2, mosaic: true);
        for (int tx = 0; tx < 32; tx++) SetMap(2, 0, tx, 0, 1);
        _regs.Mosaic = 0x0002; // H size 3
        var c = Text(0, 0);
        ushort[] expected = [Color(1), Color(1), Color(1), Color(4), Color(4), Color(4), Color(7), Color(7), Color(7), Color(2)];
        Assert.Equal(expected, c[..10]);
        Assert.Equal(Color(((237 & 7) + 1)), c[239]); // the block starting at 237
    }

    [Fact]
    public void Text_Vertical_Mosaic_Repeats_Each_Blocks_First_Line_And_Needs_The_Enable_Bit()
    {
        SetTile4(0, 1, (_, y) => y + 1);
        _regs.BgCnt[0] = Cnt(screenBase: 2, mosaic: true);
        SetMap(2, 0, 0, 0, 1);
        _regs.Mosaic = 0x0030; // V size 4
        Assert.Equal(Color(1), Text(0, 3)[0]);
        Assert.Equal(Color(5), Text(0, 6)[0]);
        _regs.BgCnt[0] = Cnt(screenBase: 2);
        Assert.Equal(Color(7), Text(0, 6)[0]);
    }

    // Affine backgrounds

    private void SetAffine(int i, int pa, int pb, int pc, int pd, int x, int y)
    {
        _regs.Pa[i] = (short)pa;
        _regs.Pb[i] = (short)pb;
        _regs.Pc[i] = (short)pc;
        _regs.Pd[i] = (short)pd;
        _regs.InternalX[i] = x;
        _regs.InternalY[i] = y;
    }

    private ushort[] Affine(int bg, int line)
    {
        _renderer.RenderAffine(bg, line, _line);
        return _line.Color;
    }

    [Fact]
    public void Affine_Identity_Draws_8bpp_Tiles_From_One_Byte_Map_Entries()
    {
        SetTile8(0x4000, 3, (x, y) => 0x40 + y * 8 + x);
        _vram[2 * 0x800 + 16 * 1 + 2] = 3; // tile (2, 1)
        _regs.BgCnt[2] = Cnt(charBase: 1, screenBase: 2);
        SetAffine(0, 0x100, 0, 0, 0x100, 0, 10 << 8);
        var c = Affine(2, 10);
        for (int x = 0; x < 8; x++) Assert.Equal(Color(0x40 + 16 + x), c[16 + x]);
        Assert.Equal(T, c[15]); // tile 0 is empty
    }

    [Fact]
    public void Affine_Scale_And_Rotation_Step_The_Sample_Point_By_Pa_And_Pc()
    {
        SetTile8(0, 1, (x, y) => 1 + y * 8 + x);
        _vram[2 * 0x800] = 1;
        _regs.BgCnt[3] = Cnt(screenBase: 2);

        SetAffine(1, 0x80, 0, 0, 0x100, 0, 0); // half-speed horizontally: each texel twice
        var c = Affine(3, 0);
        for (int x = 0; x < 16; x++) Assert.Equal(Color(1 + x / 2), c[x]);

        SetAffine(1, 0, 0, 0x100, 0, 2 << 8, 0); // 90 degrees: screen x walks the map's y, from column 2
        c = Affine(3, 0);
        for (int x = 0; x < 8; x++) Assert.Equal(Color(1 + x * 8 + 2), c[x]);
    }

    [Fact]
    public void Affine_Outside_The_Map_Is_Transparent_Without_Wraparound_And_Wraps_With_It()
    {
        SetTile8(0, 1, (_, _) => 9);
        _vram[2 * 0x800] = 1; // tile (0, 0) only, on a 128x128 map
        SetAffine(0, 0x100, 0, 0, 0x100, -8 << 8, 0); // starts 8 pixels left of the map
        _regs.BgCnt[2] = Cnt(screenBase: 2);
        var c = Affine(2, 0);
        Assert.Equal(T, c[0]);
        Assert.Equal(Color(9), c[8]);
        Assert.Equal(T, c[136]); // x 128 is past the map

        _regs.BgCnt[2] = Cnt(screenBase: 2, wrap: true);
        c = Affine(2, 0);
        Assert.Equal(T, c[0]);          // x -8 wraps to 120: tile 15, empty
        Assert.Equal(Color(9), c[136]); // x 128 wraps to 0
        SetAffine(0, 0x100, 0, 0, 0x100, 0, -1 << 8);
        Assert.Equal(T, Affine(2, 0)[0]); // y -1 wraps to 127: tile row 15, empty
        _vram[2 * 0x800 + 15 * 16] = 1;
        Assert.Equal(Color(9), Affine(2, 0)[0]);
    }

    [Theory]
    [InlineData(1, 256)]
    [InlineData(2, 512)]
    [InlineData(3, 1024)]
    public void Affine_Larger_Maps_Have_More_Tiles_Per_Row(int sizeBits, int size)
    {
        SetTile8(0, 1, (_, _) => 9);
        int tilesPerRow = size / 8;
        _vram[2 * 0x800 + 1 * tilesPerRow + 0] = 1; // tile (0, 1)
        _regs.BgCnt[2] = Cnt(screenBase: 2, size: sizeBits);
        SetAffine(0, 0x100, 0, 0, 0x100, 0, 8 << 8);
        Assert.Equal(Color(9), Affine(2, 0)[0]);
        SetAffine(0, 0x100, 0, 0, 0x100, (size - 8) << 8, 0);
        Assert.Equal(T, Affine(2, 0)[8]); // past the map's right edge
    }

    [Fact]
    public void Affine_Vertical_Mosaic_Backs_The_Reference_Point_Up_To_The_Blocks_First_Line()
    {
        SetTile8(0, 1, (_, y) => 1 + y);
        _vram[2 * 0x800] = 1;
        _regs.BgCnt[2] = Cnt(screenBase: 2, mosaic: true);
        _regs.Mosaic = 0x0030; // V size 4
        SetAffine(0, 0x100, 0, 0, 0x100, 0, 6 << 8); // the reference point has stepped to line 6
        Assert.Equal(Color(5), Affine(2, 6)[0]); // line 6 shows line 4
    }

    [Fact]
    public void Affine_Horizontal_Mosaic_Repeats_Each_Blocks_First_Pixel()
    {
        SetTile8(0, 1, (x, _) => 1 + x);
        for (int tx = 0; tx < 16; tx++) _vram[2 * 0x800 + tx] = 1;
        _regs.BgCnt[2] = Cnt(screenBase: 2, mosaic: true);
        _regs.Mosaic = 0x0003; // H size 4
        SetAffine(0, 0x100, 0, 0, 0x100, 0, 0);
        var c = Affine(2, 0);
        ushort[] expected = [Color(1), Color(1), Color(1), Color(1), Color(5), Color(5), Color(5), Color(5), Color(1)];
        Assert.Equal(expected, c[..9]);
    }

    // Bitmap modes

    private ushort[] Bitmap(int mode, ushort dispCnt, int line)
    {
        _renderer.RenderBitmap(mode, dispCnt, line, _line);
        return _line.Color;
    }

    private void SetIdentity(int line) => SetAffine(0, 0x100, 0, 0, 0x100, 0, line << 8);

    [Fact]
    public void Mode_3_Copies_A_Row_Of_Colors()
    {
        SetHalf(_vram, (5 * 240 + 0) * 2, 0x7FFF);
        SetHalf(_vram, (5 * 240 + 239) * 2, 0x801F);
        SetIdentity(5);
        var c = Bitmap(3, 0x0403, 5);
        Assert.Equal(0x7FFF, c[0]);
        Assert.Equal(0x001F, c[239]);
        Assert.Equal(0, c[1]); // black, not transparent
    }

    [Fact]
    public void Mode_4_Uses_The_Palette_Index_0_Is_Transparent_And_Bit_4_Selects_The_Page()
    {
        _vram[7 * 240 + 1] = 0x22;
        _vram[0xA000 + 7 * 240 + 1] = 0x33;
        SetIdentity(7);
        var c = Bitmap(4, 0x0404, 7);
        Assert.Equal(T, c[0]);
        Assert.Equal(Color(0x22), c[1]);
        Assert.Equal(Color(0x33), Bitmap(4, 0x0414, 7)[1]);
    }

    [Fact]
    public void Mode_5_Is_160_By_128_With_Pages_And_Transparent_Outside()
    {
        SetHalf(_vram, (3 * 160 + 159) * 2, 0x1234);
        SetHalf(_vram, 0xA000 + (3 * 160 + 159) * 2, 0x4321);
        SetIdentity(3);
        var c = Bitmap(5, 0x0405, 3);
        Assert.Equal(0x1234, c[159]);
        Assert.Equal(T, c[160]);
        Assert.Equal(0x4321, Bitmap(5, 0x0415, 3)[159]);
        SetIdentity(128);
        Assert.All(Bitmap(5, 0x0405, 128), p => Assert.Equal(T, p));
    }

    [Fact]
    public void Bitmaps_Sample_Through_The_Bg2_Transform()
    {
        for (int x = 0; x < 240; x++) SetHalf(_vram, (10 * 240 + x) * 2, (ushort)x);
        SetAffine(0, 0x200, 0, 0, 0x100, 4 << 8, 10 << 8); // double speed from x 4
        var c = Bitmap(3, 0x0403, 0);
        Assert.Equal(4, c[0]);
        Assert.Equal(6, c[1]);
        Assert.Equal(238, c[117]);
        Assert.Equal(T, c[118]); // x 240 is outside

        SetAffine(0, 0x100, 0, 0, 0x100, -1 << 8, 10 << 8); // one pixel to the right
        c = Bitmap(3, 0x0403, 0);
        Assert.Equal(T, c[0]);
        Assert.Equal(0, c[1]);

        SetHalf(_vram, (11 * 240 + 3) * 2, 0x7C00);
        SetAffine(0, 0, 0, 0x100, 0x100, 3 << 8, 0); // rotated: screen x walks down column 3
        Assert.Equal(0x7C00, Bitmap(3, 0x0403, 0)[11]);

        _vram[0xA000 + 2 * 240 + 4] = 0x55;
        SetAffine(0, 0x80, 0, 0, 0x100, 0, 2 << 8); // mode 4, half speed, page 1
        c = Bitmap(4, 0x0414, 0);
        Assert.Equal(Color(0x55), c[8]);
        Assert.Equal(Color(0x55), c[9]);
        Assert.Equal(T, c[10]);
    }

    [Fact]
    public void Bitmap_Mosaic_Works_Both_Ways()
    {
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 240; x++)
            SetHalf(_vram, (y * 240 + x) * 2, (ushort)(y * 256 + x));
        _regs.BgCnt[2] = Cnt(mosaic: true);
        _regs.Mosaic = 0x0031; // H size 2, V size 4
        SetIdentity(6);
        var c = Bitmap(3, 0x0403, 6);
        Assert.Equal(4 * 256 + 0, c[0]);
        Assert.Equal(4 * 256 + 0, c[1]);
        Assert.Equal(4 * 256 + 2, c[2]);
        Assert.Equal(4 * 256 + 238, c[239]);
    }

    [Fact]
    public void Transformed_Bitmap_Mosaic_Backs_Up_The_Reference_And_Repeats_Pixels()
    {
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 240; x++)
            SetHalf(_vram, (y * 240 + x) * 2, (ushort)(y * 256 + x));
        _regs.BgCnt[2] = Cnt(mosaic: true);
        _regs.Mosaic = 0x0031; // H size 2, V size 4
        SetAffine(0, 0x200, 0, 0, 0x100, 0, 6 << 8); // double speed, so not the row copy
        var c = Bitmap(3, 0x0403, 6);
        Assert.Equal(4 * 256 + 0, c[0]);
        Assert.Equal(4 * 256 + 0, c[1]);
        Assert.Equal(4 * 256 + 4, c[2]);
        Assert.Equal(4 * 256 + 4, c[3]);
    }
}
