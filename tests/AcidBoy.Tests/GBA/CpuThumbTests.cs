using AcidBoy.GBA;
using static AcidBoy.GBA.Arm7Tdmi;
using static AcidBoy.Tests.GBA.ArmAsm;
using T = AcidBoy.Tests.GBA.ArmAsm.T;

namespace AcidBoy.Tests.GBA;

public class CpuThumbTests
{
    private const uint Code = CpuHarness.CodeAddress;
    private const uint Data = CpuHarness.DataAddress;

    [Fact]
    public void Format1_Shifts_By_Immediate()
    {
        var h = CpuHarness.Thumb(T.ShiftImm(Shift.Lsl, 1, 0, 4), T.ShiftImm(Shift.Lsr, 2, 0, 0), T.ShiftImm(Shift.Asr, 3, 0, 31));
        h.R[0] = 0x80000001;
        h.Run();
        Assert.Equal(0x10u, h.R[1]);
        Assert.False(h.Flag(FlagC));
        h.Run();
        Assert.Equal(0u, h.R[2]); // LSR #32
        Assert.True(h.Flag(FlagC));
        Assert.True(h.Flag(FlagZ));
        h.Run();
        Assert.Equal(0xFFFFFFFFu, h.R[3]);
    }

    [Fact]
    public void Format2_And_3_Add_Subtract_Move_Compare()
    {
        var h = CpuHarness.Thumb(T.Mov(0, 200), T.AddImm3(1, 0, 7), T.SubReg(2, 1, 0), T.Add(2, 250), T.Sub(2, 1),
            T.Cmp(2, 0xFF), T.AddReg(3, 0, 1), T.SubImm3(4, 3, 7));
        h.Run(8);

        Assert.Equal(207u, h.R[1]);
        Assert.Equal(256u, h.R[2]);
        Assert.False(h.Flag(FlagZ));
        Assert.True(h.Flag(FlagC)); // 256 - 255: no borrow
        Assert.Equal(407u, h.R[3]);
        Assert.Equal(400u, h.R[4]);
    }

    [Fact]
    public void Format4_Alu_Operations()
    {
        var h = CpuHarness.Thumb(
            T.Alu(T.AluOp.And, 0, 1),
            T.Alu(T.AluOp.Eor, 2, 1),
            T.Alu(T.AluOp.Lsl, 3, 4),
            T.Alu(T.AluOp.Ror, 5, 4),
            T.Alu(T.AluOp.Neg, 6, 1),
            T.Alu(T.AluOp.Mul, 7, 1),
            T.Alu(T.AluOp.Bic, 1, 4),
            T.Alu(T.AluOp.Mvn, 4, 4));
        (h.R[0], h.R[1], h.R[2], h.R[3], h.R[4], h.R[5], h.R[7]) = (0xFF, 0x0F, 0xF0, 1, 4, 0xF, 3);
        h.Run(8);

        Assert.Equal(0x0Fu, h.R[0]);
        Assert.Equal(0xFFu, h.R[2]);
        Assert.Equal(0x10u, h.R[3]);
        Assert.Equal(0xF0000000u, h.R[5]);
        Assert.Equal(unchecked((uint)-15), h.R[6]);
        Assert.Equal(45u, h.R[7]);
        Assert.Equal(0x0Bu, h.R[1]);
        Assert.Equal(~4u, h.R[4]);
        Assert.Equal(3, h.Bus.InternalCycles); // two register shifts + a 1-cycle multiply
    }

    [Fact]
    public void Format4_Adc_Sbc_Tst_Cmp_Cmn_And_Shifts_Over_32()
    {
        var h = CpuHarness.Thumb(T.Alu(T.AluOp.Cmp, 0, 0), T.Alu(T.AluOp.Adc, 1, 2), T.Alu(T.AluOp.Sbc, 1, 2),
            T.Alu(T.AluOp.Tst, 1, 2), T.Alu(T.AluOp.Cmn, 2, 2), T.Alu(T.AluOp.Lsr, 3, 4), T.Alu(T.AluOp.Asr, 5, 4));
        (h.R[1], h.R[2], h.R[3], h.R[4], h.R[5]) = (10, 5, 0x80000000, 32, 0x80000000);
        h.Run(2);
        Assert.Equal(16u, h.R[1]); // C set by CMP
        h.Run();
        Assert.Equal(10u, h.R[1]); // ADC left C clear: 16 - 5 - 1
        h.Run();
        Assert.True(h.Flag(FlagZ)); // 10 & 5 = 0
        h.Run();
        Assert.False(h.Flag(FlagC));
        h.Run(2);
        Assert.Equal(0u, h.R[3]);
        Assert.Equal(0xFFFFFFFFu, h.R[5]);
        Assert.True(h.Flag(FlagC));
    }

    [Fact]
    public void Format5_High_Registers_Add_Cmp_Mov()
    {
        var h = CpuHarness.Thumb(T.HiMov(8, 0), T.HiAdd(8, 1), T.HiCmp(8, 2), T.HiMov(3, 8), T.HiMov(4, Pc));
        (h.R[0], h.R[1], h.R[2]) = (100, 23, 123);
        h.Run(5);

        Assert.Equal(123u, h.R[8]);
        Assert.True(h.Flag(FlagZ));
        Assert.Equal(123u, h.R[3]);
        Assert.Equal(Code + 8 + 4, h.R[4]);
    }

    [Fact]
    public void Format5_Writing_Pc_Branches_In_Thumb()
    {
        var h = CpuHarness.Thumb(T.HiAdd(Pc, 0), T.Mov(1, 1), T.Mov(2, 2), T.Mov(3, 3));
        h.R[0] = 2;
        h.Run(2);
        Assert.True(h.Cpu.Thumb);
        Assert.Equal(0u, h.R[1]);
        Assert.Equal(0u, h.R[2]);
        Assert.Equal(3u, h.R[3]);
    }

    [Fact]
    public void Format6_Pc_Relative_Load_Aligns_Pc()
    {
        // At 0x1002, PC reads 0x1006, aligned to 0x1004; + 4 = 0x1008.
        var h = CpuHarness.Thumb(T.Mov(0, 0), T.LdrPc(1, 1), 0, 0, 0xBEEF, 0xDEAD);
        h.Run(2);
        Assert.Equal(0xDEADBEEFu, h.R[1]);
    }

    [Fact]
    public void Format7_And_8_Register_Offset_Transfers()
    {
        var h = CpuHarness.Thumb(
            T.TransferReg(0, 1, 0, 2),      // STR r1, [r0, r2]
            T.TransferReg(1, 1, 0, 3),      // STRB r1, [r0, r3]
            T.TransferReg(2, 4, 0, 2),      // LDR
            T.TransferReg(3, 5, 0, 3),      // LDRB
            T.TransferSigned(0, 1, 0, 3),   // STRH (odd address: aligned down)
            T.TransferSigned(1, 6, 0, 2),   // LDSB
            T.TransferSigned(2, 7, 0, 3),   // LDRH misaligned
            T.TransferSigned(3, 6, 0, 3));  // LDSH odd = LDSB
        (h.R[0], h.R[1], h.R[2], h.R[3]) = (Data, 0x1234_80F0, 4, 9);
        h.Run(4);
        Assert.Equal(0x1234_80F0u, h.R[4]);
        Assert.Equal(0xF0u, h.R[5]);
        h.Run(2);
        Assert.Equal(0x80F0u, (uint)h.Bus.Peek16(Data + 8));
        Assert.Equal(0xFFFFFFF0u, h.R[6]);
        h.Run(2);
        Assert.Equal(0xF0000080u, h.R[7]);
        Assert.Equal(0xFFFFFF80u, h.R[6]);
    }

    [Fact]
    public void Format9_10_11_Immediate_And_Stack_Transfers()
    {
        var h = CpuHarness.Thumb(T.Str(1, 0, 2), T.Ldr(2, 0, 2), T.Strb(1, 0, 1), T.Ldrb(3, 0, 1),
            T.Strh(1, 0, 6), T.Ldrh(4, 0, 6), T.StrSp(1, 3), T.LdrSp(5, 3));
        (h.R[0], h.R[1], h.R[Sp]) = (Data, 0xAABBCCDD, Data + 0x100);
        h.Run(8);

        Assert.Equal(0xAABBCCDDu, h.R[2]);
        Assert.Equal(0xDDu, h.R[3]);
        Assert.Equal(0xCCDDu, h.R[4]);
        Assert.Equal(0xAABBCCDDu, h.Bus.Peek32(Data + 0x10C));
        Assert.Equal(0xAABBCCDDu, h.R[5]);
    }

    [Fact]
    public void Format12_And_13_Address_Arithmetic()
    {
        var h = CpuHarness.Thumb(T.Mov(0, 0), T.AddPc(1, 2), T.AddSp(2, 1), T.AdjustSp(-16), T.AdjustSp(8));
        h.R[Sp] = 0x3000;
        h.Run(5);
        Assert.Equal(0x1004u + 8, h.R[1]); // PC 0x1006 aligned to 0x1004
        Assert.Equal(0x3004u, h.R[2]);
        Assert.Equal(0x2FF8u, h.R[Sp]);
    }

    [Fact]
    public void Format14_Push_And_Pop_With_Lr_And_Pc()
    {
        var h = CpuHarness.Thumb(T.Push(0b1010, lr: true), T.Pop(0b0101, pc: true));
        (h.R[1], h.R[3], h.R[Lr], h.R[Sp]) = (11, 33, 0x2001, 0x3000);
        h.Bus.LoadThumb(0x2000, T.Mov(7, 7));
        h.Run(2);

        Assert.Equal(11u, h.R[0]);
        Assert.Equal(33u, h.R[2]);
        Assert.Equal(0x3000u, h.R[Sp]);
        Assert.True(h.Cpu.Thumb); // POP PC does not change state on ARMv4
        Assert.Equal(0x2000u, h.Cpu.ExecutingAddress);
        h.Run();
        Assert.Equal(7u, h.R[7]);
    }

    [Fact]
    public void Format15_Ldmia_And_Stmia_With_Base_In_List()
    {
        var h = CpuHarness.Thumb(T.Stmia(0, 0b0110), T.Stmia(2, 0b0101), T.Ldmia(3, 0b1010));
        (h.R[0], h.R[1], h.R[2], h.R[3]) = (Data, 1, Data + 0x20, Data + 0x20);
        h.Run(3);

        Assert.Equal(Data + 8, h.R[0]);
        Assert.Equal(Data + 0x20, h.Bus.Peek32(Data + 4)); // r2 stored by the first STMIA
        Assert.Equal(Data + 8, h.Bus.Peek32(Data + 0x20));  // base first in the list: the old value
        Assert.Equal(Data + 8, h.R[1]);
        Assert.Equal(Data + 0x28, h.R[3]);                  // the loaded value wins over write-back
    }

    [Fact]
    public void Format16_Conditional_Branches()
    {
        var h = CpuHarness.Thumb(T.Cmp(0, 0), T.BCond(Cond.Ne, Code + 2, Code + 8), T.BCond(Cond.Eq, Code + 4, Code + 10),
            T.Mov(1, 1), T.Mov(1, 2), T.Mov(2, 3));
        h.Run(4);
        Assert.Equal(0u, h.R[1]);
        Assert.Equal(3u, h.R[2]);
    }

    [Fact]
    public void Format18_And_19_Branch_And_Branch_With_Link()
    {
        var (high, low) = T.Bl(Code + 2, Code + 0x400);
        var h = CpuHarness.Thumb(T.B(Code, Code + 2), high, low);
        h.Bus.LoadThumb(Code + 0x400, T.HiMov(Pc, Lr));
        h.Run(3);
        Assert.Equal(Code + 0x400, h.Cpu.ExecutingAddress);
        Assert.Equal((Code + 6) | 1, h.R[Lr]);

        h.Run(); // MOV PC, LR: back to the instruction after BL, still Thumb
        Assert.Equal(Code + 6, h.Cpu.ExecutingAddress);
    }

    [Fact]
    public void Bl_Can_Branch_Backwards()
    {
        var (high, low) = T.Bl(Code, Code - 0x200);
        var h = CpuHarness.Thumb(high, low).Run(2);
        Assert.Equal(Code - 0x200, h.Cpu.ExecutingAddress);
        Assert.Equal((Code + 4) | 1, h.R[Lr]);
    }

    [Fact]
    public void Bx_From_Thumb_To_Arm()
    {
        var h = CpuHarness.Thumb(T.Bx(0));
        h.R[0] = 0x2000;
        h.Bus.Load(0x2000, Mov(1, 0x44));
        h.Run(2);
        Assert.False(h.Cpu.Thumb);
        Assert.Equal(0x44u, h.R[1]);
    }
}
