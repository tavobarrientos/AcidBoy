using AcidBoy.GBA;
using AcidBoy.GBA.Video;

namespace AcidBoy.Tests.GBA;

public class CompositorTests
{
    private const ushort Mode0 = 0x0000, ObjOn = 0x1000, Win0On = 0x2000, Win1On = 0x4000, ObjWinOn = 0x8000;
    private const ushort Backdrop = 0x0421, Red = 0x001F, Green = 0x03E0, Blue = 0x7C00, Gray = 0x294A; // gray: 10,10,10
    private const int AllBgs = 0b1111;

    private readonly IoRegisters _io = new();
    private readonly VideoRegisters _regs;
    private readonly byte[] _palette = new byte[0x400];
    private readonly Compositor _compositor;
    private readonly BgLine[] _bgs = [new(), new(), new(), new()];
    private readonly ObjLine _obj = new();
    private readonly uint[] _row = new uint[Lcd.Width];

    public CompositorTests()
    {
        _regs = new VideoRegisters(_io);
        _compositor = new Compositor(_regs, _palette);
        _palette[0] = Backdrop & 0xFF;
        _palette[1] = Backdrop >> 8;
        foreach (var bg in _bgs) bg.Clear();
        _obj.Clear();
    }

    private void Fill(int bg, ushort color) => Array.Fill(_bgs[bg].Color, color);

    private void Sprite(ushort color, int priority, bool semiTransparent = false)
    {
        Array.Fill(_obj.Color, color);
        Array.Fill(_obj.Priority, (byte)priority);
        Array.Fill(_obj.Flags, semiTransparent ? ObjLine.SemiTransparent : (byte)0);
    }

    private void Priority(int bg, int priority) => _io.Write16((uint)(0x008 + 2 * bg), (ushort)priority);

    private void Compose(ushort dispCnt, int bgEnabled = AllBgs, int line = 0) =>
        _compositor.Compose(line, dispCnt, bgEnabled, _bgs, (dispCnt & (ObjOn | ObjWinOn)) != 0, _obj, _row);

    private void AssertPixel(ushort bgr555, int x) => Assert.Equal(Lcd.Color(bgr555), _row[x]);

    private static ushort Rgb(int r, int g, int b) => (ushort)(r | (g << 5) | (b << 10));

    // Layer order

    [Fact]
    public void The_Backdrop_Shows_Where_No_Layer_Covers()
    {
        _bgs[0].Color[10] = Red;
        Compose(Mode0);
        AssertPixel(Backdrop, 0);
        AssertPixel(Red, 10);
    }

    [Fact]
    public void The_Lowest_Priority_Value_Wins()
    {
        Fill(0, Red);
        Fill(3, Blue);
        Priority(0, 2);
        Priority(3, 1);
        Compose(Mode0);
        AssertPixel(Blue, 0);
    }

    [Fact]
    public void Among_Equal_Priorities_The_Lower_Background_Number_Wins()
    {
        Fill(1, Green);
        Fill(2, Blue);
        Priority(1, 3);
        Priority(2, 3);
        Compose(Mode0);
        AssertPixel(Green, 0);
    }

    [Fact]
    public void A_Transparent_Pixel_Shows_The_Layer_Below()
    {
        Fill(0, Red);
        Fill(1, Green);
        _bgs[0].Color[5] = BgLine.Transparent;
        Compose(Mode0);
        AssertPixel(Red, 4);
        AssertPixel(Green, 5);
    }

    [Fact]
    public void A_Sprite_Beats_Backgrounds_Of_Its_Priority_But_Not_Lower_Values()
    {
        Fill(0, Red);
        Fill(1, Green);
        Priority(0, 1);
        Priority(1, 2);
        Sprite(Blue, 1);
        Compose(ObjOn);
        AssertPixel(Blue, 0);

        Sprite(Blue, 2);
        Compose(ObjOn);
        AssertPixel(Red, 0);
    }

    [Fact]
    public void Disabled_Backgrounds_And_Sprites_Are_Ignored_Whatever_Their_Buffers_Hold()
    {
        Fill(0, Red);
        Sprite(Blue, 0);
        Compose(Mode0, bgEnabled: 0b1110);
        AssertPixel(Backdrop, 0);
    }

    [Fact]
    public void Sprites_Drawn_Only_For_The_Obj_Window_Do_Not_Show()
    {
        Sprite(Blue, 0);
        _io.Write16(VideoRegisters.WinOutOffset, 0x3F3F);
        Compose(ObjWinOn);
        AssertPixel(Backdrop, 0);
    }

    // Windows

    [Fact]
    public void Win0_Shows_Its_Layers_Inside_And_Winout_Rules_Outside()
    {
        Fill(0, Red);
        Fill(1, Green);
        _io.Write16(VideoRegisters.Win0HOffset, (10 << 8) | 20);
        _io.Write16(VideoRegisters.Win0VOffset, 0 << 8 | 160);
        _io.Write16(VideoRegisters.WinInOffset, 0x0001); // BG0 inside
        _io.Write16(VideoRegisters.WinOutOffset, 0x0002); // BG1 outside
        Compose(Win0On);
        AssertPixel(Green, 9);
        AssertPixel(Red, 10);
        AssertPixel(Red, 19);
        AssertPixel(Green, 20);
    }

    [Fact]
    public void Win0_Is_Above_Win1_Which_Is_Above_The_Obj_Window()
    {
        Fill(0, Red);
        Fill(1, Green);
        Fill(2, Blue);
        _obj.Window.AsSpan(0, 30).Fill(true);
        _io.Write16(VideoRegisters.Win0HOffset, (0 << 8) | 10);
        _io.Write16(VideoRegisters.Win1HOffset, (0 << 8) | 20);
        _io.Write16(VideoRegisters.Win0VOffset, 160);
        _io.Write16(VideoRegisters.Win1VOffset, 160);
        _io.Write16(VideoRegisters.WinInOffset, 0x0201); // WIN0: BG0, WIN1: BG1
        _io.Write16(VideoRegisters.WinOutOffset, 0x0400); // OBJ window: BG2, outside: nothing
        Compose(Win0On | Win1On | ObjWinOn);
        AssertPixel(Red, 5);
        AssertPixel(Green, 15);
        AssertPixel(Blue, 25);
        AssertPixel(Backdrop, 35);
    }

    [Fact]
    public void A_Window_With_Left_Above_Right_Wraps_Around_The_Line()
    {
        Fill(0, Red);
        _io.Write16(VideoRegisters.Win0HOffset, (200 << 8) | 40);
        _io.Write16(VideoRegisters.Win0VOffset, 160);
        _io.Write16(VideoRegisters.WinInOffset, 0x0001);
        Compose(Win0On);
        AssertPixel(Red, 0);
        AssertPixel(Red, 39);
        AssertPixel(Backdrop, 40);
        AssertPixel(Backdrop, 199);
        AssertPixel(Red, 200);
        AssertPixel(Red, 239);
    }

    [Fact]
    public void A_Right_Edge_Past_240_Stops_At_240()
    {
        Fill(0, Red);
        _io.Write16(VideoRegisters.Win0HOffset, (230 << 8) | 255);
        _io.Write16(VideoRegisters.Win0VOffset, 160);
        _io.Write16(VideoRegisters.WinInOffset, 0x0001);
        Compose(Win0On);
        AssertPixel(Backdrop, 229);
        AssertPixel(Red, 230);
        AssertPixel(Red, 239);
        AssertPixel(Backdrop, 0);
    }

    [Fact]
    public void A_Window_Entirely_Past_240_Covers_Nothing()
    {
        Fill(0, Red);
        _io.Write16(VideoRegisters.Win0HOffset, (250 << 8) | 255);
        _io.Write16(VideoRegisters.Win0VOffset, 160);
        _io.Write16(VideoRegisters.WinInOffset, 0x0001);
        Compose(Win0On);
        Assert.All(_row, p => Assert.Equal(Lcd.Color(Backdrop), p));
    }

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    [InlineData(29, true)]
    [InlineData(30, false)]
    public void The_Vertical_Range_Includes_The_Top_Line_And_Excludes_The_Bottom(int line, bool inside)
    {
        Fill(0, Red);
        _io.Write16(VideoRegisters.Win0HOffset, 240);
        _io.Write16(VideoRegisters.Win0VOffset, (20 << 8) | 30);
        _io.Write16(VideoRegisters.WinInOffset, 0x0001);
        Compose(Win0On, line: line);
        AssertPixel(inside ? Red : Backdrop, 0);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(10, false)]
    [InlineData(149, false)]
    [InlineData(150, true)]
    public void A_Vertical_Range_With_Top_Below_Bottom_Wraps(int line, bool inside)
    {
        Fill(0, Red);
        _io.Write16(VideoRegisters.Win0HOffset, 240);
        _io.Write16(VideoRegisters.Win0VOffset, (150 << 8) | 10);
        _io.Write16(VideoRegisters.WinInOffset, 0x0001);
        Compose(Win0On, line: line);
        AssertPixel(inside ? Red : Backdrop, 0);
    }

    [Fact]
    public void The_Obj_Window_Uses_The_High_Byte_Of_Winout()
    {
        Fill(0, Red);
        Fill(1, Green);
        _obj.Window[3] = true;
        _io.Write16(VideoRegisters.WinOutOffset, 0x0102); // OBJ window: BG0, outside: BG1
        Compose(ObjWinOn);
        AssertPixel(Red, 3);
        AssertPixel(Green, 4);
    }

    [Fact]
    public void Visible_Layers_Are_The_Union_Of_This_Lines_Window_Regions()
    {
        _io.Write16(VideoRegisters.Win0VOffset, (20 << 8) | 30);
        _io.Write16(VideoRegisters.WinInOffset, 0x0201);
        _io.Write16(VideoRegisters.WinOutOffset, 0x0814);
        Assert.Equal(0x1F, _compositor.VisibleLayers(0, Mode0));
        Assert.Equal(0x14, _compositor.VisibleLayers(0, Win0On));
        Assert.Equal(0x15, _compositor.VisibleLayers(25, Win0On));
        Assert.Equal(0x1C, _compositor.VisibleLayers(0, Win1On | ObjWinOn));
    }

    // Effects

    [Theory]
    [InlineData(16, 0, 10, 0, 0)]
    [InlineData(8, 8, 15, 10, 5)]
    [InlineData(4, 12, 17, 15, 7)] // fractions round down
    [InlineData(12, 8, 17, 10, 5)]
    [InlineData(31, 31, 30, 20, 10)] // both capped at 16
    public void Alpha_Blends_The_First_Target_With_The_Second(int eva, int evb, int r, int g, int b)
    {
        Fill(0, Rgb(10, 0, 0));
        Fill(1, Rgb(20, 20, 10));
        _io.Write16(VideoRegisters.BldCntOffset, 0x0200 | 0x40 | 0x01);
        _io.Write16(VideoRegisters.BldAlphaOffset, (ushort)(evb << 8 | eva));
        Compose(Mode0);
        AssertPixel(Rgb(r, g, b), 0);
    }

    [Fact]
    public void Alpha_With_No_Second_Target_Leaves_The_First_Target_But_Semi_Transparent_Sprites_Still_Blend()
    {
        Fill(0, Rgb(10, 0, 0));
        Fill(1, Rgb(20, 20, 10));
        Priority(0, 1);
        Priority(1, 2);
        _io.Write16(VideoRegisters.BldCntOffset, 0x40 | 0x01);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x0808);
        Compose(Mode0 | ObjOn);
        AssertPixel(Rgb(10, 0, 0), 0);

        Sprite(Rgb(0, 10, 20), priority: 0, semiTransparent: true);
        _io.Write16(VideoRegisters.BldCntOffset, 0x0100 | 0x40 | 0x01); // BG0 is now a second target
        Compose(Mode0 | ObjOn);
        AssertPixel(Rgb(5, 5, 10), 0);
    }

    [Fact]
    public void Alpha_Saturates_At_31()
    {
        Fill(0, Rgb(20, 31, 5));
        Fill(1, Rgb(20, 31, 5));
        _io.Write16(VideoRegisters.BldCntOffset, 0x0200 | 0x40 | 0x01);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x1010);
        Compose(Mode0);
        AssertPixel(Rgb(31, 31, 10), 0);
    }

    [Fact]
    public void Alpha_Needs_The_Second_Target_Directly_Below()
    {
        Fill(0, Rgb(10, 0, 0));
        Fill(1, Rgb(0, 10, 0));
        Fill(2, Rgb(0, 0, 10));
        _io.Write16(VideoRegisters.BldCntOffset, 0x0400 | 0x40 | 0x01); // BG0 over BG2, but BG1 is between
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x0808);
        Compose(Mode0);
        AssertPixel(Rgb(10, 0, 0), 0);

        _bgs[1].Color[1] = BgLine.Transparent;
        Compose(Mode0);
        AssertPixel(Rgb(5, 0, 5), 1);
    }

    [Fact]
    public void The_Backdrop_Can_Be_The_Second_Target()
    {
        Fill(0, Rgb(10, 0, 0));
        _io.Write16(VideoRegisters.BldCntOffset, 0x2000 | 0x40 | 0x01);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x1010);
        Compose(Mode0);
        AssertPixel(Rgb(11, 1, 1), 0); // (10 + 1, 0 + 1, 0 + 1) with the backdrop at 1,1,1
    }

    [Fact]
    public void Only_First_Targets_Get_The_Effect()
    {
        Fill(0, Gray);
        _io.Write16(VideoRegisters.BldCntOffset, 0x80 | 0x02); // brighten BG1 only
        _io.Write16(VideoRegisters.BldYOffset, 8);
        Compose(Mode0);
        AssertPixel(Gray, 0);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(8, 20)] // 10 + 21 * 8 / 16
    [InlineData(16, 31)]
    [InlineData(31, 31)] // EVY capped at 16
    public void Brighten_Moves_Toward_White(int evy, int expected)
    {
        Fill(0, Gray);
        _io.Write16(VideoRegisters.BldCntOffset, 0x80 | 0x01);
        _io.Write16(VideoRegisters.BldYOffset, (ushort)evy);
        Compose(Mode0);
        AssertPixel(Rgb(expected, expected, expected), 0);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(8, 5)]
    [InlineData(4, 8)] // 10 - 10 * 4 / 16
    [InlineData(20, 0)] // EVY capped at 16
    public void Darken_Moves_Toward_Black(int evy, int expected)
    {
        Fill(0, Gray);
        _io.Write16(VideoRegisters.BldCntOffset, 0xC0 | 0x01);
        _io.Write16(VideoRegisters.BldYOffset, (ushort)evy);
        Compose(Mode0);
        AssertPixel(Rgb(expected, expected, expected), 0);
    }

    [Fact]
    public void The_Backdrop_Can_Be_Brightened()
    {
        _io.Write16(VideoRegisters.BldCntOffset, 0x80 | 0x20);
        _io.Write16(VideoRegisters.BldYOffset, 16);
        Compose(Mode0);
        AssertPixel(0x7FFF, 0);
    }

    [Fact]
    public void The_Window_Effect_Bit_Decides_Where_Effects_Apply()
    {
        Fill(0, Gray);
        _io.Write16(VideoRegisters.BldCntOffset, 0xC0 | 0x01);
        _io.Write16(VideoRegisters.BldYOffset, 16);
        _io.Write16(VideoRegisters.Win0HOffset, 10);
        _io.Write16(VideoRegisters.Win0VOffset, 160);
        _io.Write16(VideoRegisters.WinInOffset, 0x0021); // inside: BG0 and effects
        _io.Write16(VideoRegisters.WinOutOffset, 0x0001); // outside: BG0 only
        Compose(Win0On);
        AssertPixel(0, 0);
        AssertPixel(Gray, 10);
    }

    [Theory]
    [InlineData(0x00)] // no effect
    [InlineData(0x40)] // alpha, sprites not a first target
    [InlineData(0x80 | 0x10)] // brighten, sprites a first target: blending wins, no brightness
    [InlineData(0xC0 | 0x10)] // darken
    public void A_Semi_Transparent_Sprite_Blends_With_A_Second_Target_In_Every_Mode(int mode)
    {
        Fill(0, Rgb(0, 0, 20));
        Sprite(Rgb(20, 0, 0), 0, semiTransparent: true);
        _io.Write16(VideoRegisters.BldCntOffset, (ushort)(0x0100 | mode));
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x0808);
        _io.Write16(VideoRegisters.BldYOffset, 16);
        Compose(ObjOn);
        AssertPixel(Rgb(10, 0, 10), 0);
    }

    [Fact]
    public void A_Semi_Transparent_Sprite_Without_A_Second_Target_Below_Follows_The_Mode()
    {
        Fill(0, Rgb(0, 0, 20));
        Sprite(Rgb(20, 0, 0), 0, semiTransparent: true);
        _io.Write16(VideoRegisters.BldCntOffset, 0xC0 | 0x10); // darken sprites, no second targets
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x0808);
        _io.Write16(VideoRegisters.BldYOffset, 8);
        Compose(ObjOn);
        AssertPixel(Rgb(10, 0, 0), 0);

        _io.Write16(VideoRegisters.BldCntOffset, 0xC0); // and not a first target either
        Compose(ObjOn);
        AssertPixel(Rgb(20, 0, 0), 0);
    }

    [Fact]
    public void A_Semi_Transparent_Sprite_Blends_Even_Where_The_Window_Disables_Effects()
    {
        // As mGBA does (software-obj.c sets the first-target flag of semi-transparent sprites unconditionally).
        Fill(0, Rgb(0, 0, 20));
        Sprite(Rgb(20, 0, 0), 0, semiTransparent: true);
        _io.Write16(VideoRegisters.BldCntOffset, 0x0100);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x0808);
        _io.Write16(VideoRegisters.WinOutOffset, 0x0011); // BG0 and OBJ, no effects
        Compose(ObjOn | Win0On);
        AssertPixel(Rgb(10, 0, 10), 0);
    }

    [Fact]
    public void A_Semi_Transparent_Sprite_Over_The_Backdrop_Blends_With_It()
    {
        Sprite(Rgb(20, 0, 0), 0, semiTransparent: true);
        _io.Write16(VideoRegisters.BldCntOffset, 0x2000);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x1008);
        Compose(ObjOn);
        AssertPixel(Rgb(11, 1, 1), 0);
    }

    [Fact]
    public void An_Opaque_Sprite_Over_The_Backdrop_Blends_As_A_First_Target()
    {
        Sprite(Rgb(20, 0, 0), 0);
        _io.Write16(VideoRegisters.BldCntOffset, 0x2000 | 0x40 | 0x10);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x1008);
        Compose(ObjOn);
        AssertPixel(Rgb(11, 1, 1), 0);
    }

    [Fact]
    public void An_Opaque_Sprite_Blends_Only_As_A_First_Target()
    {
        Fill(0, Rgb(0, 0, 20));
        Sprite(Rgb(20, 0, 0), 0);
        _io.Write16(VideoRegisters.BldCntOffset, 0x0100 | 0x40);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x0808);
        Compose(ObjOn);
        AssertPixel(Rgb(20, 0, 0), 0);

        _io.Write16(VideoRegisters.BldCntOffset, 0x0100 | 0x40 | 0x10);
        Compose(ObjOn);
        AssertPixel(Rgb(10, 0, 10), 0);
    }

    [Fact]
    public void A_Sprite_Can_Be_The_Second_Target_Under_A_Background()
    {
        Fill(0, Rgb(20, 0, 0));
        Priority(0, 0);
        Sprite(Rgb(0, 0, 20), 1);
        _io.Write16(VideoRegisters.BldCntOffset, 0x1000 | 0x40 | 0x01);
        _io.Write16(VideoRegisters.BldAlphaOffset, 0x0808);
        Compose(ObjOn);
        AssertPixel(Rgb(10, 0, 10), 0);
    }
}
