using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AcidBoy.Core;
using AcidBoy.GBA.Saves;

namespace AcidBoy.GBA;

/// <summary>
/// The GBA's memory map (GBATEK "GBA Memory Map") and its timing ("GBA Memory Timings"). Every access advances the
/// <see cref="Scheduler"/> by its own cycles, by region, width and sequentiality, with the game pak's waitstates
/// from WAITCNT (0x04000204).
/// </summary>
public sealed class GbaBus : IArmBus
{
    public const int BiosSize = 0x4000, EwramSize = 0x40000, IwramSize = 0x8000;
    public const int PaletteSize = 0x400, VramSize = 0x18000, OamSize = 0x400;
    public const uint WaitCntOffset = 0x204;

    private const int RegionCount = 256;

    // GBATEK "GBA System Control": WAITCNT's first-access (N) waitstates for codes 0-3, and each wait state's
    // second-access (S) waitstates for bit 0 and 1.
    private static readonly int[] NonSequentialWaits = [4, 3, 2, 8];
    private static readonly int[] Ws0Sequential = [2, 1], Ws1Sequential = [4, 1], Ws2Sequential = [8, 1];

    private readonly Scheduler _scheduler;
    private readonly IoRegisters _io;
    private readonly InterruptController _interrupts;
    private readonly byte[] _bios;
    private readonly byte[] _rom;
    private readonly byte[] _ewram = new byte[EwramSize];
    private readonly byte[] _iwram = new byte[IwramSize];

    // Cycles per access, by the address's top byte.
    private readonly int[] _n16 = new int[RegionCount], _s16 = new int[RegionCount];
    private readonly int[] _n32 = new int[RegionCount], _s32 = new int[RegionCount];

    private ushort _waitCnt;
    private bool _prefetch; // WAITCNT bit 14

    // The game pak prefetch buffer (GBATEK "GBA GamePak Prefetch"), computed lazily from the clock: while active, it
    // has been fetching the halfwords from _pfHead on, one every _pfCycles (the region's S access), the head's fetch
    // starting at _pfStart, and it holds at most PrefetchCapacity of them. See RomFetchCost. NoHead (odd, so no fetch
    // address) means empty and stopped.
    private const int PrefetchCapacity = 8;
    private const uint NoHead = 1;
    private uint _pfHead = NoHead;
    private long _pfStart;
    private int _pfCycles;
    private uint _openBus;
    private uint _biosLatch = 0xE129F000; // what a protected BIOS read gives right after boot
    private bool _executingBios;

    // The save chip, split by where it sits: SRAM and flash on the 8-bit bus at 0x0E-0x0F, EEPROM at 0x0D.
    private ISaveChip? _saveChip;
    private ISaveChip? _backup;
    private ISaveChip? _eeprom;
    private readonly uint _eepromStart;

    public GbaBus(Scheduler scheduler, IoRegisters io, InterruptController interrupts, byte[] rom, byte[] bios)
    {
        if (bios.Length != BiosSize)
            throw new ArgumentException($"The BIOS must be {BiosSize} bytes.", nameof(bios));
        _scheduler = scheduler;
        _io = io;
        _interrupts = interrupts;
        _rom = rom;
        _bios = bios;
        // GBATEK "GBA Cart Backup EEPROM": all of 0x0D for ROMs up to 16 MB, only 0x0DFFFF00 and up above that.
        _eepromStart = rom.Length > 0x100_0000 ? 0x0DFF_FF00u : 0x0D00_0000u;
        io.Register(WaitCntOffset, () => _waitCnt, (v, m) => WaitCnt = IoRegisters.Merge(_waitCnt, v, m));
        BuildTimings();
    }

    private readonly byte[] _palette = new byte[PaletteSize];
    private readonly byte[] _vram = new byte[VramSize];
    private readonly byte[] _oam = new byte[OamSize];

    public byte[] Palette => _palette;
    public byte[] Vram => _vram;
    public byte[] Oam => _oam;
    public byte[] Ewram => _ewram;
    public byte[] Iwram => _iwram;
    public byte[] Bios => _bios;

    /// <summary>WAITCNT: bit 15 (game pak type) reads 0 for a GBA cartridge.</summary>
    public ushort WaitCnt
    {
        get => _waitCnt;
        set
        {
            _waitCnt = (ushort)(value & 0x5FFF);
            BuildTimings();
            _pfHead = NoHead; // a WAITCNT write empties the buffer (its timing may have changed)
        }
    }

    /// <summary>
    /// What a BIOS read from outside the BIOS gives: the last opcode fetched from the BIOS. The HLE BIOS sets it to
    /// the value the real one would have left (0xE3A02004 after a SWI).
    /// </summary>
    public uint BiosLatch { get => _biosLatch; set => _biosLatch = value; }

    /// <summary>
    /// The game pak's GPIO port at 0x080000C4-0x080000C9 (GBATEK "GBA Cart I/O Port (GPIO)"), or null for plain ROM.
    /// Stores of any width reach it; reads give the port only while <see cref="IGpioDevice.ReadEnabled"/>, and the
    /// ROM's bytes otherwise. Only the wait state 0 window (0x08) decodes it: GBATEK names no mirrors, and games use
    /// 0x080000C4.
    /// </summary>
    public IGpioDevice? Gpio { get; set; }

    private const uint GpioStart = 0x0800_00C4, GpioLength = 6;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsGpioRead(uint address) => address - GpioStart < GpioLength && Gpio is { ReadEnabled: true };

    /// <summary>
    /// The game pak's backup memory (GBATEK "GBA Cart Backup"): SRAM or flash answer at 0x0E000000-0x0FFFFFFF, the
    /// EEPROM at 0x0D000000. Without one, the save region reads 0xFF and ignores writes.
    /// </summary>
    public ISaveChip? SaveChip
    {
        get => _saveChip;
        set
        {
            _saveChip = value;
            _eeprom = value?.Type == SaveType.Eeprom ? value : null;
            _backup = value is not null && value.Type is not (SaveType.Eeprom or SaveType.None) ? value : null;
        }
    }

    private bool IsEeprom(uint address) => _eeprom is not null && address >= _eepromStart;

    /// <summary>The interrupt controller the CPU polls directly (see <see cref="Arm7Tdmi"/>).</summary>
    internal InterruptController Interrupts => _interrupts;

    public bool IrqLine => _interrupts.IrqLine;
    public bool WakeLine => _interrupts.WakeLine;

    public void Idle(int cycles) => _scheduler.Advance(cycles);

    public void IdleUntilNextEvent()
    {
        // With nothing scheduled (bare tests), still let some time pass so a frame's cycle budget can run out.
        if (_scheduler.NextEvent == long.MaxValue) _scheduler.Advance(64);
        else _scheduler.SkipToNextEvent();
    }

    // ---- Reads ----

    /// <summary>
    /// Counts the accesses that can have side effects or give time-dependent values: every write, and every read
    /// outside the fast paths (IWRAM, EWRAM and game pak ROM). The CPU's idle-loop skip needs it unchanged.
    /// </summary>
    internal uint SideEffects;

    internal Scheduler Scheduler => _scheduler;

    public byte Read8(uint address, Access access)
    {
        _scheduler.Advance(Cost16(address, access));
        uint region = address >> 24, offset = address & 0x01FFFFFF;
        if (region == 0x03) return _iwram[address & (IwramSize - 1)];
        if (address - 0x0800_0000 < 0x0500_0000 && offset < (uint)_rom.Length && address - GpioStart >= GpioLength)
            return _rom[offset];
        if (region == 0x02) return _ewram[address & (EwramSize - 1)];
        SideEffects++;
        return Load8(address);
    }

    public ushort Read16(uint address, Access access)
    {
        address &= ~1u;
        if ((access & Access.Code) != 0) return Fetch16(address, access);
        _scheduler.Advance(Cost16(address, access));
        // Fast paths: IWRAM, game pak ROM (0x08-0x0C, inside the ROM, away from the GPIO port) and EWRAM, where
        // most loads go.
        uint region = address >> 24, offset = address & 0x01FFFFFF;
        if (region == 0x03) return Get16(_iwram, address & (IwramSize - 1));
        if (address - 0x0800_0000 < 0x0500_0000 && offset + 1 < (uint)_rom.Length && address - GpioStart >= GpioLength)
            return Get16(_rom, offset);
        if (region == 0x02) return Get16(_ewram, address & (EwramSize - 1));
        SideEffects++;
        return Load16(address);
    }

    public uint Read32(uint address, Access access)
    {
        address &= ~3u;
        if ((access & Access.Code) != 0) return Fetch32(address, access);
        _scheduler.Advance(Cost32(address, access));
        uint region = address >> 24, offset = address & 0x01FFFFFF;
        if (region == 0x03) return Get32(_iwram, address & (IwramSize - 1));
        if (address - 0x0800_0000 < 0x0500_0000 && offset + 3 < (uint)_rom.Length && address - GpioStart >= GpioLength)
            return Get32(_rom, offset);
        if (region == 0x02) return Get32(_ewram, address & (EwramSize - 1));
        SideEffects++;
        return Load32(address);
    }

    /// <summary>
    /// A Thumb opcode fetch at <paramref name="address"/> (<paramref name="access"/> includes
    /// <see cref="Access.Code"/>): what <see cref="Read16"/> does for code, which the CPU calls directly. It goes
    /// through the prefetch buffer and updates the open-bus and BIOS latches.
    /// </summary>
    internal ushort Fetch16(uint address, Access access)
    {
        address &= ~1u;
        _scheduler.Advance(FetchCost16(address, access));
        _executingBios = address < BiosSize;
        // Fast paths: game pak ROM (inside the ROM, away from the GPIO port), IWRAM and EWRAM.
        uint region = address >> 24, offset = address & 0x01FFFFFF;
        ushort value;
        if (address - 0x0800_0000 < 0x0500_0000 && offset + 1 < (uint)_rom.Length && address - GpioStart >= GpioLength)
            value = Get16(_rom, offset);
        else if (region == 0x03) value = Get16(_iwram, address & (IwramSize - 1));
        else if (region == 0x02) value = Get16(_ewram, address & (EwramSize - 1));
        else
        {
            SideEffects++;
            value = Load16(address);
        }
        Fetched((uint)(value | value << 16));
        return value;
    }

    /// <summary>An ARM opcode fetch at <paramref name="address"/>: see <see cref="Fetch16"/>.</summary>
    internal uint Fetch32(uint address, Access access)
    {
        address &= ~3u;
        _scheduler.Advance(FetchCost32(address, access));
        _executingBios = address < BiosSize;
        uint region = address >> 24, offset = address & 0x01FFFFFF;
        uint value;
        if (address - 0x0800_0000 < 0x0500_0000 && offset + 3 < (uint)_rom.Length && address - GpioStart >= GpioLength)
            value = Get32(_rom, offset);
        else if (region == 0x03) value = Get32(_iwram, address & (IwramSize - 1));
        else if (region == 0x02) value = Get32(_ewram, address & (EwramSize - 1));
        else
        {
            SideEffects++;
            value = Load32(address);
        }
        Fetched(value);
        return value;
    }

    private void Fetched(uint value)
    {
        _openBus = value;
        if (_executingBios) _biosLatch = value;
    }

    private byte Load8(uint address)
    {
        switch (address >> 24)
        {
            case 0x02: return _ewram[address & (EwramSize - 1)];
            case 0x03: return _iwram[address & (IwramSize - 1)];
            case 0x04:
            {
                uint offset = address & 0x00FFFFFF;
                if (offset >= IoRegisters.Size) return OpenBus8(address);
                return (byte)(_io.Read16(offset & ~1u) >> (int)((offset & 1) * 8));
            }
            case 0x05: return _palette[address & (PaletteSize - 1)];
            case 0x06: return _vram[VramOffset(address)];
            case 0x07: return _oam[address & (OamSize - 1)];
            case 0x0D when IsEeprom(address): return _eeprom!.Read(address & 0x00FFFFFF);
            case >= 0x08 and <= 0x0D:
            {
                if (IsGpioRead(address)) return (byte)(Gpio!.Read(address & 0xFE) >> (int)((address & 1) * 8));
                uint offset = address & 0x01FFFFFF;
                if (offset < (uint)_rom.Length) return _rom[offset];
                return (byte)(OutOfRomHalf(address) >> (int)((address & 1) * 8));
            }
            case 0x0E: case 0x0F: return _backup?.Read(address & 0xFFFF) ?? 0xFF;
            case 0x00 when address < BiosSize:
                return _executingBios ? _bios[address] : (byte)(_biosLatch >> (int)((address & 3) * 8));
            default: return OpenBus8(address);
        }
    }

    private ushort Load16(uint address)
    {
        switch (address >> 24)
        {
            case 0x02: return Get16(_ewram, address & (EwramSize - 1));
            case 0x03: return Get16(_iwram, address & (IwramSize - 1));
            case 0x04:
            {
                uint offset = address & 0x00FFFFFF;
                return offset < IoRegisters.Size ? _io.Read16(offset) : OpenBus16(address);
            }
            case 0x05: return Get16(_palette, address & (PaletteSize - 1));
            case 0x06: return Get16(_vram, VramOffset(address));
            case 0x07: return Get16(_oam, address & (OamSize - 1));
            case 0x0D when IsEeprom(address): return _eeprom!.Read(address & 0x00FFFFFF);
            case >= 0x08 and <= 0x0D:
            {
                if (IsGpioRead(address)) return Gpio!.Read(address & 0xFE);
                uint offset = address & 0x01FFFFFF;
                if (offset + 1 < (uint)_rom.Length) return Get16(_rom, offset);
                return OutOfRomHalf(address);
            }
            case 0x0E: case 0x0F: return (ushort)(Load8(address) * 0x0101u); // the 8-bit bus repeats its byte
            case 0x00 when address < BiosSize:
                return _executingBios
                    ? Get16(_bios, address)
                    : (ushort)(_biosLatch >> (int)((address & 2) * 8));
            default: return OpenBus16(address);
        }
    }

    private uint Load32(uint address)
    {
        switch (address >> 24)
        {
            case 0x02: return Get32(_ewram, address & (EwramSize - 1));
            case 0x03: return Get32(_iwram, address & (IwramSize - 1));
            case 0x04:
            {
                uint offset = address & 0x00FFFFFF;
                if (offset >= IoRegisters.Size) return _openBus;
                return (uint)(_io.Read16(offset) | _io.Read16(offset + 2) << 16);
            }
            case 0x05: return Get32(_palette, address & (PaletteSize - 1));
            case 0x06: return Get32(_vram, VramOffset(address));
            case 0x07: return Get32(_oam, address & (OamSize - 1));
            case 0x0D when IsEeprom(address): return _eeprom!.Read(address & 0x00FFFFFF);
            case >= 0x08 and <= 0x0D:
            {
                if (address - GpioStart < GpioLength && Gpio is { ReadEnabled: true }) // 0xC4 or 0xC8; 0xCA is ROM
                    return (uint)(Load16(address) | Load16(address + 2) << 16);
                uint offset = address & 0x01FFFFFF;
                if (offset + 3 < (uint)_rom.Length) return Get32(_rom, offset);
                return (uint)(Load16(address) | Load16(address + 2) << 16);
            }
            case 0x0E: case 0x0F: return Load8(address) * 0x01010101u;
            case 0x00 when address < BiosSize:
                return _executingBios ? Get32(_bios, address) : _biosLatch;
            default: return _openBus;
        }
    }

    /// <summary>GBATEK "GBA Unpredictable Things": reading past the ROM gives the halfword address (address / 2).</summary>
    private static ushort OutOfRomHalf(uint address) => (ushort)(address >> 1);

    private byte OpenBus8(uint address) => (byte)(_openBus >> (int)((address & 3) * 8));
    private ushort OpenBus16(uint address) => (ushort)(_openBus >> (int)((address & 2) * 8));

    /// <summary>VRAM is 96K in a 128K window: 0x18000-0x1FFFF mirrors 0x10000-0x17FFF.</summary>
    private static uint VramOffset(uint address)
    {
        uint offset = address & 0x1FFFF;
        return offset >= VramSize ? offset - 0x8000 : offset;
    }

    // ---- Writes ----

    public void Write8(uint address, byte value, Access access)
    {
        SideEffects++;
        _scheduler.Advance(Cost16(address, access));
        switch (address >> 24)
        {
            case 0x02: _ewram[address & (EwramSize - 1)] = value; break;
            case 0x03: _iwram[address & (IwramSize - 1)] = value; break;
            case 0x04:
            {
                uint offset = address & 0x00FFFFFF;
                if (offset >= IoRegisters.Size) break;
                int shift = (int)(offset & 1) * 8;
                _io.Write16(offset & ~1u, (ushort)(value << shift), (ushort)(0xFF << shift));
                break;
            }
            case 0x05:
                // GBATEK "GBA Memory Map": byte writes to palette and BG VRAM write the byte to both halves.
                StoreHalf(_palette, address & (PaletteSize - 2), (ushort)(value | value << 8));
                break;
            case 0x06:
            {
                uint offset = VramOffset(address);
                if (offset < BgVramEnd()) StoreHalf(_vram, offset & ~1u, (ushort)(value | value << 8));
                break; // byte writes to OBJ VRAM are ignored
            }
            case 0x0D when IsEeprom(address): _eeprom!.Write(address & 0x00FFFFFF, value); break;
            case 0x0E: case 0x0F: _backup?.Write(address & 0xFFFF, value); break;
            // The ROM bus has no byte selects: a byte store puts its byte on both halves of the port's halfword.
            case 0x08 when Gpio is not null && address - GpioStart < GpioLength:
                Gpio.Write(address & 0xFE, (ushort)(value * 0x0101));
                break;
            // 0x07: byte writes to OAM are ignored, and so are other ROM writes.
        }
    }

    public void Write16(uint address, ushort value, Access access)
    {
        SideEffects++;
        if (address >> 24 is 0x0E or 0x0F)
        {
            // The 8-bit bus stores the byte lane the unaligned address selects.
            _scheduler.Advance(Cost16(address, access));
            _backup?.Write(address & 0xFFFF, (byte)(value >> (int)((address & 1) * 8)));
            return;
        }
        address &= ~1u;
        _scheduler.Advance(Cost16(address, access));
        uint region = address >> 24;
        if (region == 0x03) StoreHalf(_iwram, address & (IwramSize - 1), value);
        else if (region == 0x02) StoreHalf(_ewram, address & (EwramSize - 1), value);
        else Store16(address, value);
    }

    public void Write32(uint address, uint value, Access access)
    {
        SideEffects++;
        if (address >> 24 is 0x0E or 0x0F)
        {
            _scheduler.Advance(Cost32(address, access));
            _backup?.Write(address & 0xFFFF, (byte)(value >> (int)((address & 3) * 8)));
            return;
        }
        address &= ~3u;
        _scheduler.Advance(Cost32(address, access));
        switch (address >> 24)
        {
            case 0x02: Set32(_ewram, address & (EwramSize - 1), value); break;
            case 0x03: Set32(_iwram, address & (IwramSize - 1), value); break;
            case 0x05: Set32(_palette, address & (PaletteSize - 1), value); break;
            case 0x06: Set32(_vram, VramOffset(address), value); break;
            case 0x07: Set32(_oam, address & (OamSize - 1), value); break;
            default:
                Store16(address, (ushort)value);
                Store16(address + 2, (ushort)(value >> 16));
                break;
        }
    }

    private void Store16(uint address, ushort value)
    {
        switch (address >> 24)
        {
            case 0x02: StoreHalf(_ewram, address & (EwramSize - 1), value); break;
            case 0x03: StoreHalf(_iwram, address & (IwramSize - 1), value); break;
            case 0x04:
            {
                uint offset = address & 0x00FFFFFF;
                if (offset < IoRegisters.Size) _io.Write16(offset, value);
                break;
            }
            case 0x05: StoreHalf(_palette, address & (PaletteSize - 1), value); break;
            case 0x06: StoreHalf(_vram, VramOffset(address), value); break;
            case 0x07: StoreHalf(_oam, address & (OamSize - 1), value); break;
            case 0x0D when IsEeprom(address): _eeprom!.Write(address & 0x00FFFFFF, (byte)value); break; // the bit is bit 0
            case 0x08 when Gpio is not null && address - GpioStart < GpioLength: Gpio.Write(address & 0xFE, value); break;
        }
    }

    // Unchecked little-endian access. Every caller passes an offset aligned to the width and inside the array (masked
    // to a power-of-two size, VramOffset below 0x18000, or checked against the ROM's length), so none can overrun.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort Get16(byte[] memory, uint offset) =>
        LittleEndian(Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(memory), (nint)offset)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Get32(byte[] memory, uint offset) =>
        LittleEndian(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(memory), (nint)offset)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreHalf(byte[] memory, uint offset, ushort value) =>
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(memory), (nint)offset), LittleEndian(value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Set32(byte[] memory, uint offset, uint value) =>
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(memory), (nint)offset), LittleEndian(value));

    private static ushort LittleEndian(ushort value) =>
        BitConverter.IsLittleEndian ? value : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value);

    private static uint LittleEndian(uint value) =>
        BitConverter.IsLittleEndian ? value : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value);

    /// <summary>The end of BG VRAM: 0x10000 in the tile modes, 0x14000 in the bitmap modes (DISPCNT mode 3-5).</summary>
    private uint BgVramEnd() => (_io.Read16(0) & 7) >= 3 ? 0x14000u : 0x10000u;

    // ---- Inspection ----

    /// <summary>Reads a byte without side effects or time (BIOS reads are never protected here, save chips keep their state).</summary>
    public byte Peek(uint address)
    {
        if (address < BiosSize) return _bios[address];
        return (address >> 24) switch
        {
            0x0D when IsEeprom(address) => _eeprom!.Peek(address & 0x00FFFFFF),
            0x0E or 0x0F => _backup?.Peek(address & 0xFFFF) ?? 0xFF,
            0x02 or 0x03 or 0x05 or 0x06 or 0x07 or (>= 0x08 and <= 0x0F) => Load8(address),
            0x04 when (address & 0x00FFFFFF) < IoRegisters.Size => Load8(address),
            _ => 0,
        };
    }

    // ---- Save states ----

    /// <summary>
    /// The memories, WAITCNT, the open-bus and BIOS latches and (v2) the prefetch buffer. The save chip and GPIO save
    /// their own.
    /// </summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("BUS ", 2);
        writer.Write(_ewram);
        writer.Write(_iwram);
        writer.Write(_palette);
        writer.Write(_vram);
        writer.Write(_oam);
        writer.Write(_waitCnt);
        writer.Write(_openBus);
        writer.Write(_biosLatch);
        writer.Write(_executingBios);
        // v2: the prefetch buffer.
        writer.Write(_pfHead != NoHead);
        writer.Write(_pfHead);
        writer.Write(_pfStart);
        writer.Write(_pfCycles);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        ushort version = reader.OpenChunk("BUS ", 2);
        reader.ReadInto<byte>(_ewram);
        reader.ReadInto<byte>(_iwram);
        reader.ReadInto<byte>(_palette);
        reader.ReadInto<byte>(_vram);
        reader.ReadInto<byte>(_oam);
        WaitCnt = reader.ReadUInt16(); // the setter rebuilds the access timings
        _openBus = reader.ReadUInt32();
        _biosLatch = reader.ReadUInt32();
        _executingBios = reader.ReadBool();
        if (version >= 2)
        {
            bool active = reader.ReadBool();
            uint head = reader.ReadUInt32();
            _pfStart = reader.ReadInt64();
            _pfCycles = reader.ReadInt32();
            if (active && (!_prefetch || _pfCycles <= 0 || (head & 1) != 0 || head - 0x0800_0000 >= 0x0600_0000))
                throw new StateException("The state is damaged or incomplete.");
            _pfHead = active ? head : NoHead;
        }
        // A v1 state starts with the buffer empty (the WaitCnt setter emptied it).
        reader.EndChunk();
        SideEffects++;
    }

    // ---- Timing ----

    /// <summary>A data access's cost (16 bits or less). A game pak one empties the prefetch buffer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Cost16(uint address, Access access)
    {
        uint region = address >> 24;
        if (_prefetch && region - 0x08 <= 0x0F - 0x08) _pfHead = NoHead; // the CPU or DMA takes the game pak bus
        return TableCost16(address, access, region);
    }

    /// <summary>A 32-bit data access's cost. A game pak one empties the prefetch buffer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Cost32(uint address, Access access)
    {
        uint region = address >> 24;
        if (_prefetch && region - 0x08 <= 0x0F - 0x08) _pfHead = NoHead;
        return TableCost32(address, access, region);
    }

    /// <summary>A Thumb opcode fetch's cost, through the prefetch buffer when it is on.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FetchCost16(uint address, Access access)
    {
        uint region = address >> 24;
        if (_prefetch)
        {
            if (region - 0x08 <= 0x0D - 0x08) return RomFetchCost(address, access, 1);
            _pfHead = NoHead; // opcodes outside the ROM don't use the buffer
        }
        return TableCost16(address, access, region);
    }

    /// <summary>An ARM opcode fetch's cost, through the prefetch buffer when it is on.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FetchCost32(uint address, Access access)
    {
        uint region = address >> 24;
        if (_prefetch)
        {
            if (region - 0x08 <= 0x0D - 0x08) return RomFetchCost(address, access, 2);
            _pfHead = NoHead;
        }
        return TableCost32(address, access, region);
    }

    /// <summary>A halfword access's cost without the prefetch buffer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int TableCost16(uint address, Access access, uint region)
    {
        if ((access & Access.Sequential) == 0) return At(_n16, region);
        // GBATEK "GBA Gamepak Prefetch" notes: a 128K boundary of the game pak ROM forces a non-sequential access.
        if (region - 0x08 <= 0x0D - 0x08 && (address & 0x1FFFF) == 0) return At(_n16, region);
        return At(_s16, region);
    }

    /// <summary>A word access's cost without the prefetch buffer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int TableCost32(uint address, Access access, uint region)
    {
        if ((access & Access.Sequential) == 0) return At(_n32, region);
        if (region - 0x08 <= 0x0D - 0x08 && (address & 0x1FFFF) == 0) return At(_n32, region);
        return At(_s32, region);
    }

    /// <summary>
    /// A ROM opcode fetch's cost with the prefetch buffer on (WAITCNT bit 14), updating the buffer. GBATEK "GBA GamePak
    /// Prefetch": the buffer reads opcodes from the game pak ROM while the CPU isn't using the game pak bus, up to
    /// eight halfwords, and an opcode fetch it already holds takes no waitstates (1 cycle). Only opcodes fetched from
    /// the ROM use it.
    /// <list type="bullet">
    /// <item>A code fetch at the buffer's head, whatever its N/S signal (the fetch after a load or internal cycles is
    /// the one the buffer filled for), takes 1 cycle when the buffer holds its halfwords (two for an ARM opcode), or
    /// waits only the cycles the fetch in progress still needs. The buffer keeps fetching behind it.</item>
    /// <item>Any other ROM code fetch (a branch, or a 128K boundary, where GBATEK forces a non-sequential access and
    /// the buffer stops) costs what it costs without the buffer, which then starts again behind it.</item>
    /// <item>A data access to the game pak (ROM, EEPROM, SRAM, by the CPU or DMA), a code fetch outside the ROM, or a
    /// WAITCNT write empties it.</item>
    /// </list>
    /// The fill is computed from the clock (one halfword per S access of the region since the head's fetch started),
    /// with no work per cycle. With bit 14 clear (a write clearing it empties the buffer) every cost is the table's.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int RomFetchCost(uint address, Access access, int halfwords)
    {
        if (address != _pfHead) return PrefetchMiss(address, access, halfwords);
        long now = _scheduler.Now, cycles = _pfCycles, start = _pfStart;
        // A full buffer stops fetching: the next halfword's fetch starts only when one is taken out.
        long full = now - PrefetchCapacity * cycles;
        if (start < full) start = full;
        long ready = start + halfwords * cycles;
        _pfStart = ready;
        uint head = address + (uint)(2 * halfwords);
        _pfHead = (head & 0x1FFFF) != 0 ? head : NoHead; // the buffer stops at a 128K boundary
        return ready > now ? (int)(ready - now) : 1;
    }

    /// <summary>A ROM opcode fetch the buffer doesn't hold: the plain access, then the buffer starts behind it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PrefetchMiss(uint address, Access access, int halfwords)
    {
        uint region = address >> 24;
        int table = halfwords == 1 ? TableCost16(address, access, region) : TableCost32(address, access, region);
        uint head = address + (uint)(2 * halfwords);
        _pfHead = (head & 0x1FFFF) != 0 ? head : NoHead;
        _pfStart = _scheduler.Now + table;
        _pfCycles = At(_s16, region);
        return table;
    }

    /// <summary>
    /// The prefetch buffer's state relative to <paramref name="pc"/> and the clock, for the CPU's idle-loop check:
    /// two loop landings with the same value fetch alike. A full buffer gives one value however long it has been full.
    /// </summary>
    internal long PrefetchSignature(uint pc)
    {
        if (_pfHead == NoHead) return -1;
        long elapsed = _scheduler.Now - _pfStart, full = (long)PrefetchCapacity * _pfCycles;
        if (elapsed > full) elapsed = full;
        return ((long)(_pfHead - pc) << 32) | (uint)elapsed;
    }

    /// <summary>The clock skipped <paramref name="cycles"/> of an idle loop: the buffer's state moves with it.</summary>
    internal void SkipPrefetch(long cycles)
    {
        if (_pfHead != NoHead) _pfStart += cycles;
    }

    /// <summary>Whether the prefetch buffer is active, its head, and how many halfwords it holds now (for tests).</summary>
    internal (bool Active, uint Head, int Count) Prefetch
    {
        get
        {
            if (_pfHead == NoHead) return (false, 0, 0);
            long elapsed = _scheduler.Now - _pfStart;
            long count = elapsed < 0 ? 0 : Math.Min(PrefetchCapacity, elapsed / _pfCycles);
            return (true, _pfHead, (int)count);
        }
    }

    /// <summary>A timing table's entry, unchecked: the tables have 256 entries and a region is below 256.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int At(int[] table, uint region) => Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(table), (nint)region);

    /// <summary>
    /// GBATEK "GBA Memory Timings": BIOS, IWRAM, IO and OAM take 1 cycle; EWRAM 3 (6 for 32 bits, its bus is
    /// 16 bits wide); palette and VRAM 1 (2 for 32 bits); the game pak 1 + its waitstates per halfword, and SRAM
    /// 1 + its waitstate for any width. The prefetch buffer (WAITCNT bit 14) is <see cref="RomFetchCost"/>.
    /// </summary>
    private void BuildTimings()
    {
        Array.Fill(_n16, 1);
        Array.Fill(_s16, 1);
        Array.Fill(_n32, 1);
        Array.Fill(_s32, 1);
        SetRegion(0x02, 3, 3, 6, 6);
        SetRegion(0x05, 1, 1, 2, 2);
        SetRegion(0x06, 1, 1, 2, 2);

        int w = _waitCnt;
        SetRom(0x08, NonSequentialWaits[(w >> 2) & 3], Ws0Sequential[(w >> 4) & 1]);
        SetRom(0x0A, NonSequentialWaits[(w >> 5) & 3], Ws1Sequential[(w >> 7) & 1]);
        SetRom(0x0C, NonSequentialWaits[(w >> 8) & 3], Ws2Sequential[(w >> 10) & 1]);
        int sram = 1 + NonSequentialWaits[w & 3];
        SetRegion(0x0E, sram, sram, sram, sram);
        SetRegion(0x0F, sram, sram, sram, sram);
        _prefetch = (w & 0x4000) != 0;
    }

    private void SetRom(int region, int nWait, int sWait)
    {
        int n = 1 + nWait, s = 1 + sWait;
        SetRegion(region, n, s, n + s, s + s);
        SetRegion(region + 1, n, s, n + s, s + s);
    }

    private void SetRegion(int region, int n16, int s16, int n32, int s32)
    {
        _n16[region] = n16;
        _s16[region] = s16;
        _n32[region] = n32;
        _s32[region] = s32;
    }
}
