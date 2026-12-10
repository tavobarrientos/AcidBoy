using AcidBoy.GBA;
using static AcidBoy.Tests.GBA.ArmAsm;
using T = AcidBoy.Tests.GBA.ArmAsm.T;
using BusAccess = AcidBoy.Tests.GBA.TestArmBus.BusAccess;

namespace AcidBoy.Tests.GBA;

/// <summary>Cycle counts from GBATEK "ARM CPU Instruction Cycle Times"; each includes the instruction's own fetch.</summary>
public class CpuTimingTests
{
    private const uint Code = CpuHarness.CodeAddress;
    private const uint Data = CpuHarness.DataAddress;

    private static (long N, long S, long I) Cycles(CpuHarness h) =>
        (h.Bus.NonSequentialCycles, h.Bus.SequentialCycles, h.Bus.InternalCycles);

    [Fact]
    public void Data_Processing_Is_1S_Plus_1I_For_A_Register_Shift()
    {
        var h = CpuHarness.Arm(Mov(0, 1)).Run();
        Assert.Equal((0L, 1L, 0L), Cycles(h));

        h = CpuHarness.Arm(Mov(0, RegShift(1, Shift.Lsl, 2))).Run();
        Assert.Equal((0L, 1L, 1L), Cycles(h));
    }

    [Fact]
    public void Branch_Is_2S_Plus_1N()
    {
        var h = CpuHarness.Arm(B(Code, Code + 0x100));
        h.Bus.Record = true;
        h.Run();

        Assert.Equal((1L, 2L, 0L), Cycles(h));
        Assert.Equal(
            [
                new BusAccess(false, 4, Code + 8, 0, Access.Sequential | Access.Code),
                new BusAccess(false, 4, Code + 0x100, 0, Access.NonSequential | Access.Code),
                new BusAccess(false, 4, Code + 0x104, 0, Access.Sequential | Access.Code),
            ],
            h.Bus.Accesses);
    }

    [Fact]
    public void Ldr_Is_1S_1N_1I_And_The_Next_Fetch_Is_Nonsequential()
    {
        var h = CpuHarness.Arm(Ldr(1, 0), Nop);
        h.R[0] = Data;
        h.Bus.Record = true;
        h.Run();
        Assert.Equal((1L, 1L, 1L), Cycles(h));

        h.Run();
        Assert.Equal(Access.NonSequential | Access.Code, h.Bus.Accesses[^1].Access);
    }

    [Fact]
    public void Ldr_Into_Pc_Adds_The_Refill()
    {
        var h = CpuHarness.Arm(Ldr(Pc, 0));
        h.R[0] = Data;
        h.Bus.Poke32(Data, 0x2000);
        h.Run();
        Assert.Equal((2L, 2L, 1L), Cycles(h)); // 2S + 2N + 1I
    }

    [Fact]
    public void Stm_Uses_One_N_Then_Sequential_Accesses()
    {
        var h = CpuHarness.Arm(Block(false, 0, List(1, 2, 3, 4), pre: false, up: true));
        h.R[0] = Data;
        h.Bus.Record = true;
        h.Run();

        Assert.Equal((1L, 4L, 0L), Cycles(h));
        Assert.Equal(
            [Access.NonSequential, Access.Sequential, Access.Sequential, Access.Sequential],
            h.Bus.Accesses.Where(a => a.Write).Select(a => a.Access));
    }

    [Fact]
    public void Ldm_Is_nS_1N_1I()
    {
        var h = CpuHarness.Arm(Block(true, 0, List(1, 2, 3), pre: false, up: true));
        h.R[0] = Data;
        h.Run();
        Assert.Equal((1L, 3L, 1L), Cycles(h));
    }

    [Fact]
    public void Multiply_Long_Accumulate_Adds_Two_Internal_Cycles()
    {
        var h = CpuHarness.Arm(MulLong(0, 1, 2, 3, signed: true, accumulate: true));
        h.R[3] = 0x12345678;
        h.Run();
        Assert.Equal((0L, 1L, 6L), Cycles(h));
    }

    [Fact]
    public void Thumb_Fetches_Halfwords()
    {
        var h = CpuHarness.Thumb(T.Mov(0, 1), T.B(Code + 2, Code + 0x20));
        h.Bus.Record = true;
        h.Run(2);
        Assert.All(h.Bus.Accesses, a => Assert.Equal(2, a.Width));
        Assert.Equal((1L, 3L, 0L), Cycles(h));
    }

    [Fact]
    public void Irq_Entry_Refills_The_Pipeline()
    {
        var h = CpuHarness.Arm(Nop);
        h.Bus.IrqLine = true;
        h.Run();
        Assert.Equal((1L, 1L, 0L), Cycles(h));
    }

    [Fact]
    public void Internal_Cycles_Make_The_Next_Fetch_Nonsequential()
    {
        var h = CpuHarness.Arm(Mov(0, RegShift(1, Shift.Lsl, 2)), Mul(3, 1, 2), Mov(0, 1), Nop);
        h.Bus.Record = true;
        h.Run(4);

        var fetches = h.Bus.Accesses.Where(a => (a.Access & Access.Code) != 0).Select(a => a.Access & Access.Sequential).ToArray();
        Assert.Equal([Access.Sequential, Access.NonSequential, Access.NonSequential, Access.Sequential], fetches);

        var t = CpuHarness.Thumb(T.Alu(T.AluOp.Lsl, 0, 1), T.Mov(0, 1));
        t.Bus.Record = true;
        t.Run(2);
        Assert.Equal(Access.NonSequential | Access.Code, t.Bus.Accesses[^1].Access);
    }
}
