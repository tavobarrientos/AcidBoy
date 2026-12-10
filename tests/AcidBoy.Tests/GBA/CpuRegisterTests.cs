using AcidBoy.GBA;
using static AcidBoy.GBA.Arm7Tdmi;
using static AcidBoy.Tests.GBA.ArmAsm;

namespace AcidBoy.Tests.GBA;

public class CpuRegisterTests
{
    [Fact]
    public void Starts_In_Supervisor_With_Interrupts_Disabled()
    {
        var cpu = new Arm7Tdmi(new TestArmBus());
        Assert.Equal(CpuMode.Supervisor, cpu.Mode);
        Assert.Equal(FlagI | FlagF, cpu.Cpsr & (FlagI | FlagF));
        Assert.False(cpu.Thumb);
    }

    [Fact]
    public void Mode_Switches_Bank_Sp_And_Lr()
    {
        var cpu = new Arm7Tdmi(new TestArmBus()) { Cpsr = (uint)CpuMode.System };
        cpu.R[13] = 0x03007F00;
        cpu.R[14] = 0x111;

        cpu.Cpsr = (uint)CpuMode.Irq;
        Assert.Equal(0u, cpu.R[13]);
        cpu.R[13] = 0x03007FA0;
        cpu.Spsr = 0xAB;

        cpu.Cpsr = (uint)CpuMode.Supervisor;
        cpu.R[13] = 0x03007FE0;
        Assert.Equal(0u, cpu.Spsr);

        cpu.Cpsr = (uint)CpuMode.User;
        Assert.Equal(0x03007F00u, cpu.R[13]); // User and System share a bank
        Assert.Equal(0x111u, cpu.R[14]);
        Assert.Equal(0u, cpu.Spsr);

        Assert.Equal(0x03007FA0u, cpu.GetBankedRegister(CpuMode.Irq, 13));
        Assert.Equal(0x03007FE0u, cpu.GetBankedRegister(CpuMode.Supervisor, 13));
        cpu.Cpsr = (uint)CpuMode.Irq;
        Assert.Equal(0xABu, cpu.Spsr);
    }

    [Fact]
    public void Fiq_Banks_R8_To_R14()
    {
        var cpu = new Arm7Tdmi(new TestArmBus()) { Cpsr = (uint)CpuMode.System };
        for (int i = 0; i < 15; i++) cpu.R[i] = (uint)i;

        cpu.Cpsr = (uint)CpuMode.Fiq;
        Assert.Equal(7u, cpu.R[7]);
        for (int i = 8; i < 15; i++)
        {
            Assert.Equal(0u, cpu.R[i]);
            cpu.R[i] = 0xF00u + (uint)i;
        }

        cpu.Cpsr = (uint)CpuMode.Irq; // R8-R12 come back, R13-R14 are IRQ's
        Assert.Equal(12u, cpu.R[12]);
        Assert.Equal(0u, cpu.R[13]);
        Assert.Equal(0xF0Au, cpu.GetBankedRegister(CpuMode.Fiq, 10));
        Assert.Equal(13u, cpu.GetBankedRegister(CpuMode.User, 13));
        Assert.Equal(10u, cpu.GetBankedRegister(CpuMode.Irq, 10));
    }

    [Fact]
    public void Set_Banked_Register_Writes_The_Live_Copy_For_The_Current_Bank()
    {
        var cpu = new Arm7Tdmi(new TestArmBus()) { Cpsr = (uint)CpuMode.System };
        cpu.SetBankedRegister(CpuMode.User, 13, 0x03007F00);
        cpu.SetBankedRegister(CpuMode.Irq, 13, 0x03007FA0);
        cpu.SetBankedRegister(CpuMode.Supervisor, 13, 0x03007FE0);
        cpu.SetBankedRegister(CpuMode.Fiq, 8, 0x88);

        Assert.Equal(0x03007F00u, cpu.R[13]);
        cpu.Cpsr = (uint)CpuMode.Supervisor;
        Assert.Equal(0x03007FE0u, cpu.R[13]);
        cpu.Cpsr = (uint)CpuMode.Irq;
        Assert.Equal(0x03007FA0u, cpu.R[13]);
        cpu.Cpsr = (uint)CpuMode.Fiq;
        Assert.Equal(0x88u, cpu.R[8]);
    }

    [Fact]
    public void Invalid_Mode_Bits_Do_Not_Crash()
    {
        var h = CpuHarness.Arm(Msr(0, fields: 1), Mov(1, 1));
        h.R[0] = 0x05;
        h.Run(2);
        Assert.Equal(1u, h.R[1]);
    }

    [Fact]
    public void Executing_Address_Tracks_The_Next_Instruction()
    {
        var h = CpuHarness.Arm(Nop, Nop);
        Assert.Equal(CpuHarness.CodeAddress, h.Cpu.ExecutingAddress);
        Assert.Equal(CpuHarness.CodeAddress + 8, h.R[Pc]);
        h.Run();
        Assert.Equal(CpuHarness.CodeAddress + 4, h.Cpu.ExecutingAddress);
    }
}
