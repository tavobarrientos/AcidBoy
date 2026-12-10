using AcidBoy.GBA;
using static AcidBoy.GBA.Arm7Tdmi;
using static AcidBoy.Tests.GBA.ArmAsm;
using T = AcidBoy.Tests.GBA.ArmAsm.T;

namespace AcidBoy.Tests.GBA;

public class CpuExceptionTests
{
    private const uint Code = CpuHarness.CodeAddress;

    private sealed class RecordingSwiHandler(Func<Arm7Tdmi, int, bool> handle) : ISwiHandler
    {
        public List<(int Function, uint Address)> Calls { get; } = [];

        public bool HandleSwi(Arm7Tdmi cpu, int function)
        {
            Calls.Add((function, cpu.ExecutingAddress));
            return handle(cpu, function);
        }
    }

    [Fact]
    public void Irq_In_Arm_Saves_State_And_Subs_Pc_Lr_4_Returns()
    {
        var h = CpuHarness.Arm(Mov(0, 1), Mov(1, 2), Mov(2, 3));
        h.Bus.Load(0x18, Mov(5, 5), Sub(Pc, Lr, Imm(4), s: true));
        h.Run();
        h.Bus.IrqLine = true;
        h.Run();

        Assert.Equal(CpuMode.Irq, h.Cpu.Mode);
        Assert.True(h.Flag(FlagI));
        Assert.Equal(0x18u, h.Cpu.ExecutingAddress);
        Assert.Equal(Code + 4 + 4, h.R[Lr]);
        Assert.Equal((uint)CpuMode.System, h.Cpu.Spsr);

        h.Run(); // the handler runs with IRQs masked
        h.Bus.IrqLine = false;
        h.Run();
        Assert.Equal(CpuMode.System, h.Cpu.Mode);
        Assert.False(h.Flag(FlagI));
        Assert.Equal(Code + 4, h.Cpu.ExecutingAddress);
        h.Run(2);
        Assert.Equal((1u, 2u, 3u, 5u), (h.R[0], h.R[1], h.R[2], h.R[5]));
    }

    [Fact]
    public void Irq_In_Thumb_Sets_Lr_To_Next_Plus_4_And_Returns_To_Thumb()
    {
        var h = CpuHarness.Thumb(T.Mov(0, 1), T.Mov(1, 2), T.Mov(2, 3));
        h.Bus.Load(0x18, Sub(Pc, Lr, Imm(4), s: true));
        h.Run();
        h.Bus.IrqLine = true;
        h.Run();

        Assert.False(h.Cpu.Thumb);
        Assert.Equal(Code + 2 + 4, h.R[Lr]);
        Assert.Equal(FlagT, h.Cpu.Spsr & FlagT);

        h.Bus.IrqLine = false;
        h.Run();
        Assert.True(h.Cpu.Thumb);
        Assert.Equal(Code + 2, h.Cpu.ExecutingAddress);
        h.Run(2);
        Assert.Equal(3u, h.R[2]);
    }

    [Fact]
    public void Irq_Is_Masked_By_The_I_Bit()
    {
        var h = CpuHarness.Arm(Mov(0, 1));
        h.Cpu.Cpsr |= FlagI;
        h.Bus.IrqLine = true;
        h.Run();
        Assert.Equal(1u, h.R[0]);
        Assert.Equal(CpuMode.System, h.Cpu.Mode);
    }

    [Fact]
    public void Swi_Enters_Supervisor_And_Movs_Pc_Lr_Returns()
    {
        var h = CpuHarness.Arm(Swi(0x050000), Mov(0, 7));
        h.Bus.Load(0x08, Data(Op.Mov, Pc, 0, Reg(Lr), s: true));
        h.Run();

        Assert.Equal(CpuMode.Supervisor, h.Cpu.Mode);
        Assert.True(h.Flag(FlagI));
        Assert.Equal(Code + 4, h.R[Lr]);
        Assert.Equal(0x08u, h.Cpu.ExecutingAddress);

        h.Run(2);
        Assert.Equal(CpuMode.System, h.Cpu.Mode);
        Assert.Equal(7u, h.R[0]);
    }

    [Fact]
    public void Thumb_Swi_Saves_The_Next_Instruction()
    {
        var h = CpuHarness.Thumb(T.Swi(3), T.Mov(0, 9));
        h.Bus.Load(0x08, Data(Op.Mov, Pc, 0, Reg(Lr), s: true));
        h.Run();
        Assert.Equal(Code + 2, h.R[Lr]);
        Assert.False(h.Cpu.Thumb);
        h.Run(2);
        Assert.True(h.Cpu.Thumb);
        Assert.Equal(9u, h.R[0]);
    }

    [Fact]
    public void Swi_Handler_Gets_The_Function_And_Can_Skip_The_Exception()
    {
        var handler = new RecordingSwiHandler((cpu, f) => { cpu.R[0] = (uint)f * 2; return true; });
        var h = CpuHarness.Arm(Swi(0x060000), Mov(1, 1));
        h.Cpu.SwiHandler = handler;
        h.Run(2);

        Assert.Equal([(6, Code)], handler.Calls);
        Assert.Equal(12u, h.R[0]);
        Assert.Equal(1u, h.R[1]);
        Assert.Equal(CpuMode.System, h.Cpu.Mode);

        var t = CpuHarness.Thumb(T.Swi(0x0B), T.Mov(1, 1));
        t.Cpu.SwiHandler = handler;
        t.Run(2);
        Assert.Equal((0x0B, Code), handler.Calls[1]);
        Assert.Equal(1u, t.R[1]);
    }

    [Fact]
    public void Swi_Handler_Returning_False_Takes_The_Exception()
    {
        var h = CpuHarness.Arm(Swi(0x010000));
        h.Cpu.SwiHandler = new RecordingSwiHandler((_, _) => false);
        h.Run();
        Assert.Equal(CpuMode.Supervisor, h.Cpu.Mode);
        Assert.Equal(0x08u, h.Cpu.ExecutingAddress);
    }

    [Fact]
    public void Swi_Handler_Can_Branch_And_Halt()
    {
        // IntrWait-style: halt and branch back to the SWI so it runs again after the interrupt.
        var handler = new RecordingSwiHandler((cpu, _) =>
        {
            cpu.Halted = true;
            cpu.Branch(cpu.ExecutingAddress, cpu.Thumb);
            return true;
        });
        var h = CpuHarness.Thumb(T.Mov(0, 1), T.Swi(4));
        h.Cpu.SwiHandler = handler;
        h.Run(2);

        Assert.True(h.Cpu.Halted);
        Assert.Equal(Code + 2, h.Cpu.ExecutingAddress);

        h.Bus.WakeLine = true;
        h.Run(2);
        Assert.Equal([(4, Code + 2), (4, Code + 2)], handler.Calls);

        // SoftReset-style: branch elsewhere in ARM state.
        var reset = CpuHarness.Arm(Swi(0), Mov(0, 1));
        reset.Bus.Load(0x3000, Mov(0, 2));
        reset.Cpu.SwiHandler = new RecordingSwiHandler((cpu, _) => { cpu.Branch(0x3000, false); return true; });
        reset.Run(2);
        Assert.Equal(2u, reset.R[0]);
    }

    [Fact]
    public void Undefined_Instruction_Takes_The_Exception()
    {
        var h = CpuHarness.Arm(Mov(0, 1), Undefined);
        h.Run(2);
        Assert.Equal(CpuMode.Undefined, h.Cpu.Mode);
        Assert.Equal(0x04u, h.Cpu.ExecutingAddress);
        Assert.Equal(Code + 8, h.R[Lr]);

        var t = CpuHarness.Thumb(T.Undefined);
        t.Run();
        Assert.Equal(CpuMode.Undefined, t.Cpu.Mode);
        Assert.Equal(Code + 2, t.R[Lr]);
        Assert.False(t.Cpu.Thumb);
    }

    [Fact]
    public void Halt_Idles_Until_The_Wake_Line_And_Then_Takes_The_Irq()
    {
        var h = CpuHarness.Arm(Mov(0, 1));
        h.Cpu.Halted = true;
        int events = 0;
        h.Bus.OnIdleUntilNextEvent = () =>
        {
            if (++events == 3) h.Bus.WakeLine = h.Bus.IrqLine = true;
        };

        h.Run(2);
        Assert.True(h.Cpu.Halted);
        Assert.Equal(0u, h.R[0]);
        h.Run();
        Assert.False(h.Cpu.Halted);
        Assert.Equal(3, h.Bus.IdleUntilNextEventCalls);

        h.Run();
        Assert.Equal(CpuMode.Irq, h.Cpu.Mode);
        Assert.Equal(Code + 4, h.R[Lr]);
    }

    [Fact]
    public void Halt_Ends_Without_An_Irq_When_Irqs_Are_Masked()
    {
        var h = CpuHarness.Arm(Mov(0, 1));
        h.Cpu.Cpsr |= FlagI;
        h.Cpu.Halted = true;
        h.Bus.WakeLine = true;
        h.Run(2);
        Assert.False(h.Cpu.Halted);
        Assert.Equal(1u, h.R[0]);
        Assert.Equal(0, h.Bus.IdleUntilNextEventCalls);
    }
}
