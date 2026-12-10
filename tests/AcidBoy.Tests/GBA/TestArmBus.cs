using System.Buffers.Binary;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// A flat little-endian memory for CPU tests: every address is masked into <see cref="Size"/> bytes and costs one
/// cycle. It counts N, S and I cycles and, when <see cref="Record"/> is set, records every access.
/// </summary>
internal sealed class TestArmBus : IArmBus
{
    public const int Size = 1 << 20;

    public readonly record struct BusAccess(bool Write, int Width, uint Address, uint Value, Access Access);

    public byte[] Memory { get; } = new byte[Size];

    public long NonSequentialCycles { get; private set; }
    public long SequentialCycles { get; private set; }
    public long InternalCycles { get; private set; }
    public long Cycles => NonSequentialCycles + SequentialCycles + InternalCycles;

    public bool Record { get; set; }
    public List<BusAccess> Accesses { get; } = [];

    public bool IrqLine { get; set; }
    public bool WakeLine { get; set; }
    public int IdleUntilNextEventCalls { get; private set; }

    /// <summary>Runs on each <see cref="IdleUntilNextEvent"/>, e.g. to raise <see cref="WakeLine"/>.</summary>
    public Action? OnIdleUntilNextEvent { get; set; }

    public void ResetCounters()
    {
        NonSequentialCycles = SequentialCycles = InternalCycles = 0;
        Accesses.Clear();
    }

    public void Load(uint address, params uint[] words)
    {
        foreach (uint word in words)
        {
            Poke32(address, word);
            address += 4;
        }
    }

    public void LoadThumb(uint address, params ushort[] halfwords)
    {
        foreach (ushort halfword in halfwords)
        {
            Poke16(address, halfword);
            address += 2;
        }
    }

    public uint Peek32(uint address) => BinaryPrimitives.ReadUInt32LittleEndian(Memory.AsSpan(Mask(address)));
    public ushort Peek16(uint address) => BinaryPrimitives.ReadUInt16LittleEndian(Memory.AsSpan(Mask(address)));
    public void Poke32(uint address, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Memory.AsSpan(Mask(address)), value);
    public void Poke16(uint address, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Memory.AsSpan(Mask(address)), value);

    public byte Read8(uint address, Access access)
    {
        byte value = Memory[Mask(address)];
        Charge(false, 1, address, value, access);
        return value;
    }

    public ushort Read16(uint address, Access access)
    {
        ushort value = Peek16(address);
        Charge(false, 2, address, value, access);
        return value;
    }

    public uint Read32(uint address, Access access)
    {
        uint value = Peek32(address);
        Charge(false, 4, address, value, access);
        return value;
    }

    public void Write8(uint address, byte value, Access access)
    {
        Memory[Mask(address)] = value;
        Charge(true, 1, address, value, access);
    }

    public void Write16(uint address, ushort value, Access access)
    {
        address &= ~1u; // the CPU passes single stores unaligned; the bus aligns them
        Poke16(address, value);
        Charge(true, 2, address, value, access);
    }

    public void Write32(uint address, uint value, Access access)
    {
        address &= ~3u;
        Poke32(address, value);
        Charge(true, 4, address, value, access);
    }

    public void Idle(int cycles) => InternalCycles += cycles;

    public void IdleUntilNextEvent()
    {
        IdleUntilNextEventCalls++;
        OnIdleUntilNextEvent?.Invoke();
    }

    private static int Mask(uint address) => (int)(address & (Size - 1));

    private void Charge(bool write, int width, uint address, uint value, Access access)
    {
        if ((access & Access.Sequential) != 0) SequentialCycles++;
        else NonSequentialCycles++;
        if (Record) Accesses.Add(new BusAccess(write, width, address, value, access));
    }
}
