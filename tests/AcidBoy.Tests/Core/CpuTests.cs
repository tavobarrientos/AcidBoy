using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Core.Hardware;

namespace AcidBoy.Tests.Core;

public class CpuTests
{
    private static GameBoy Run(byte[] program, int instructions)
    {
        var rom = TestRoms.Create(0x00, 2, program: program);
        var gb = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Dmg });
        for (int i = 0; i < instructions; i++) gb.Cpu.Step();
        return gb;
    }

    [Fact]
    public void Starts_In_Post_Boot_State()
    {
        var gb = Run([], 0);
        Assert.Equal(0x0100, gb.Cpu.PC);
        Assert.Equal(0xFFFE, gb.Cpu.SP);
        Assert.Equal(0x01B0, gb.Cpu.AF);
    }

    [Fact]
    public void Add_Sets_Half_Carry_And_Carry()
    {
        // LD A,0x8F ; ADD A,0x81
        var gb = Run([0x3E, 0x8F, 0xC6, 0x81], 2);
        Assert.Equal(0x10, gb.Cpu.A);
        Assert.Equal(0x30, gb.Cpu.F); // H and C
    }

    [Fact]
    public void Daa_Adjusts_Bcd_Addition()
    {
        // LD A,0x45 ; ADD A,0x38 ; DAA  -> 0x83
        var gb = Run([0x3E, 0x45, 0xC6, 0x38, 0x27], 3);
        Assert.Equal(0x83, gb.Cpu.A);
    }

    [Fact]
    public void Call_And_Ret_Use_The_Stack()
    {
        // 0x100: CALL 0x0110 ; 0x103: LD B,0x55 ; ... 0x110: LD C,0x66 ; RET
        var program = new byte[0x20];
        program[0x00] = 0xCD; program[0x01] = 0x10; program[0x02] = 0x01;
        program[0x03] = 0x06; program[0x04] = 0x55;
        program[0x10] = 0x0E; program[0x11] = 0x66;
        program[0x12] = 0xC9;

        var gb = Run(program, 4);
        Assert.Equal(0x55, gb.Cpu.B);
        Assert.Equal(0x66, gb.Cpu.C);
        Assert.Equal(0xFFFE, gb.Cpu.SP);
    }

    [Fact]
    public void Pop_Af_Masks_Low_Nibble_Of_F()
    {
        // LD BC,0x12FF ; PUSH BC ; POP AF
        var gb = Run([0x01, 0xFF, 0x12, 0xC5, 0xF1], 3);
        Assert.Equal(0x12F0, gb.Cpu.AF);
    }

    [Fact]
    public void Instruction_Timing_Advances_The_Bus()
    {
        var gb = Run([], 0);
        long before = gb.Bus.ElapsedDots;
        gb.Cpu.Step(); // NOP = 1 M-cycle (4 dots)
        Assert.Equal(4, gb.Bus.ElapsedDots - before);
    }

    [Fact]
    public void Vblank_Interrupt_Is_Serviced_When_Enabled()
    {
        // LD A,0x01 ; LDH (0xFF),A (IE = VBlank) ; EI ; loop: JR loop
        var gb = Run([0x3E, 0x01, 0xE0, 0xFF, 0xFB, 0x18, 0xFE], 0);
        gb.Interrupts.Flags = 0; // clear post-boot pending flags
        for (int i = 0; i < 4; i++) gb.Cpu.Step();
        Assert.True(gb.Cpu.Ime);

        gb.RunFrame(); // reaches VBlank
        for (int i = 0; i < 2; i++) gb.Cpu.Step();
        Assert.InRange(gb.Cpu.PC, 0x0040, 0x0041);
    }
}
