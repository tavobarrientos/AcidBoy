namespace AcidBoy.GBA;

/// <summary>The processor modes (CPSR bits 0-4).</summary>
public enum CpuMode : uint
{
    User = 0x10,
    Fiq = 0x11,
    Irq = 0x12,
    Supervisor = 0x13,
    Abort = 0x17,
    Undefined = 0x1B,
    System = 0x1F,
}

/// <summary>
/// The GBA's ARM7TDMI (ARMv4T): ARM and Thumb states, banked registers, the 3-stage pipeline as seen by PC.
/// CONTRACT (phase 3, T0): the public members below are what the bus, BIOS layer, headless runner and tests use.
/// Task T1 implements them; keep the signatures, or agree a change with the coordinator.
/// </summary>
public sealed class Arm7Tdmi
{
    public const uint FlagN = 1u << 31, FlagZ = 1u << 30, FlagC = 1u << 29, FlagV = 1u << 28;
    public const uint FlagI = 1u << 7, FlagF = 1u << 6, FlagT = 1u << 5;

    private readonly IArmBus _bus;

    public Arm7Tdmi(IArmBus bus)
    {
        _bus = bus;
    }

    /// <summary>
    /// The registers of the current mode. R[15] reads as the executing instruction's address + 8 (ARM) or + 4
    /// (Thumb) while an instruction runs; between instructions it holds the address of the next one to execute
    /// plus that offset, as on hardware. Write R[15] only through <see cref="Branch"/>.
    /// </summary>
    public uint[] R { get; } = new uint[16];

    /// <summary>CPSR. Setting it switches the register bank when the mode bits change.</summary>
    public uint Cpsr { get; set; } = (uint)CpuMode.Supervisor | FlagI | FlagF;

    /// <summary>SPSR of the current mode (0 and ignored in User and System modes).</summary>
    public uint Spsr { get; set; }

    public CpuMode Mode => (CpuMode)(Cpsr & 0x1F);

    public bool Thumb => (Cpsr & FlagT) != 0;

    /// <summary>The address of the instruction that runs next (or ran last, inside a hook).</summary>
    public uint ExecutingAddress { get; private set; }

    /// <summary>Set by HALTCNT (or the HLE Halt SWI); cleared by <see cref="IArmBus.WakeLine"/>.</summary>
    public bool Halted { get; set; }

    /// <summary>When set, SWIs go to it first (HLE BIOS); otherwise they take the exception to 0x08.</summary>
    public ISwiHandler? SwiHandler { get; set; }

    /// <summary>Sets a register of another mode's bank (e.g. SP_irq for the post-boot state).</summary>
    public void SetBankedRegister(CpuMode mode, int register, uint value) =>
        throw new NotImplementedException("T1: Arm7Tdmi");

    /// <summary>Gets a register of another mode's bank.</summary>
    public uint GetBankedRegister(CpuMode mode, int register) =>
        throw new NotImplementedException("T1: Arm7Tdmi");

    /// <summary>Jumps to <paramref name="address"/> in ARM or Thumb state and refills the pipeline.</summary>
    public void Branch(uint address, bool thumb) =>
        throw new NotImplementedException("T1: Arm7Tdmi");

    /// <summary>
    /// Runs one instruction, or takes a pending IRQ, or (while halted) lets time pass to the next event.
    /// All time goes through the bus.
    /// </summary>
    public void Step() =>
        throw new NotImplementedException("T1: Arm7Tdmi");

    internal IArmBus Bus => _bus;
}
