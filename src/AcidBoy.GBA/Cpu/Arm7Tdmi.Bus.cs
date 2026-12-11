using System.Runtime.CompilerServices;

namespace AcidBoy.GBA;

// The CPU's memory accesses. On the console's bus (the sealed GbaBus) they are direct calls, which the JIT and Mono's
// AOT compiler can inline; any other IArmBus (the tests' buses) goes through the interface.
public sealed partial class Arm7Tdmi
{
    private readonly GbaBus? _gba;
    private readonly InterruptController? _interrupts;
    private readonly Scheduler? _scheduler;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte BusRead8(uint address, Access access) =>
        _gba is { } bus ? bus.Read8(address, access) : _bus.Read8(address, access);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort BusRead16(uint address, Access access) =>
        _gba is { } bus ? bus.Read16(address, access) : _bus.Read16(address, access);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint BusRead32(uint address, Access access) =>
        _gba is { } bus ? bus.Read32(address, access) : _bus.Read32(address, access);

    // Opcode fetches (access includes Access.Code): the console's bus has a path of its own for them.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort BusFetch16(uint address, Access access) =>
        _gba is { } bus ? bus.Fetch16(address, access) : _bus.Read16(address, access);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint BusFetch32(uint address, Access access) =>
        _gba is { } bus ? bus.Fetch32(address, access) : _bus.Read32(address, access);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void BusWrite8(uint address, byte value, Access access)
    {
        if (_gba is { } bus) bus.Write8(address, value, access);
        else _bus.Write8(address, value, access);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void BusWrite16(uint address, ushort value, Access access)
    {
        if (_gba is { } bus) bus.Write16(address, value, access);
        else _bus.Write16(address, value, access);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void BusWrite32(uint address, uint value, Access access)
    {
        if (_gba is { } bus) bus.Write32(address, value, access);
        else _bus.Write32(address, value, access);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void BusIdle(int cycles)
    {
        if (_gba is { } bus) bus.Idle(cycles);
        else _bus.Idle(cycles);
    }

    /// <summary>IME and IE &amp; IF: a field the interrupt controller keeps current on the console's bus.</summary>
    private bool IrqLine => _interrupts is { } interrupts ? interrupts.IrqLine : _bus.IrqLine;
}
