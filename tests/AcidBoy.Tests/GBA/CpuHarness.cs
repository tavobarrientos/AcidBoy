using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>An <see cref="Arm7Tdmi"/> on a <see cref="TestArmBus"/>, with code loaded at <see cref="CodeAddress"/>.</summary>
internal sealed class CpuHarness
{
    public const uint CodeAddress = 0x1000;
    public const uint DataAddress = 0x8000;

    public TestArmBus Bus { get; } = new();
    public Arm7Tdmi Cpu { get; }
    public uint[] R => Cpu.R;

    private CpuHarness(CpuMode mode)
    {
        Cpu = new Arm7Tdmi(Bus) { Cpsr = (uint)mode };
    }

    /// <summary>ARM code at 0x1000, in System mode with IRQs enabled, ready to run its first instruction.</summary>
    public static CpuHarness Arm(params uint[] code) => Arm(CpuMode.System, code);

    public static CpuHarness Arm(CpuMode mode, params uint[] code)
    {
        var harness = new CpuHarness(mode);
        harness.Bus.Load(CodeAddress, code);
        harness.Cpu.Branch(CodeAddress, false);
        harness.Bus.ResetCounters();
        return harness;
    }

    /// <summary>Thumb code at 0x1000, in System mode with IRQs enabled.</summary>
    public static CpuHarness Thumb(params ushort[] code)
    {
        var harness = new CpuHarness(CpuMode.System);
        harness.Bus.LoadThumb(CodeAddress, code);
        harness.Cpu.Branch(CodeAddress, true);
        harness.Bus.ResetCounters();
        return harness;
    }

    public CpuHarness Run(int steps = 1)
    {
        for (int i = 0; i < steps; i++) Cpu.Step();
        return this;
    }

    public bool Flag(uint flag) => (Cpu.Cpsr & flag) != 0;
}
