using AcidBoy.GBA;
using AcidBoy.GBA.Video;

namespace AcidBoy.Tests.GBA;

public class PpuTests
{
    private const ushort ForcedBlank = 0x0080, Bg2On = 0x0400, Win0On = 0x2000;
    private const ushort Backdrop = 0x0421, Red = 0x001F;

    private readonly IoRegisters _io = new();
    private readonly byte[] _palette = new byte[0x400];
    private readonly byte[] _vram = new byte[0x18000];
    private readonly byte[] _oam = new byte[0x400];
    private readonly Ppu _ppu;
    private readonly uint[] _row = new uint[Lcd.Width];

    public PpuTests()
    {
        _ppu = new Ppu(_io, _palette, _vram, _oam);
        Put16(_palette, 0, Backdrop);
        // Identity transform: bitmaps sample one pixel per pixel, and the reference point's Y moves one line per line.
        _io.Write16(0x020, 0x0100); // BG2PA
        _io.Write16(0x026, 0x0100); // BG2PD
    }

    /// <summary>Mode 3: the first lines all red, whichever line the reference point samples.</summary>
    private void RedLines()
    {
        for (int at = 0; at < Lcd.Width * 4 * 2; at += 2) Put16(_vram, at, Red);
    }

    private static void Put16(byte[] memory, int at, ushort value)
    {
        memory[at] = (byte)value;
        memory[at + 1] = (byte)(value >> 8);
    }

    private void Render(ushort dispCnt, int line = 0) => _ppu.RenderLine(line, dispCnt, _row);

    [Theory]
    [InlineData(0, 0b1111)]
    [InlineData(1, 0b0111)]
    [InlineData(2, 0b1100)]
    [InlineData(3, 0b0100)]
    [InlineData(4, 0b0100)]
    [InlineData(5, 0b0100)]
    [InlineData(6, 0)]
    [InlineData(7, 0)]
    public void Each_Mode_Has_Its_Backgrounds(int mode, int expected)
    {
        Assert.Equal(expected, Ppu.BackgroundsFor((ushort)(0x0F00 | mode)));
        Assert.Equal(expected & 0b0101, Ppu.BackgroundsFor((ushort)(0x0500 | mode)));
    }

    [Fact]
    public void Forced_Blank_Draws_White_And_Still_Steps_The_References()
    {
        RedLines();
        Render(ForcedBlank | Bg2On | 3);
        Assert.All(_row, p => Assert.Equal(0xFFFF_FFFFu, p));
        Assert.Equal(0x100, _ppu.Registers.InternalY[0]);
    }

    [Fact]
    public void Mode_3_Draws_Bg2_From_Vram()
    {
        Put16(_vram, 2 * 7, Red);
        Render(Bg2On | 3);
        Assert.Equal(Lcd.Color(Red), _row[7]);
        Assert.Equal(Lcd.Color(0), _row[8]);
    }

    [Fact]
    public void Mode_4_Index_0_Shows_The_Backdrop()
    {
        _vram[1] = 1;
        Put16(_palette, 2, Red);
        Render(Bg2On | 4);
        Assert.Equal(Lcd.Color(Backdrop), _row[0]);
        Assert.Equal(Lcd.Color(Red), _row[1]);
    }

    [Theory]
    [InlineData(3)] // BG2 off
    [InlineData(6 | Bg2On)] // prohibited modes draw no background
    [InlineData(7 | Bg2On)]
    public void Without_A_Background_The_Backdrop_Shows_And_The_References_Step(int dispCnt)
    {
        RedLines();
        Render((ushort)dispCnt);
        Render((ushort)dispCnt, line: 1);
        Assert.Equal(Lcd.Color(Backdrop), _row[0]);
        Assert.Equal(0x200, _ppu.Registers.InternalY[0]);
    }

    [Fact]
    public void A_Background_No_Window_Shows_Is_Not_Drawn_But_The_References_Step()
    {
        RedLines();
        _io.Write16(VideoRegisters.Win0HOffset, 240);
        _io.Write16(VideoRegisters.Win0VOffset, 160);
        _io.Write16(VideoRegisters.WinInOffset, 0x0010); // OBJ only, inside and out
        _io.Write16(VideoRegisters.WinOutOffset, 0x0010);
        Render(Win0On | Bg2On | 3);
        Assert.Equal(Lcd.Color(Backdrop), _row[0]);
        Assert.Equal(0x100, _ppu.Registers.InternalY[0]);

        _io.Write16(VideoRegisters.WinInOffset, 0x0004);
        Render(Win0On | Bg2On | 3);
        Assert.Equal(Lcd.Color(Red), _row[0]);
    }

    [Fact]
    public void VBlank_Reloads_The_References()
    {
        Render(Bg2On | 3);
        Render(Bg2On | 3, line: 1);
        _ppu.OnVBlank();
        Assert.Equal(0, _ppu.Registers.InternalY[0]);
    }
}
