using AcidBoy.GBA;
using AcidBoy.GBA.Video;

namespace AcidBoy.Tests.GBA;

public class VideoRegistersTests
{
    private readonly IoRegisters _io = new();
    private readonly VideoRegisters _regs;

    public VideoRegistersTests() => _regs = new VideoRegisters(_io);

    [Fact]
    public void Bg_Control_Reads_Back_And_Bit_13_Exists_Only_On_Bg2_And_Bg3()
    {
        _io.Write16(0x008, 0xFFFF);
        _io.Write16(0x00C, 0xFFFF);
        Assert.Equal(0xDFFF, _io.Read16(0x008));
        Assert.Equal(0xFFFF, _io.Read16(0x00C));
        Assert.Equal(0xFFFF, _regs.BgCnt[2]);
    }

    [Fact]
    public void Scroll_Registers_Are_Write_Only_And_Nine_Bits()
    {
        _io.Write16(0x014, 0xFFFF); // BG1HOFS
        _io.Write16(0x01E, 0x0123); // BG3VOFS
        Assert.Equal(0x1FF, _regs.BgHofs[1]);
        Assert.Equal(0x123, _regs.BgVofs[3]);
        Assert.Equal(0, _io.Read16(0x014));
    }

    [Fact]
    public void Affine_Parameters_Are_Signed()
    {
        _io.Write16(0x020, 0xFF00); // BG2PA = -1.0
        _io.Write16(0x036, 0x0080); // BG3PD = 0.5
        Assert.Equal(-256, _regs.Pa[0]);
        Assert.Equal(128, _regs.Pd[1]);
    }

    [Fact]
    public void Reference_Points_Are_28_Bit_Signed_And_Reload_The_Internal_Ones_On_Write()
    {
        _io.Write16(0x028, 0x0000); // BG2X low
        _io.Write16(0x02A, 0x0FFF); // BG2X high: bit 27 set, so negative
        Assert.Equal(unchecked((int)0xFFFF_0000), _regs.RefX[0]);
        Assert.Equal(_regs.RefX[0], _regs.InternalX[0]);

        _io.Write16(0x03C, 0x0100, 0x00FF); // BG3Y low byte only
        Assert.Equal(0, _regs.RefY[1]);
        _io.Write16(0x03C, 0x0100);
        Assert.Equal(0x100, _regs.InternalY[1]);
    }

    [Fact]
    public void Affine_Parameters_Start_As_The_Identity_Transform()
    {
        Assert.Equal([256, 256], _regs.Pa);
        Assert.Equal([256, 256], _regs.Pd);
        Assert.Equal([0, 0], _regs.Pb);
        Assert.Equal([0, 0], _regs.Pc);
    }

    [Fact]
    public void Internal_Reference_Points_Step_By_Pb_And_Pd_And_Reload_At_VBlank()
    {
        _io.Write16(0x028, 0x0100); // BG2X = 1.0
        _io.Write16(0x022, 0x0040); // BG2PB = 0.25
        _io.Write16(0x026, 0xFF80); // BG2PD = -0.5
        _regs.StepReferences();
        _regs.StepReferences();
        Assert.Equal(0x180, _regs.InternalX[0]);
        Assert.Equal(-0x100, _regs.InternalY[0]);
        _regs.LatchReferences();
        Assert.Equal(0x100, _regs.InternalX[0]);
        Assert.Equal(0, _regs.InternalY[0]);
    }

    [Fact]
    public void Window_And_Blend_Registers_Keep_Their_Readability_And_Masks()
    {
        _io.Write16(0x040, 0x10F0);
        _io.Write16(0x048, 0xFFFF);
        _io.Write16(0x04A, 0xFFFF);
        _io.Write16(0x04C, 0x3333);
        _io.Write16(0x050, 0xFFFF);
        _io.Write16(0x052, 0xFFFF);
        _io.Write16(0x054, 0xFFFF);
        Assert.Equal(0x10F0, _regs.Win0H);
        Assert.Equal(0, _io.Read16(0x040));
        Assert.Equal(0x3F3F, _io.Read16(0x048));
        Assert.Equal(0x3F3F, _io.Read16(0x04A));
        Assert.Equal(0x3333, _regs.Mosaic);
        Assert.Equal(0, _io.Read16(0x04C));
        Assert.Equal(0x3FFF, _io.Read16(0x050));
        Assert.Equal(0x1F1F, _io.Read16(0x052));
        Assert.Equal(0x1F, _regs.BldY);
        Assert.Equal(0, _io.Read16(0x054));
    }
}
