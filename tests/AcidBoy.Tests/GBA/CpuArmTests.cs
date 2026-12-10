using AcidBoy.GBA;
using static AcidBoy.GBA.Arm7Tdmi;
using static AcidBoy.Tests.GBA.ArmAsm;

namespace AcidBoy.Tests.GBA;

public class CpuArmTests
{
    private const uint Data = CpuHarness.DataAddress;

    // --- Data processing ------------------------------------------------------------------------------------

    [Fact]
    public void Mov_And_Add_Immediates_Write_Registers_And_Pc_Reads_Plus_8()
    {
        var h = CpuHarness.Arm(Mov(0, 0x12), Add(1, 0, Imm(0x3F00)), Mov(2, Reg(Pc))).Run(3);

        Assert.Equal(0x12u, h.R[0]);
        Assert.Equal(0x3F12u, h.R[1]);
        Assert.Equal(CpuHarness.CodeAddress + 8 + 8, h.R[2]);
        Assert.Equal(CpuHarness.CodeAddress + 12, h.Cpu.ExecutingAddress);
    }

    [Fact]
    public void Adds_Sets_Overflow_And_Negative()
    {
        var h = CpuHarness.Arm(Mvn(1, Imm(0x80000000)), Add(2, 1, Imm(1), s: true)).Run(2);

        Assert.Equal(0x80000000u, h.R[2]);
        Assert.True(h.Flag(FlagN));
        Assert.True(h.Flag(FlagV));
        Assert.False(h.Flag(FlagC));
        Assert.False(h.Flag(FlagZ));
    }

    [Fact]
    public void Subs_Carry_Means_No_Borrow()
    {
        var h = CpuHarness.Arm(Mov(0, 5), Sub(1, 0, Imm(3), s: true)).Run(2);
        Assert.Equal(2u, h.R[1]);
        Assert.True(h.Flag(FlagC));

        h = CpuHarness.Arm(Mov(0, 3), Sub(1, 0, Imm(5), s: true)).Run(2);
        Assert.Equal(unchecked((uint)-2), h.R[1]);
        Assert.False(h.Flag(FlagC));
        Assert.True(h.Flag(FlagN));
    }

    [Fact]
    public void Adc_Sbc_And_Rsc_Use_The_Carry()
    {
        var h = CpuHarness.Arm(
            Mvn(0, Imm(0)),                            // r0 = 0xFFFFFFFF
            Add(1, 0, Imm(1), s: true),                // 0, C = 1
            Data(Op.Adc, 2, 1, Imm(10)),               // 0 + 10 + 1
            Data(Op.Sbc, 3, 2, Imm(1)),                // 11 - 1 - 0 (C still set)
            Data(Op.Rsc, 4, 3, Imm(20), s: true)).Run(5); // 20 - 10 - 0

        Assert.Equal(11u, h.R[2]);
        Assert.Equal(10u, h.R[3]);
        Assert.Equal(10u, h.R[4]);
        Assert.True(h.Flag(FlagC));
    }

    [Fact]
    public void Test_Instructions_Set_Flags_Without_Writing()
    {
        var h = CpuHarness.Arm(Mov(0, 0xF0), Data(Op.Tst, 5, 0, Imm(0x0F), s: true)).Run(2);
        Assert.True(h.Flag(FlagZ));
        Assert.Equal(0u, h.R[5]);

        h = CpuHarness.Arm(Mov(0, 4), Cmp(0, Imm(4)), Data(Op.Cmn, 0, 0, Imm(4), s: true)).Run(2);
        Assert.True(h.Flag(FlagZ));
        Assert.True(h.Flag(FlagC));
        h.Run();
        Assert.False(h.Flag(FlagZ));
        Assert.Equal(4u, h.R[0]);

        h = CpuHarness.Arm(Mov(0, 0x80), Data(Op.Teq, 0, 0, Imm(0x80), s: true)).Run(2);
        Assert.True(h.Flag(FlagZ));
    }

    [Fact]
    public void Rotated_Immediate_Sets_Carry_Only_When_Rotated()
    {
        var h = CpuHarness.Arm(Mov(0, ImmRotated(2, 1), s: true)).Run();
        Assert.Equal(0x80000000u, h.R[0]);
        Assert.True(h.Flag(FlagC));

        h = CpuHarness.Arm(Mov(0, 0), Cmp(0, Imm(0)), Mov(1, ImmRotated(0x80, 0), s: true)).Run(3);
        Assert.True(h.Flag(FlagC)); // kept from CMP
        Assert.False(h.Flag(FlagZ));
    }

    [Theory]
    [InlineData(Shift.Lsl, 0, 0x80000001u, 0x80000001u, true)]   // LSL #0: value and carry unchanged
    [InlineData(Shift.Lsl, 1, 0x80000001u, 0x00000002u, true)]
    [InlineData(Shift.Lsr, 0, 0x80000001u, 0x00000000u, true)]   // LSR #32
    [InlineData(Shift.Lsr, 1, 0x80000001u, 0x40000000u, true)]
    [InlineData(Shift.Asr, 0, 0x80000000u, 0xFFFFFFFFu, true)]   // ASR #32
    [InlineData(Shift.Asr, 4, 0x80000010u, 0xF8000001u, false)]
    [InlineData(Shift.Ror, 0, 0x00000003u, 0x80000001u, true)]   // RRX with C = 1
    [InlineData(Shift.Ror, 4, 0x0000001Fu, 0xF0000001u, true)]
    public void Shift_By_Immediate(Shift shift, int amount, uint value, uint expected, bool carry)
    {
        var h = CpuHarness.Arm(Mov(1, Reg(1, shift, amount), s: true));
        h.R[1] = value;
        h.Cpu.Cpsr |= FlagC;
        h.Run();

        Assert.Equal(expected, h.R[1]);
        Assert.Equal(carry, h.Flag(FlagC));
    }

    [Theory]
    [InlineData(Shift.Lsl, 0, 0x00000001u, 0x00000001u, false)]  // by 0: carry unchanged (clear here)
    [InlineData(Shift.Lsl, 32, 0x00000001u, 0x00000000u, true)]
    [InlineData(Shift.Lsl, 33, 0xFFFFFFFFu, 0x00000000u, false)]
    [InlineData(Shift.Lsr, 32, 0x80000000u, 0x00000000u, true)]
    [InlineData(Shift.Lsr, 40, 0x80000000u, 0x00000000u, false)]
    [InlineData(Shift.Asr, 200, 0x80000000u, 0xFFFFFFFFu, true)]
    [InlineData(Shift.Ror, 32, 0x80000001u, 0x80000001u, true)]
    [InlineData(Shift.Ror, 36, 0x0000001Fu, 0xF0000001u, true)]
    [InlineData(Shift.Lsl, 0x100, 0x00000001u, 0x00000001u, false)] // only the low byte counts
    public void Shift_By_Register(Shift shift, int amount, uint value, uint expected, bool carry)
    {
        var h = CpuHarness.Arm(Mov(1, RegShift(1, shift, 2), s: true));
        h.R[1] = value;
        h.R[2] = (uint)amount;
        h.Run();

        Assert.Equal(expected, h.R[1]);
        Assert.Equal(carry, h.Flag(FlagC));
        Assert.Equal(1, h.Bus.InternalCycles);
    }

    [Fact]
    public void Shift_By_Register_Reads_Pc_As_Plus_12()
    {
        var h = CpuHarness.Arm(Mov(0, RegShift(Pc, Shift.Lsl, 2)), Data(Op.Add, 1, Pc, RegShift(2, Shift.Lsl, 2)));
        h.Run(2);
        Assert.Equal(CpuHarness.CodeAddress + 12, h.R[0]);
        Assert.Equal(CpuHarness.CodeAddress + 4 + 12, h.R[1]);
    }

    [Fact]
    public void Data_Processing_To_Pc_Branches()
    {
        var h = CpuHarness.Arm(Add(Pc, Pc, Imm(4)), Mov(0, 1), Mov(0, 2), Mov(1, 3)).Run(2);
        Assert.Equal(0u, h.R[0]);
        Assert.Equal(3u, h.R[1]);
    }

    // --- Multiply -------------------------------------------------------------------------------------------

    [Fact]
    public void Mul_And_Mla()
    {
        var h = CpuHarness.Arm(Mov(1, 7), Mov(2, 6), Mov(3, 100), Mul(0, 1, 2, s: true), Mla(4, 1, 2, 3)).Run(5);
        Assert.Equal(42u, h.R[0]);
        Assert.Equal(142u, h.R[4]);
        Assert.False(h.Flag(FlagZ));
        Assert.False(h.Flag(FlagN));
    }

    [Theory]
    [InlineData(0x000000FFu, 1)]
    [InlineData(0xFFFFFF00u, 1)]
    [InlineData(0x0000FFFFu, 2)]
    [InlineData(0xFFFF0000u, 2)]
    [InlineData(0x00FFFFFFu, 3)]
    [InlineData(0x12345678u, 4)]
    public void Mul_Terminates_Early_By_The_Multipliers_Bytes(uint multiplier, int cycles)
    {
        var h = CpuHarness.Arm(Mul(0, 1, 2));
        h.R[1] = 3;
        h.R[2] = multiplier;
        h.Run();
        Assert.Equal(cycles, h.Bus.InternalCycles);
        Assert.Equal(unchecked(multiplier * 3), h.R[0]);
    }

    [Fact]
    public void Long_Multiplies()
    {
        var h = CpuHarness.Arm(MulLong(0, 1, 2, 3, signed: false, accumulate: false));
        h.R[2] = 0xFFFFFFFF;
        h.R[3] = 0xFFFFFFFF;
        h.Run();
        Assert.Equal(1u, h.R[0]);
        Assert.Equal(0xFFFFFFFEu, h.R[1]);
        Assert.Equal(5, h.Bus.InternalCycles); // unsigned: all-ones bytes don't terminate early

        h = CpuHarness.Arm(MulLong(0, 1, 2, 3, signed: true, accumulate: false, s: true));
        h.R[2] = 0xFFFFFFFF; // -1
        h.R[3] = 5;
        h.Run();
        Assert.Equal(unchecked((uint)-5), h.R[0]);
        Assert.Equal(0xFFFFFFFFu, h.R[1]);
        Assert.True(h.Flag(FlagN));
        Assert.Equal(2, h.Bus.InternalCycles);

        h = CpuHarness.Arm(MulLong(0, 1, 2, 3, signed: false, accumulate: true));
        h.R[0] = 0xFFFFFFFF;
        h.R[1] = 1;
        h.R[2] = 2;
        h.R[3] = 3;
        h.Run();
        Assert.Equal(5u, h.R[0]);
        Assert.Equal(2u, h.R[1]);
        Assert.Equal(3, h.Bus.InternalCycles);

        h = CpuHarness.Arm(MulLong(0, 1, 2, 3, signed: true, accumulate: true));
        h.R[0] = 10;
        h.R[1] = 0;
        h.R[2] = unchecked((uint)-3);
        h.R[3] = 2;
        h.Run();
        Assert.Equal(4u, h.R[0]);
        Assert.Equal(0u, h.R[1]);
    }

    // --- Single data transfer -------------------------------------------------------------------------------

    [Fact]
    public void Ldr_And_Str_With_Pre_And_Post_Indexing()
    {
        var h = CpuHarness.Arm(
            Str(1, 0, 4),                               // [r0+4] = r1
            Ldr(2, 0, 4, writeBack: true),              // r2 = [r0+4], r0 += 4
            Str(1, 0, -4, pre: false),                  // [r0] = r1, r0 -= 4
            Ldr(3, 0, 8, pre: false));                  // r3 = [r0], r0 += 8
        h.R[0] = Data;
        h.R[1] = 0xCAFEBABE;
        h.Run(4);

        Assert.Equal(0xCAFEBABEu, h.Bus.Peek32(Data + 4));
        Assert.Equal(0xCAFEBABEu, h.R[2]);
        Assert.Equal(Data + 8, h.R[0]);
        Assert.Equal(0u, h.R[3]);
    }

    [Theory]
    [InlineData(0u, 0x44332211u)]
    [InlineData(1u, 0x11443322u)]
    [InlineData(2u, 0x22114433u)]
    [InlineData(3u, 0x33221144u)]
    public void Unaligned_Ldr_Rotates_The_Word(uint misalignment, uint expected)
    {
        var h = CpuHarness.Arm(Ldr(1, 0));
        h.Bus.Poke32(Data, 0x44332211);
        h.R[0] = Data + misalignment;
        h.Run();
        Assert.Equal(expected, h.R[1]);
    }

    [Fact]
    public void Byte_Transfers_And_Register_Offsets()
    {
        var h = CpuHarness.Arm(Strb(1, 0, 1), Ldrb(2, 0, 1), TransferReg(true, 3, 0, 4, Shift.Lsl, 2),
            TransferReg(false, 1, 0, 4, Shift.Lsr, 0, up: false));
        h.Bus.Poke32(Data + 8, 0x1234);
        h.R[0] = Data;
        h.R[1] = 0x1FF;
        h.R[4] = 2;
        h.Run(4);

        Assert.Equal(0xFFu, h.R[2]);
        Assert.Equal(0x1234u, h.R[3]);
        Assert.Equal(0x1FFu, h.Bus.Peek32(Data)); // LSR #32 makes the offset 0
    }

    [Fact]
    public void Str_Pc_Stores_Plus_12_And_Ldr_Pc_Branches()
    {
        var h = CpuHarness.Arm(Str(Pc, 0), Ldr(Pc, 0, 4), Mov(1, 1), Mov(1, 2));
        h.R[0] = Data;
        h.Bus.Poke32(Data + 4, CpuHarness.CodeAddress + 12);
        h.Run(3);

        Assert.Equal(CpuHarness.CodeAddress + 12, h.Bus.Peek32(Data));
        Assert.Equal(2u, h.R[1]);
    }

    [Fact]
    public void Load_Into_The_Base_Beats_Write_Back()
    {
        var h = CpuHarness.Arm(Ldr(0, 0, 4, pre: false));
        h.R[0] = Data;
        h.Bus.Poke32(Data, 0x77);
        h.Run();
        Assert.Equal(0x77u, h.R[0]);
    }

    [Fact]
    public void Halfword_And_Signed_Loads()
    {
        var h = CpuHarness.Arm(
            HalfTransfer(HalfKind.Strh, 1, 0, 2),
            HalfTransfer(HalfKind.Ldrh, 2, 0, 2),
            HalfTransfer(HalfKind.Ldrh, 3, 0, 3),           // misaligned: rotated
            HalfTransfer(HalfKind.Ldrsb, 4, 0, 3),
            HalfTransfer(HalfKind.Ldrsh, 5, 0, 2),
            HalfTransfer(HalfKind.Ldrsh, 6, 0, 3),          // odd: as LDRSB
            HalfTransfer(HalfKind.Ldrh, 7, 0, 0x12, pre: false));
        h.R[0] = Data;
        h.R[1] = 0x1234_8899;
        h.Run(7);

        Assert.Equal(0x8899u, (uint)h.Bus.Peek16(Data + 2));
        Assert.Equal(0x8899u, h.R[2]);
        Assert.Equal(0x99000088u, h.R[3]);
        Assert.Equal(0xFFFFFF88u, h.R[4]);
        Assert.Equal(0xFFFF8899u, h.R[5]);
        Assert.Equal(0xFFFFFF88u, h.R[6]);
        Assert.Equal(Data + 0x12, h.R[0]);
    }

    // --- Block transfers ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, true, 0x8000u, 0x800Cu)]   // IA
    [InlineData(true, true, 0x8004u, 0x800Cu)]    // IB
    [InlineData(false, false, 0x7FF8u, 0x7FF4u)]  // DA
    [InlineData(true, false, 0x7FF4u, 0x7FF4u)]   // DB
    public void Stm_And_Ldm_Addressing_Modes(bool pre, bool up, uint lowest, uint final)
    {
        var h = CpuHarness.Arm(Block(false, 0, List(1, 2, 3), pre, up, writeBack: true));
        h.R[0] = Data;
        (h.R[1], h.R[2], h.R[3]) = (11, 22, 33);
        h.Run();

        Assert.Equal(final, h.R[0]);
        Assert.Equal(11u, h.Bus.Peek32(lowest));
        Assert.Equal(22u, h.Bus.Peek32(lowest + 4));
        Assert.Equal(33u, h.Bus.Peek32(lowest + 8));

        var l = CpuHarness.Arm(Block(true, 0, List(4, 5, 6), pre, up, writeBack: true));
        Array.Copy(h.Bus.Memory, l.Bus.Memory, 0x9000);
        l.R[0] = Data;
        l.Run();
        Assert.Equal((11u, 22u, 33u), (l.R[4], l.R[5], l.R[6]));
        Assert.Equal(final, l.R[0]);
    }

    [Fact]
    public void Empty_List_Transfers_Pc_And_Moves_The_Base_By_0x40()
    {
        var h = CpuHarness.Arm(Block(false, 0, 0, pre: false, up: true, writeBack: true));
        h.R[0] = Data;
        h.Run();
        Assert.Equal(CpuHarness.CodeAddress + 12, h.Bus.Peek32(Data));
        Assert.Equal(Data + 0x40, h.R[0]);

        h = CpuHarness.Arm(Block(false, 0, 0, pre: true, up: false, writeBack: true));
        h.R[0] = Data;
        h.Run();
        Assert.Equal(CpuHarness.CodeAddress + 12, h.Bus.Peek32(Data - 0x40));
        Assert.Equal(Data - 0x40, h.R[0]);

        h = CpuHarness.Arm(Block(true, 0, 0, pre: false, up: true, writeBack: true));
        h.R[0] = Data;
        h.Bus.Poke32(Data, 0x2000);
        h.Run();
        Assert.Equal(0x2000u, h.Cpu.ExecutingAddress);
        Assert.Equal(Data + 0x40, h.R[0]);
    }

    [Fact]
    public void Stm_Stores_The_Old_Base_Only_When_It_Is_First()
    {
        var h = CpuHarness.Arm(Block(false, 1, List(1, 2), pre: false, up: true, writeBack: true));
        h.R[1] = Data;
        h.Run();
        Assert.Equal(Data, h.Bus.Peek32(Data));

        h = CpuHarness.Arm(Block(false, 2, List(1, 2), pre: false, up: true, writeBack: true));
        h.R[2] = Data;
        h.Run();
        Assert.Equal(Data + 8, h.Bus.Peek32(Data + 4));
    }

    [Fact]
    public void Ldm_With_The_Base_In_The_List_Keeps_The_Loaded_Value()
    {
        var h = CpuHarness.Arm(Block(true, 1, List(0, 1, 2), pre: false, up: true, writeBack: true));
        h.R[1] = Data;
        h.Bus.Load(Data, 10, 20, 30);
        h.Run();
        Assert.Equal((10u, 20u, 30u), (h.R[0], h.R[1], h.R[2]));
    }

    [Fact]
    public void Stm_With_S_Stores_The_User_Bank()
    {
        var h = CpuHarness.Arm(CpuMode.Irq, Block(false, 0, List(13, 14), pre: false, up: true, s: true));
        h.Cpu.SetBankedRegister(CpuMode.User, 13, 0x1313);
        h.Cpu.SetBankedRegister(CpuMode.User, 14, 0x1414);
        h.R[13] = 0xAAAA;
        h.R[0] = Data;
        h.Run();
        Assert.Equal(0x1313u, h.Bus.Peek32(Data));
        Assert.Equal(0x1414u, h.Bus.Peek32(Data + 4));

        var l = CpuHarness.Arm(CpuMode.Irq, Block(true, 0, List(13), pre: false, up: true, s: true));
        l.R[0] = Data;
        l.R[13] = 0xAAAA;
        l.Bus.Poke32(Data, 0x5555);
        l.Run();
        Assert.Equal(0xAAAAu, l.R[13]);
        Assert.Equal(0x5555u, l.Cpu.GetBankedRegister(CpuMode.System, 13));
    }

    [Fact]
    public void Ldm_With_S_And_Pc_Restores_Cpsr()
    {
        var h = CpuHarness.Arm(CpuMode.Supervisor, Block(true, 0, List(Pc), pre: false, up: true, s: true));
        h.R[0] = Data;
        h.Bus.Poke32(Data, 0x2001);
        h.Bus.LoadThumb(0x2000, ArmAsm.T.Mov(3, 9));
        h.Cpu.Spsr = (uint)CpuMode.User | FlagT | FlagZ;
        h.Run(2);

        Assert.Equal(CpuMode.User, h.Cpu.Mode);
        Assert.True(h.Cpu.Thumb);
        Assert.Equal(9u, h.R[3]);
    }

    // --- Swap, PSR transfers, branches ---------------------------------------------------------------------

    [Fact]
    public void Swp_And_Swpb()
    {
        var h = CpuHarness.Arm(Swp(1, 2, 0), Swp(3, 4, 0, byteAccess: true));
        h.R[0] = Data;
        h.R[2] = 0x11223344;
        h.R[4] = 0xAB;
        h.Bus.Poke32(Data, 0xDEADBEEF);
        h.Run(2);

        Assert.Equal(0xDEADBEEFu, h.R[1]);
        Assert.Equal(0x44u, h.R[3]);
        Assert.Equal(0x112233ABu, h.Bus.Peek32(Data));
    }

    [Fact]
    public void Mrs_And_Msr_With_Field_Masks()
    {
        var h = CpuHarness.Arm(CpuMode.Supervisor, Mrs(0), Msr(1, fields: 0x8), Msr(2, fields: 0x1), Mrs(3), Msr(4, spsr: true), Mrs(5, spsr: true));
        h.R[1] = 0xF0000000 | (uint)CpuMode.Irq;
        h.R[2] = (uint)CpuMode.Irq | FlagI;
        h.R[4] = 0x12345678;
        h.R[13] = 0x3000;
        h.Run(2);
        Assert.Equal((uint)CpuMode.Supervisor, h.R[0] & 0xFF);
        Assert.Equal(CpuMode.Supervisor, h.Cpu.Mode); // control field not written
        Assert.True(h.Flag(FlagN));

        h.Run();
        Assert.Equal(CpuMode.Irq, h.Cpu.Mode);
        Assert.NotEqual(0x3000u, h.R[13]);
        h.Run(3);
        Assert.Equal(0xF0000000u | (uint)CpuMode.Irq | FlagI, h.R[3]);
        Assert.Equal(0x12345678u, h.R[5]);
    }

    [Fact]
    public void User_Mode_Msr_Writes_Only_The_Flags()
    {
        var h = CpuHarness.Arm(CpuMode.User, Msr(0));
        h.R[0] = 0x80000000 | (uint)CpuMode.Supervisor;
        h.Run();
        Assert.Equal(CpuMode.User, h.Cpu.Mode);
        Assert.True(h.Flag(FlagN));

        h = CpuHarness.Arm(CpuMode.User, MsrImm(0x40000000));
        h.Run();
        Assert.True(h.Flag(FlagZ));
    }

    [Fact]
    public void Branch_And_Link_And_Conditions()
    {
        const uint start = CpuHarness.CodeAddress;
        var h = CpuHarness.Arm(
            Cmp(0, Imm(1)),                             // r0 = 0: Z clear
            B(start + 4, start + 16, cond: Cond.Eq),    // not taken
            B(start + 8, start + 20, link: true),       // taken
            Mov(1, 1),
            Mov(2, 2),
            Mov(3, 3));
        h.Run(4);

        Assert.Equal(start + 12, h.R[Lr]);
        Assert.Equal(0u, h.R[1]);
        Assert.Equal(0u, h.R[2]);
        Assert.Equal(3u, h.R[3]);
    }

    [Fact]
    public void Bx_Switches_To_Thumb_And_Back()
    {
        var h = CpuHarness.Arm(Bx(0));
        h.R[0] = 0x2001;
        h.Bus.LoadThumb(0x2000, ArmAsm.T.Mov(1, 5), ArmAsm.T.Bx(Pc), 0);
        h.Bus.Load(0x2004, Mov(2, 6));
        h.Run();
        Assert.True(h.Cpu.Thumb);
        Assert.Equal(0x2000u, h.Cpu.ExecutingAddress);

        h.Run(3);
        Assert.False(h.Cpu.Thumb);
        Assert.Equal(5u, h.R[1]);
        Assert.Equal(6u, h.R[2]);
    }

    [Fact]
    public void Never_Condition_Does_Not_Execute()
    {
        var h = CpuHarness.Arm(Mov(0, 1, Cond.Nv)).Run();
        Assert.Equal(0u, h.R[0]);
    }

    private static uint Mvn(int rd, Operand operand) => Data(Op.Mvn, rd, 0, operand);

    [Fact]
    public void Ldr_From_Pc_Reads_Plus_8()
    {
        var h = CpuHarness.Arm(Ldr(0, Pc, 4), Nop, Nop, 0x12345678).Run();
        Assert.Equal(0x12345678u, h.R[0]);
    }

    [Fact]
    public void S_To_Pc_In_User_Mode_Sets_The_Flags()
    {
        // User and System have no SPSR to restore: MOVS PC sets N, Z and C as any MOVS.
        var h = CpuHarness.Arm(CpuMode.User, Data(Op.Mov, Pc, 0, Imm(0), s: true));
        h.Run();
        Assert.True(h.Flag(FlagZ));
        Assert.Equal(CpuMode.User, h.Cpu.Mode);
        Assert.Equal(0u, h.Cpu.ExecutingAddress);
    }

    [Fact]
    public void Msr_Keeps_Mode_Bit_4_Set()
    {
        var h = CpuHarness.Arm(CpuMode.Supervisor, Msr(0, fields: 1));
        h.R[0] = 0x02; // IRQ without bit 4
        h.Run();
        Assert.Equal(CpuMode.Irq, h.Cpu.Mode);
    }

    [Fact]
    public void Multiplies_And_Swp_Read_Pc_As_Plus_12()
    {
        var h = CpuHarness.Arm(Mla(0, 1, 2, Pc));
        (h.R[1], h.R[2]) = (0, 0);
        h.Run();
        Assert.Equal(CpuHarness.CodeAddress + 12, h.R[0]);

        h = CpuHarness.Arm(Swp(1, Pc, 0));
        h.R[0] = Data;
        h.Run();
        Assert.Equal(CpuHarness.CodeAddress + 12, h.Bus.Peek32(Data));
    }
}
