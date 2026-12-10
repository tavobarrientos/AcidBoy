namespace AcidBoy.GBA;

/// <summary>How a memory access relates to the one before it; the bus charges waitstates by it.</summary>
[Flags]
public enum Access
{
    /// <summary>A non-sequential (N) access: the first of a burst, or after a jump.</summary>
    NonSequential = 0,

    /// <summary>A sequential (S) access: the address right after the previous one.</summary>
    Sequential = 1,

    /// <summary>An instruction fetch; the bus remembers the value for open-bus and BIOS-protected reads.</summary>
    Code = 2,
}

/// <summary>
/// What the ARM7TDMI sees of the system. Every access charges its own cycles (waitstates by region and width), so
/// the CPU never counts memory time itself; it only reports internal cycles through <see cref="Idle"/>.
/// The system bus (<c>GbaBus</c>) and the CPU tests' flat bus implement it.
/// </summary>
public interface IArmBus
{
    byte Read8(uint address, Access access);
    ushort Read16(uint address, Access access);
    uint Read32(uint address, Access access);

    void Write8(uint address, byte value, Access access);

    /// <summary>
    /// Single STR/STRH pass the address unaligned, as it is on the address bus: the bus aligns it itself, except on
    /// the 8-bit save region, where the raw address picks the byte lane stored (GBATEK "GBA Cart Backup SRAM/FRAM").
    /// </summary>
    void Write16(uint address, ushort value, Access access);

    /// <inheritdoc cref="Write16"/>
    void Write32(uint address, uint value, Access access);

    /// <summary>Internal (I) cycles: multiplies, register shifts, the load's write-back.</summary>
    void Idle(int cycles);

    /// <summary>True when the CPU should take an IRQ (IME set and IE &amp; IF nonzero); the CPU also checks CPSR's I bit.</summary>
    bool IrqLine { get; }

    /// <summary>True when an enabled interrupt is flagged (IE &amp; IF, ignoring IME): what ends a halt.</summary>
    bool WakeLine { get; }

    /// <summary>Lets time pass while the CPU is halted: runs up to the next scheduled event.</summary>
    void IdleUntilNextEvent();
}

/// <summary>Handles SWIs in high-level emulation, instead of jumping to the BIOS's SWI vector.</summary>
public interface ISwiHandler
{
    /// <summary>
    /// Runs SWI <paramref name="function"/> (the comment field's function number: bits 16-23 in ARM, 0-7 in Thumb)
    /// on <paramref name="cpu"/>'s registers. Returns false to let the CPU take the SWI exception normally.
    /// </summary>
    bool HandleSwi(Arm7Tdmi cpu, int function);
}
