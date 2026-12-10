using AcidBoy.GBA;
using AcidBoy.GBA.Video;

namespace AcidBoy.Tests.GBA;

public class SpriteRendererTests
{
    private const ushort Obj = 0x1000, ObjWindow = 0x8000, OneD = 0x0040, HBlankFree = 0x0020;
    private const ushort Affine = 0x0100, DoubleSize = 0x0200, Disable = 0x0200;
    private const ushort SemiTransparent = 0x0400, WindowMode = 0x0800, Prohibited = 0x0C00;
    private const ushort Mosaic = 0x1000, Bpp8 = 0x2000, Horizontal = 0x4000;
    private const ushort HFlip = 0x1000, VFlip = 0x2000;

    private readonly byte[] _vram = new byte[0x18000];
    private readonly byte[] _palette = new byte[0x400];
    private readonly byte[] _oam = new byte[0x400];
    private readonly VideoRegisters _regs = new(new IoRegisters());
    private readonly SpriteRenderer _sprites;
    private readonly ObjLine _line = new();

    public SpriteRendererTests()
    {
        _sprites = new SpriteRenderer(_regs, _vram, _palette, _oam);
        // OBJ palette entry i is color i, so a pixel's color is the palette index it came from.
        for (int i = 0; i < 256; i++) SetObjColor(i, (ushort)i);
        // Hide every sprite: disabled, non-affine.
        for (int i = 0; i < 128; i++) SetSprite(i, Disable, 0, 0);
    }

    // ---- helpers ----

    private void SetObjColor(int index, ushort color)
    {
        _palette[0x200 + index * 2] = (byte)color;
        _palette[0x201 + index * 2] = (byte)(color >> 8);
    }

    private void SetSprite(int index, int attr0, int attr1, int attr2)
    {
        int at = index * 8;
        _oam[at] = (byte)attr0;
        _oam[at + 1] = (byte)(attr0 >> 8);
        _oam[at + 2] = (byte)attr1;
        _oam[at + 3] = (byte)(attr1 >> 8);
        _oam[at + 4] = (byte)attr2;
        _oam[at + 5] = (byte)(attr2 >> 8);
    }

    private void SetMatrix(int matrix, short pa, short pb, short pc, short pd)
    {
        int at = matrix * 32;
        short[] values = [pa, pb, pc, pd];
        for (int i = 0; i < 4; i++)
        {
            _oam[at + 6 + i * 8] = (byte)values[i];
            _oam[at + 7 + i * 8] = (byte)(values[i] >> 8);
        }
    }

    /// <summary>Writes a 4bpp tile whose pixel (x, y) is <paramref name="pixel"/>(x, y).</summary>
    private void Tile4(int tile, Func<int, int, int> pixel)
    {
        int at = 0x10000 + tile * 32;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x += 2)
                _vram[at + y * 4 + x / 2] = (byte)(pixel(x, y) | (pixel(x + 1, y) << 4));
    }

    /// <summary>Writes an 8bpp tile (tile numbers count 32-byte units) whose pixel (x, y) is <paramref name="pixel"/>(x, y).</summary>
    private void Tile8(int tile, Func<int, int, int> pixel)
    {
        int at = 0x10000 + tile * 32;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                _vram[at + y * 8 + x] = (byte)pixel(x, y);
    }

    private void FillTiles4(int first, int count, int color)
    {
        for (int t = first; t < first + count; t++) Tile4(t, (_, _) => color);
    }

    private void Render(int line, ushort dispCnt = Obj | OneD) => _sprites.Render(line, dispCnt, _line);

    private int DrawnWidth()
    {
        int count = 0;
        for (int x = 0; x < Lcd.Width; x++)
            if (_line.Color[x] != BgLine.Transparent) count++;
        return count;
    }

    // ---- shapes and sizes ----

    [Theory]
    [InlineData(0, 0, 8, 8)]
    [InlineData(0, 1, 16, 16)]
    [InlineData(0, 2, 32, 32)]
    [InlineData(0, 3, 64, 64)]
    [InlineData(1, 0, 16, 8)]
    [InlineData(1, 1, 32, 8)]
    [InlineData(1, 2, 32, 16)]
    [InlineData(1, 3, 64, 32)]
    [InlineData(2, 0, 8, 16)]
    [InlineData(2, 1, 8, 32)]
    [InlineData(2, 2, 16, 32)]
    [InlineData(2, 3, 32, 64)]
    public void Each_Shape_And_Size_Covers_Its_Width_And_Height(int shape, int size, int width, int height)
    {
        FillTiles4(0, 64, 5);
        SetSprite(0, (shape << 14) | 20, (size << 14) | 10, 0);

        Render(20);
        Assert.Equal(width, DrawnWidth());
        Assert.Equal(5, _line.Color[10]);
        Assert.Equal(5, _line.Color[10 + width - 1]);
        Assert.Equal(BgLine.Transparent, _line.Color[10 + width]);
        Assert.Equal(BgLine.Transparent, _line.Color[9]);

        Render(20 + height - 1);
        Assert.Equal(width, DrawnWidth());
        Render(20 + height);
        Assert.Equal(0, DrawnWidth());
        Render(19);
        Assert.Equal(0, DrawnWidth());
    }

    [Fact]
    public void Shape_3_Is_Prohibited_And_Draws_Nothing()
    {
        FillTiles4(0, 4, 5);
        SetSprite(0, 0xC000, 0, 0);
        Render(0);
        Assert.Equal(0, DrawnWidth());
    }

    // ---- tile mapping and color depth ----

    [Fact]
    public void One_Dimensional_Mapping_Continues_With_The_Next_Tiles()
    {
        for (int t = 0; t < 64; t++) Tile4(t, (_, _) => t & 15);
        Tile4(2, (_, _) => 7);
        SetSprite(0, 0, 1 << 14, 0); // 16x16 at (0, 0), tile 0
        Render(8, Obj | OneD);
        Assert.Equal(7, _line.Color[0]); // second tile row starts at tile 2 (width / 8)
        Assert.Equal(3, _line.Color[8]);
    }

    [Fact]
    public void Two_Dimensional_Mapping_Has_32_Tiles_Per_Row()
    {
        Tile4(32, (_, _) => 9);
        Tile4(33, (_, _) => 10);
        Tile4(2, (_, _) => 7);
        SetSprite(0, 0, 1 << 14, 0);
        Render(8, Obj);
        Assert.Equal(9, _line.Color[0]);
        Assert.Equal(10, _line.Color[8]);
    }

    [Fact]
    public void Four_Bpp_Uses_The_Palette_Bank_Of_Attribute_2()
    {
        Tile4(0, (x, _) => x + 1);
        SetSprite(0, 0, 0, 3 << 12);
        Render(0);
        Assert.Equal(3 * 16 + 1, _line.Color[0]);
        Assert.Equal(3 * 16 + 8, _line.Color[7]);
    }

    [Fact]
    public void Eight_Bpp_Reads_A_Byte_Per_Pixel_From_The_256_Color_Palette()
    {
        Tile8(0, (x, y) => 200 + x);
        Tile8(2, (x, _) => 100 + x); // 8bpp tiles take two numbers each
        SetSprite(0, Bpp8, 1 << 14, 0); // 16x16, 1D
        Render(0);
        Assert.Equal(200, _line.Color[0]);
        Assert.Equal(207, _line.Color[7]);
        Assert.Equal(100, _line.Color[8]);
    }

    [Fact]
    public void Eight_Bpp_In_2D_Mapping_Ignores_The_Low_Tile_Bit_And_Steps_Two_Numbers()
    {
        Tile8(2, (_, _) => 50);
        Tile8(4, (_, _) => 51);
        Tile8(34, (_, _) => 52);
        SetSprite(0, Bpp8, 1 << 14, 3); // tile 3 acts as 2
        Render(0, Obj);
        Assert.Equal(50, _line.Color[0]);
        Assert.Equal(51, _line.Color[8]);
        Render(8, Obj);
        Assert.Equal(52, _line.Color[0]);
    }

    [Fact]
    public void Color_0_Is_Transparent()
    {
        Tile4(0, (x, _) => x & 1);
        SetSprite(0, 0, 0, 0);
        Render(0);
        Assert.Equal(BgLine.Transparent, _line.Color[0]);
        Assert.Equal(1, _line.Color[1]);
    }

    [Fact]
    public void Colors_Come_From_The_Obj_Palette_And_Drop_Bit_15()
    {
        SetObjColor(1, 0xFFFF);
        _palette[2] = 0x34; // BG palette entry 1 must not be used
        Tile4(0, (_, _) => 1);
        SetSprite(0, 0, 0, 0);
        Render(0);
        Assert.Equal(0x7FFF, _line.Color[0]);
    }

    // ---- flips ----

    [Fact]
    public void Horizontal_Flip_Mirrors_The_Sprite()
    {
        Tile4(0, (_, _) => 1);
        Tile4(1, (x, _) => x + 2);
        SetSprite(0, Horizontal, HFlip, 0); // 16x8
        Render(0);
        Assert.Equal(9, _line.Color[0]);
        Assert.Equal(2, _line.Color[7]);
        Assert.Equal(1, _line.Color[8]);
    }

    [Fact]
    public void Vertical_Flip_Mirrors_The_Rows()
    {
        Tile4(0, (_, y) => y + 1);
        Tile4(2, (_, y) => 8 + y);
        SetSprite(0, 0, (1 << 14) | VFlip, 0); // 16x16, 1D
        Render(0);
        Assert.Equal(15, _line.Color[0]); // row 15: tile 2, its last row
        Render(15);
        Assert.Equal(1, _line.Color[0]);
    }

    // ---- position ----

    [Fact]
    public void Y_Wraps_At_256()
    {
        FillTiles4(0, 64, 4);
        SetSprite(0, 200, 3 << 14, 0); // 64x64 at Y = 200
        Render(7);
        Assert.Equal(64, DrawnWidth());
        Render(8);
        Assert.Equal(0, DrawnWidth());
    }

    [Fact]
    public void X_Is_Signed_And_Clips_At_Both_Edges()
    {
        Tile4(0, (x, _) => x + 1);
        Tile4(1, (x, _) => x + 1);
        SetSprite(0, Horizontal, 0x1FC, 0); // 16x8 at X = -4
        SetSprite(1, Horizontal | 10, 236, 0); // 16x8 at X = 236, line 10
        Render(0);
        Assert.Equal(5, _line.Color[0]);
        Assert.Equal(12, DrawnWidth());
        Render(10);
        Assert.Equal(1, _line.Color[236]);
        Assert.Equal(4, DrawnWidth());
    }

    [Fact]
    public void Disable_Bit_Hides_A_Regular_Sprite()
    {
        FillTiles4(0, 1, 3);
        SetSprite(0, Disable, 0, 0);
        Render(0);
        Assert.Equal(0, DrawnWidth());
        SetSprite(0, 0, 0, 0);
        Render(0);
        Assert.Equal(8, DrawnWidth());
    }

    // ---- affine ----

    private void CoordinateTile() => Tile8(0, (x, y) => 1 + y * 8 + x);

    [Fact]
    public void Affine_Identity_Draws_Like_A_Regular_Sprite()
    {
        CoordinateTile();
        SetMatrix(3, 0x100, 0, 0, 0x100);
        SetSprite(0, Affine | Bpp8 | 10, (3 << 9) | 20, 0);
        for (int row = 0; row < 8; row++)
        {
            Render(10 + row);
            for (int x = 0; x < 8; x++) Assert.Equal(1 + row * 8 + x, _line.Color[20 + x]);
            Assert.Equal(8, DrawnWidth());
        }
    }

    [Fact]
    public void Affine_Sprites_Ignore_The_Flip_Bits()
    {
        CoordinateTile();
        SetMatrix(24, 0x100, 0, 0, 0x100); // the flip bits are matrix bits 3 and 4 on affine sprites
        SetSprite(0, Affine | Bpp8, HFlip | VFlip, 0);
        Render(0);
        Assert.Equal(1, _line.Color[0]);
        Assert.Equal(8, _line.Color[7]);
    }

    [Fact]
    public void Affine_Scale_Magnifies_Inside_The_Double_Size_Area()
    {
        CoordinateTile();
        SetMatrix(0, 0x80, 0, 0, 0x80); // half a texel per pixel: twice as big
        SetSprite(0, Affine | DoubleSize | Bpp8, 0, 0); // 8x8 drawn in 16x16
        Render(0);
        Assert.Equal(16, DrawnWidth());
        for (int x = 0; x < 16; x++) Assert.Equal(1 + x / 2, _line.Color[x]);
        Render(15);
        Assert.Equal(1 + 7 * 8 + 7, _line.Color[15]);
        Render(16);
        Assert.Equal(0, DrawnWidth());
    }

    [Fact]
    public void Affine_Without_Double_Size_Clips_To_The_Sprite_Area()
    {
        CoordinateTile();
        SetMatrix(0, 0x80, 0, 0, 0x80);
        SetSprite(0, Affine | Bpp8, 0, 0);
        Render(0);
        Assert.Equal(8, DrawnWidth());
        Assert.Equal(1 + 2 * 8 + 2, _line.Color[0]); // the centre quarter: texels 2-5
        Assert.Equal(1 + 2 * 8 + 5, _line.Color[7]);
    }

    [Fact]
    public void Affine_Double_Size_With_Identity_Leaves_A_Transparent_Border()
    {
        CoordinateTile();
        SetMatrix(0, 0x100, 0, 0, 0x100);
        SetSprite(0, Affine | DoubleSize | Bpp8, 0, 0);
        Render(3);
        Assert.Equal(0, DrawnWidth());
        Render(4);
        Assert.Equal(8, DrawnWidth());
        Assert.Equal(1, _line.Color[4]);
        Assert.Equal(8, _line.Color[11]);
    }

    [Fact]
    public void Affine_Rotation_By_90_Degrees()
    {
        CoordinateTile();
        SetMatrix(0, 0, -0x100, 0x100, 0); // tx = 4 - dy, ty = 4 + dx
        SetSprite(0, Affine | Bpp8, 0, 0);
        Render(1); // dy = -3: texture column 7
        for (int x = 0; x < 8; x++) Assert.Equal(1 + x * 8 + 7, _line.Color[x]);
        Render(4); // dy = 0: texture column 4
        Assert.Equal(1 + 2 * 8 + 4, _line.Color[2]);
    }

    [Fact]
    public void Affine_Uses_The_Matrix_Of_Attribute_1()
    {
        CoordinateTile();
        SetMatrix(0, 0x80, 0, 0, 0x80);
        SetMatrix(31, 0x100, 0, 0, 0x100);
        SetSprite(0, Affine | Bpp8, 31 << 9, 0);
        Render(0);
        Assert.Equal(1, _line.Color[0]);
    }

    /// <summary>Four 4bpp tiles of a 16x16 sprite, tile t's pixel (x, y) being 1 + 3 * t + (x % 3) (y unused).</summary>
    private void QuadrantTiles(int topLeft, int stride)
    {
        int[] tiles = [topLeft, topLeft + 1, topLeft + stride, topLeft + stride + 1];
        for (int t = 0; t < 4; t++)
        {
            int quadrant = t;
            Tile4(tiles[t], (x, _) => 1 + 3 * quadrant + x % 3);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Affine_Four_Bpp_Reads_Every_Tile_And_Nibble(bool oneDimensional)
    {
        QuadrantTiles(4, oneDimensional ? 2 : 32);
        SetMatrix(0, 0x100, 0, 0, 0x100);
        SetSprite(0, Affine, 1 << 14, 4); // 16x16, 4bpp
        ushort dispCnt = oneDimensional ? (ushort)(Obj | OneD) : Obj;
        Render(2, dispCnt);
        for (int x = 0; x < 16; x++) Assert.Equal(1 + 3 * (x / 8) + x % 8 % 3, _line.Color[x]);
        Render(13, dispCnt);
        for (int x = 0; x < 16; x++) Assert.Equal(7 + 3 * (x / 8) + x % 8 % 3, _line.Color[x]);
    }

    [Fact]
    public void Affine_Non_Square_Sprites_Center_On_Their_Own_Width_And_Height()
    {
        for (int t = 0; t < 4; t++)
        {
            int column = t;
            Tile8(2 * t, (x, y) => 1 + column * 8 + x + 32 * (y & 1));
        }
        SetMatrix(0, 0x100, 0, 0, 0x100);
        SetSprite(0, Affine | Bpp8 | Horizontal, 1 << 14, 0); // 32x8, 8bpp, 1D
        Render(0);
        Assert.Equal(32, DrawnWidth());
        for (int x = 0; x < 32; x++) Assert.Equal(1 + x, _line.Color[x]);
        Render(7);
        Assert.Equal(33, _line.Color[0]);
        Assert.Equal(64, _line.Color[31]);
        Render(8);
        Assert.Equal(0, DrawnWidth());
    }

    [Fact]
    public void Mosaic_Samples_Before_The_Horizontal_Flip()
    {
        Tile4(0, (x, _) => x + 1);
        _regs.Mosaic = 0x0300;
        SetSprite(0, Mosaic, HFlip, 0);
        Render(0);
        Assert.Equal(8, _line.Color[0]);
        Assert.Equal(8, _line.Color[3]);
        Assert.Equal(4, _line.Color[4]);
    }

    // ---- priority, modes ----

    [Fact]
    public void Lower_Priority_Value_Wins_Over_Oam_Order()
    {
        FillTiles4(0, 1, 1);
        FillTiles4(1, 1, 2);
        SetSprite(0, 0, 0, (2 << 10) | 0);
        SetSprite(1, 0, 4, (1 << 10) | 1);
        Render(0);
        Assert.Equal(1, _line.Color[0]);
        Assert.Equal(2, _line.Priority[0]);
        Assert.Equal(2, _line.Color[4]);
        Assert.Equal(1, _line.Priority[4]);
        Assert.Equal(2, _line.Color[11]);
        Assert.Equal(4, _line.Priority[12]);
    }

    [Fact]
    public void Equal_Priority_Goes_To_The_Lower_Oam_Index()
    {
        FillTiles4(0, 1, 1);
        FillTiles4(1, 1, 2);
        SetSprite(5, 0, 0, (1 << 10) | 1);
        SetSprite(9, 0, 0, (1 << 10) | 0);
        Render(0);
        Assert.Equal(2, _line.Color[0]);
    }

    [Fact]
    public void Transparent_Pixels_Of_A_Front_Sprite_Do_Not_Hide_Others()
    {
        Tile4(0, (x, _) => x < 4 ? 0 : 1);
        FillTiles4(1, 1, 2);
        SetSprite(0, 0, 0, 0);
        SetSprite(1, 0, 0, (3 << 10) | 1);
        Render(0);
        Assert.Equal(2, _line.Color[0]);
        Assert.Equal(3, _line.Priority[0]);
        Assert.Equal(1, _line.Color[4]);
        Assert.Equal(0, _line.Priority[4]);
    }

    [Fact]
    public void Semi_Transparent_Sprites_Set_The_Flag()
    {
        FillTiles4(0, 1, 1);
        SetSprite(0, SemiTransparent, 0, 1 << 10);
        SetSprite(1, 0, 8, 0);
        Render(0);
        Assert.Equal(ObjLine.SemiTransparent, _line.Flags[0]);
        Assert.Equal(0, _line.Flags[8]);
        Assert.Equal(0, _line.Flags[20]);
    }

    [Fact]
    public void A_Regular_Sprite_In_Front_Clears_The_Semi_Transparent_Flag()
    {
        FillTiles4(0, 1, 1);
        SetSprite(0, 0, 0, 0);
        SetSprite(1, SemiTransparent, 0, 1 << 10);
        Render(0);
        Assert.Equal(0, _line.Flags[0]);
        SetSprite(0, 0, 0, 2 << 10);
        Render(0);
        Assert.Equal(ObjLine.SemiTransparent, _line.Flags[0]);
    }

    [Fact]
    public void Obj_Window_Sprites_Set_The_Mask_And_Draw_Nothing()
    {
        Tile4(0, (x, _) => x < 4 ? 1 : 0);
        SetSprite(0, WindowMode, 0, 0);
        Render(0, Obj | ObjWindow | OneD);
        Assert.Equal(0, DrawnWidth());
        Assert.True(_line.Window[0]);
        Assert.True(_line.Window[3]);
        Assert.False(_line.Window[4]);
        Assert.Equal(4, _line.Priority[0]);
    }

    [Fact]
    public void Obj_Window_Sprites_Need_Dispcnt_Bit_15()
    {
        FillTiles4(0, 1, 1);
        SetSprite(0, WindowMode, 0, 0);
        Render(0, Obj | OneD);
        Assert.False(_line.Window[0]);
    }

    [Fact]
    public void Regular_Sprites_Need_Dispcnt_Bit_12()
    {
        FillTiles4(0, 1, 1);
        SetSprite(0, 0, 0, 0);
        SetSprite(1, WindowMode, 8, 0);
        Render(0, ObjWindow | OneD);
        Assert.Equal(0, DrawnWidth());
        Assert.True(_line.Window[8]);
    }

    [Fact]
    public void Mode_3_Is_Prohibited()
    {
        FillTiles4(0, 1, 1);
        SetSprite(0, Prohibited, 0, 0);
        Render(0, Obj | ObjWindow | OneD);
        Assert.Equal(0, DrawnWidth());
        Assert.False(_line.Window[0]);
    }

    [Fact]
    public void Render_Clears_The_Previous_Line()
    {
        FillTiles4(0, 1, 1);
        SetSprite(0, SemiTransparent, 0, 0);
        Render(0);
        Render(50);
        Assert.Equal(0, DrawnWidth());
        Assert.Equal(4, _line.Priority[0]);
        Assert.Equal(0, _line.Flags[0]);
    }

    // ---- bitmap modes ----

    [Fact]
    public void Bitmap_Modes_Hide_Tiles_Below_512()
    {
        FillTiles4(0, 1, 1);
        FillTiles4(512, 1, 2);
        SetSprite(0, 0, 0, 0);
        SetSprite(1, 0, 8, 512);
        Render(0, Obj | OneD | 3);
        Assert.Equal(BgLine.Transparent, _line.Color[0]);
        Assert.Equal(2, _line.Color[8]);

        Render(0, Obj | OneD | 1);
        Assert.Equal(1, _line.Color[0]);
    }

    // ---- mosaic ----

    [Fact]
    public void Horizontal_Mosaic_Repeats_The_First_Column_Of_Each_Block()
    {
        Tile4(0, (x, _) => x + 1);
        Tile4(1, (x, _) => x + 9);
        _regs.Mosaic = 0x0300; // OBJ H size 4
        SetSprite(0, Mosaic | Horizontal, 0, 0);
        SetSprite(1, Horizontal | 8, 0, 0); // no mosaic bit
        Render(0);
        for (int x = 0; x < 16; x++) Assert.Equal(1 + (x & ~3), _line.Color[x]);
        Render(8);
        Assert.Equal(2, _line.Color[1]);
    }

    [Fact]
    public void Horizontal_Mosaic_Blocks_Follow_The_Screen()
    {
        Tile4(0, (x, _) => x + 1);
        _regs.Mosaic = 0x0300;
        SetSprite(0, Mosaic, 2, 0); // X = 2: screen block 0-3 starts before the sprite
        Render(0);
        Assert.Equal(1, _line.Color[2]);
        Assert.Equal(1, _line.Color[3]);
        Assert.Equal(3, _line.Color[4]);
        Assert.Equal(3, _line.Color[7]);
    }

    [Fact]
    public void Vertical_Mosaic_Repeats_The_First_Line_Of_Each_Block()
    {
        Tile4(0, (_, y) => y + 1);
        _regs.Mosaic = 0x2000; // OBJ V size 3
        SetSprite(0, Mosaic, 0, 0);
        int[] expected = [1, 1, 1, 4, 4, 4, 7, 7];
        for (int line = 0; line < 8; line++)
        {
            Render(line);
            Assert.Equal(expected[line], _line.Color[0]);
        }
    }

    // ---- cycle budget ----

    [Fact]
    public void Sprites_Past_The_1210_Cycle_Budget_Are_Dropped()
    {
        FillTiles4(0, 64, 1);
        for (int i = 0; i < 20; i++) SetSprite(i, 0, (3 << 14) | (i * 4), 0); // 64x64, 64 cycles each
        Render(0);
        Assert.Equal(1, _line.Color[17 * 4]); // sprite 17 ends at cycle 1152
        Assert.Equal(17 * 4 + 64, DrawnWidth()); // sprite 18 would end at 1216
    }

    [Fact]
    public void HBlank_Interval_Free_Lowers_The_Budget_To_954()
    {
        FillTiles4(0, 64, 1);
        for (int i = 0; i < 20; i++) SetSprite(i, 0, (3 << 14) | (i * 4), 0);
        Render(0, Obj | OneD | HBlankFree);
        Assert.Equal(13 * 4 + 64, DrawnWidth()); // 14 sprites: 896 cycles; a 15th would need 960
    }

    [Fact]
    public void Affine_Sprites_Cost_10_Plus_Twice_Their_Drawn_Width()
    {
        CoordinateTile();
        SetMatrix(0, 0x100, 0, 0, 0x100);
        // Double-size 8x8 affine: 10 + 2 * 16 = 42 cycles; 28 of them take 1176, a 29th would need 1218.
        for (int i = 0; i < 30; i++) SetSprite(i, Affine | DoubleSize | Bpp8, i * 8, 0);
        Render(4);
        Assert.Equal(28 * 8, DrawnWidth());
    }

    [Fact]
    public void Sprites_On_Other_Lines_Cost_Nothing()
    {
        FillTiles4(0, 64, 1);
        for (int i = 0; i < 20; i++) SetSprite(i, 100, 3 << 14, 0); // off this line
        SetSprite(127, 0, 8, 0);
        Render(0);
        Assert.Equal(1, _line.Color[8]);
    }
}
