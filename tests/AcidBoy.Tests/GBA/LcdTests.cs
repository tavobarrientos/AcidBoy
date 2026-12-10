using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class LcdTests
{
    private const int Line = Lcd.CyclesPerLine, Frame = Lcd.CyclesPerLine * Lcd.Lines;
    private const ushort VBlankFlag = 1, HBlankFlag = 2, VCountFlag = 4;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly DmaTestBus _bus;
    private readonly Dma _dma;
    private readonly byte[] _palette = new byte[0x400];
    private readonly byte[] _vram = new byte[0x18000];
    private readonly byte[] _oam = new byte[0x400];
    private readonly Lcd _lcd;

    public LcdTests()
    {
        _interrupts.Attach(_io);
        _bus = new DmaTestBus(_scheduler);
        _dma = new Dma(_scheduler, _io, _interrupts, _bus);
        _lcd = new Lcd(_scheduler, _io, _interrupts, _dma, _palette, _vram, _oam);
    }

    private ushort DispStat => _io.Read16(0x004);
    private ushort VCount => _io.Read16(0x006);

    /// <summary>Lets time pass in small steps, as the CPU's accesses do, so events run on time.</summary>
    private void AdvanceTo(long cycle)
    {
        while (_scheduler.Now < cycle) _scheduler.Advance((int)Math.Min(4, cycle - _scheduler.Now));
    }

    private static void Put16(byte[] memory, int at, ushort value)
    {
        memory[at] = (byte)value;
        memory[at + 1] = (byte)(value >> 8);
    }

    private uint Pixel(int x, int y) => _lcd.FrameBuffer[y * Lcd.Width + x];

    [Fact]
    public void The_HBlank_Flag_Rises_At_Cycle_1006_And_Falls_With_The_Next_Line()
    {
        AdvanceTo(1005);
        Assert.Equal(0, DispStat & HBlankFlag);
        AdvanceTo(1006);
        Assert.Equal(HBlankFlag, DispStat & HBlankFlag);
        AdvanceTo(Line - 1);
        Assert.Equal(0, VCount);
        AdvanceTo(Line);
        Assert.Equal(1, VCount);
        Assert.Equal(0, DispStat & HBlankFlag);
    }

    [Fact]
    public void VBlank_Covers_Lines_160_To_226_And_Completes_The_Frame()
    {
        AdvanceTo(160L * Line - 1);
        Assert.Equal(159, VCount);
        Assert.Equal(0, DispStat & VBlankFlag);
        Assert.False(_lcd.FrameCompleted);

        AdvanceTo(160L * Line);
        Assert.Equal(160, VCount);
        Assert.Equal(VBlankFlag, DispStat & VBlankFlag);
        Assert.True(_lcd.FrameCompleted);

        AdvanceTo(226L * Line + 1100);
        Assert.Equal(VBlankFlag | HBlankFlag, DispStat & (VBlankFlag | HBlankFlag)); // HBlank toggles in VBlank too
        AdvanceTo(227L * Line);
        Assert.Equal(227, VCount);
        Assert.Equal(0, DispStat & VBlankFlag);

        AdvanceTo(Frame);
        Assert.Equal(0, VCount);
    }

    [Fact]
    public void Status_Flags_And_VCount_Are_Read_Only()
    {
        _io.Write16(0x004, 0xFFFF);
        Assert.Equal(0xFF38, DispStat & 0xFF3F);
        _io.Write16(0x006, 99);
        Assert.Equal(0, VCount);
    }

    [Fact]
    public void Enabled_Blank_Irqs_Are_Requested_At_Their_Edges()
    {
        _io.Write16(0x004, 0x0018); // VBlank and HBlank IRQs
        AdvanceTo(1006);
        Assert.Equal((ushort)GbaInterrupt.HBlank, _interrupts.Flags);
        _io.Write16(0x202, 0xFFFF);

        AdvanceTo(160L * Line);
        Assert.Equal((ushort)GbaInterrupt.VBlank, _interrupts.Flags & (ushort)GbaInterrupt.VBlank);
        _io.Write16(0x202, 0xFFFF);

        AdvanceTo(200L * Line + 1006); // GBATEK's DISPSTAT: HBlank conditions on hidden lines too
        Assert.Equal((ushort)GbaInterrupt.HBlank, _interrupts.Flags);
    }

    [Fact]
    public void Disabled_Irqs_Are_Not_Requested()
    {
        AdvanceTo(Frame);
        Assert.Equal(0, _interrupts.Flags);
    }

    [Fact]
    public void VCount_Match_Sets_The_Flag_For_That_Line_And_Requests_The_Irq()
    {
        _io.Write16(0x004, (5 << 8) | 0x20);
        AdvanceTo(5L * Line - 1);
        Assert.Equal(0, DispStat & VCountFlag);
        Assert.Equal(0, _interrupts.Flags);

        AdvanceTo(5L * Line);
        Assert.Equal(VCountFlag, DispStat & VCountFlag);
        Assert.Equal((ushort)GbaInterrupt.VCount, _interrupts.Flags);

        AdvanceTo(6L * Line);
        Assert.Equal(0, DispStat & VCountFlag);
    }

    [Fact]
    public void VCount_Match_On_Line_0_Fires_After_The_Wrap()
    {
        _io.Write16(0x004, 0x20);
        Assert.Equal(VCountFlag, DispStat & VCountFlag); // already on line 0: the flag, but no IRQ for a write
        Assert.Equal(0, _interrupts.Flags);

        AdvanceTo(Frame);
        Assert.Equal((ushort)GbaInterrupt.VCount, _interrupts.Flags);
    }

    [Fact]
    public void HBlank_Dma_Runs_Once_Per_Visible_Line_And_VBlank_Dma_Once_Per_Frame()
    {
        _io.Write16(0xB0, 0x0000); _io.Write16(0xB2, 0x0200); // DMA0: HBlank, repeat, fixed dest
        _io.Write16(0xB4, 0x0000); _io.Write16(0xB6, 0x0300);
        _io.Write16(0xB8, 1);
        _io.Write16(0xBA, 0x8000 | 0x2000 | 0x0200 | 0x0040);
        _io.Write16(0xD4, 0x0000); _io.Write16(0xD6, 0x0200); // DMA3: VBlank, repeat, fixed dest
        _io.Write16(0xD8, 0x0100); _io.Write16(0xDA, 0x0300);
        _io.Write16(0xDC, 1);
        _io.Write16(0xDE, 0x8000 | 0x1000 | 0x0200 | 0x0040);

        AdvanceTo(2L * Frame);

        Assert.Equal(2 * 160, _bus.Writes.Count(w => w.Address == 0x0300_0000));
        Assert.Equal(2, _bus.Writes.Count(w => w.Address == 0x0300_0100));
    }

    [Fact]
    public void A_Dma_Longer_Than_A_Line_Keeps_The_Lines_On_Time()
    {
        _io.Write16(0x004, 0x20 | (161 << 8));
        // A 1000-halfword VBlank copy takes about 2000 cycles: line 161 starts in the middle of it.
        _io.Write16(0xD6, 0x0200);
        _io.Write16(0xDA, 0x0300);
        _io.Write16(0xDC, 1000);
        _io.Write16(0xDE, 0x8000 | 0x1000);

        AdvanceTo(160L * Line);
        Assert.Equal(1000, _bus.Writes.Count);
        Assert.InRange(_scheduler.Now, 161L * Line + 1, 162L * Line - 1); // the CPU was stalled meanwhile
        Assert.Equal(161, VCount);
        Assert.Equal((ushort)GbaInterrupt.VCount, _interrupts.Flags & (ushort)GbaInterrupt.VCount);

        AdvanceTo(170L * Line - 1);
        Assert.Equal(169, VCount);
        AdvanceTo(170L * Line);
        Assert.Equal(170, VCount);
        AdvanceTo(Frame);
        Assert.Equal(0, VCount);
    }

    [Fact]
    public void Colors_Expand_From_Bgr555_To_Opaque_Rgba()
    {
        Assert.Equal(0xFFFF_FFFFu, Lcd.Color(0x7FFF));
        Assert.Equal(0xFF00_00FFu, Lcd.Color(0x001F));
        Assert.Equal(0xFF00_FF00u, Lcd.Color(0x03E0));
        Assert.Equal(0xFFFF_0000u, Lcd.Color(0x7C00));
        Assert.Equal(0xFF00_0000u, Lcd.Color(0x0000));
        Assert.Equal(0xFF84_4208u, Lcd.Color(0x4101)); // r=1, g=8, b=16
    }

    [Fact]
    public void Mode_3_Draws_The_Bitmap_Line_By_Line()
    {
        Put16(_vram, (10 * 240 + 7) * 2, 0x001F);
        Put16(_vram, (159 * 240 + 239) * 2, 0x7C00);
        _io.Write16(0x000, 0x0403); // mode 3, BG2

        AdvanceTo(Frame);

        Assert.Equal(0xFF00_00FFu, Pixel(7, 10));
        Assert.Equal(0xFFFF_0000u, Pixel(239, 159));
        Assert.Equal(0xFF00_0000u, Pixel(0, 0));
    }

    [Fact]
    public void Mode_4_Looks_Up_The_Palette_On_The_Selected_Page()
    {
        Put16(_palette, 0, 0x7FFF);   // backdrop
        Put16(_palette, 2 * 9, 0x03E0);
        _vram[3 * 240 + 4] = 9;
        _vram[0xA000 + 3 * 240 + 5] = 9;
        _io.Write16(0x000, 0x0404);

        AdvanceTo(Frame);
        Assert.Equal(0xFF00_FF00u, Pixel(4, 3));
        Assert.Equal(0xFFFF_FFFFu, Pixel(5, 3));

        _io.Write16(0x000, 0x0414); // page 1
        AdvanceTo(2L * Frame);
        Assert.Equal(0xFFFF_FFFFu, Pixel(4, 3));
        Assert.Equal(0xFF00_FF00u, Pixel(5, 3));
    }

    [Fact]
    public void Mode_5_Is_160_By_128_With_The_Backdrop_Around_It()
    {
        Put16(_palette, 0, 0x001F);
        Put16(_vram, 0xA000 + (127 * 160 + 159) * 2, 0x7C00);
        _io.Write16(0x000, 0x0415); // mode 5, page 1, BG2

        AdvanceTo(Frame);

        Assert.Equal(0xFFFF_0000u, Pixel(159, 127));
        Assert.Equal(0xFF00_0000u, Pixel(0, 0));
        Assert.Equal(0xFF00_00FFu, Pixel(160, 0));
        Assert.Equal(0xFF00_00FFu, Pixel(0, 128));
    }

    [Fact]
    public void Forced_Blank_Is_White()
    {
        _io.Write16(0x000, 0x0483);
        AdvanceTo(Frame);
        Assert.All(_lcd.FrameBuffer, p => Assert.Equal(0xFFFF_FFFFu, p));
    }

    [Theory]
    [InlineData(0x0003)] // mode 3 without BG2
    [InlineData(0x0006)] // prohibited mode 6
    [InlineData(0x0007)] // prohibited mode 7
    public void Other_Modes_Show_The_Backdrop(ushort dispCnt)
    {
        Put16(_palette, 0, 0x03E0);
        Put16(_vram, 0, 0x7FFF);
        _io.Write16(0x000, dispCnt);
        AdvanceTo(Frame);
        Assert.All(_lcd.FrameBuffer, p => Assert.Equal(0xFF00_FF00u, p));
    }

    [Fact]
    public void Dispcnt_Keeps_Its_Cgb_Bit_And_Green_Swap_Is_Stored()
    {
        _io.Write16(0x000, 0xFFFF);
        Assert.Equal(0xFFF7, _io.Read16(0x000));
        _io.Write16(0x002, 1);
        Assert.Equal(1, _io.Read16(0x002));
        Assert.Equal(1, _lcd.GreenSwap);
    }

    [Fact]
    public void The_Ppu_Owns_The_Bg_Window_And_Blend_Registers()
    {
        for (uint offset = 0x008; offset <= 0x054; offset += 2)
            Assert.True(_io.IsRegistered(offset), $"0x{offset:X3}");
    }
}
