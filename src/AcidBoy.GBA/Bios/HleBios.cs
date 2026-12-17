using System.Buffers.Binary;
using AcidBoy.Core;

namespace AcidBoy.GBA.Bios;

/// <summary>
/// High-level emulation of the BIOS's SWIs (GBATEK "BIOS Functions"), used when no BIOS file is given. The sound
/// driver SWIs do nothing (games bring their own driver), and functions not emulated log once and return.
/// </summary>
public sealed partial class HleBios : ISwiHandler
{
    /// <summary>What GetBiosChecksum returns for the GBA BIOS.</summary>
    public const uint Checksum = 0xBAAE187F;

    /// <summary>The BIOS's IRQ check flags, which games' IRQ handlers OR in (0x03007FF8, mirrored at 0x03FFFFF8).</summary>
    public const uint IrqFlagsAddress = 0x03007FF8;

    /// <summary>What a protected BIOS read gives after a SWI returns.</summary>
    public const uint LatchAfterSwi = 0xE3A02004;

    private const uint NoWait = uint.MaxValue;

    private readonly GbaBus _bus;
    private readonly InterruptController _interrupts;
    private readonly IoRegisters _io;
    private readonly bool[] _reported = new bool[256];
    private uint _waitAddress = NoWait;

    /// <summary>The CPU running the SWI being handled (set by <see cref="HandleSwi"/>).</summary>
    private Arm7Tdmi? _caller;

    /// <summary>
    /// A long SWI that stopped for an IRQ. The BIOS runs SWIs in System mode (GBATEK "How BIOS Processes SWIs"),
    /// copying the caller's CPSR I bit (as mGBA's BIOS replacement, hle-bios.s, does too), so an IRQ is taken in the
    /// middle of a copy or decompression, and the BIOS carries on when the handler returns. CpuSet and CpuFastSet do
    /// the same: when the CPU would take an IRQ, they keep their progress here and move PC back onto the SWI, so the
    /// IRQ returns to it and it goes on from there. The call is recognized by its address, arguments and stack pointer,
    /// which the IRQ handler preserves. Only one SWI is suspended at a time; a SWI called by the IRQ handler meanwhile
    /// runs to its end. Source, Destination and Size are for the decompression functions.
    /// </summary>
    private struct Suspended
    {
        public bool Active;
        public byte Function;
        public uint Address, R0, R1, R2, Sp;
        public uint Source, Destination, Value;
        public int Done, Size;
    }

    private Suspended _suspended;

    public HleBios(GbaBus bus, InterruptController interrupts, IoRegisters io)
    {
        _bus = bus;
        _interrupts = interrupts;
        _io = io;
    }

    /// <summary>True while the CPU waits in IntrWait or VBlankIntrWait (for tests).</summary>
    internal bool Waiting => _waitAddress != NoWait;

    /// <summary>The address of the IntrWait SWI the CPU is halted in, if any (the IRQ flags live in IWRAM).</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("HLE ", 2);
        writer.Write(_waitAddress);
        // Version 2: a SWI suspended for an IRQ.
        writer.Write(_suspended.Active);
        writer.Write(_suspended.Function);
        foreach (uint value in (ReadOnlySpan<uint>)[_suspended.Address, _suspended.R0, _suspended.R1, _suspended.R2,
                     _suspended.Sp, _suspended.Source, _suspended.Destination, _suspended.Value])
            writer.Write(value);
        writer.Write(_suspended.Done);
        writer.Write(_suspended.Size);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        ushort version = reader.OpenChunk("HLE ", 2);
        _waitAddress = reader.ReadUInt32();
        _suspended = default;
        if (version >= 2)
        {
            _suspended.Active = reader.ReadBool();
            _suspended.Function = reader.ReadByte();
            _suspended.Address = reader.ReadUInt32();
            _suspended.R0 = reader.ReadUInt32();
            _suspended.R1 = reader.ReadUInt32();
            _suspended.R2 = reader.ReadUInt32();
            _suspended.Sp = reader.ReadUInt32();
            _suspended.Source = reader.ReadUInt32();
            _suspended.Destination = reader.ReadUInt32();
            _suspended.Value = reader.ReadUInt32();
            _suspended.Done = reader.ReadInt32();
            _suspended.Size = reader.ReadInt32();
        }
        reader.EndChunk();
    }

    /// <summary>The IRQ check flags at <see cref="IrqFlagsAddress"/>.</summary>
    public ushort IrqFlags
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(_bus.Iwram.AsSpan(0x7FF8));
        set => BinaryPrimitives.WriteUInt16LittleEndian(_bus.Iwram.AsSpan(0x7FF8), value);
    }

    public bool HandleSwi(Arm7Tdmi cpu, int function)
    {
        uint[] r = cpu.R;
        _caller = cpu;
        switch (function)
        {
            case 0x00: SoftReset(cpu); return true;
            case 0x01: RegisterRamReset(r[0]); break;
            case 0x02: cpu.Halted = true; break;
            case 0x03: cpu.Halted = true; break; // Stop: no low-power state yet, so it waits like Halt
            case 0x04: IntrWait(cpu, r[0] != 0, (ushort)r[1]); break;
            case 0x05:
                r[0] = 1;
                r[1] = 1;
                IntrWait(cpu, true, (ushort)GbaInterrupt.VBlank);
                break;
            case 0x06: Div(r, (int)r[0], (int)r[1]); break;
            case 0x07: Div(r, (int)r[1], (int)r[0]); break;
            case 0x08: r[0] = BiosMath.Sqrt(r[0]); break;
            case 0x09:
            {
                r[0] = (uint)BiosMath.ArcTan((int)r[0], out int r1, out int r3);
                r[1] = (uint)r1;
                r[3] = (uint)r3;
                break;
            }
            case 0x0A:
            {
                int r1 = (int)r[1];
                r[0] = BiosMath.ArcTan2((int)r[0], (int)r[1], ref r1);
                r[1] = (uint)r1;
                r[3] = 0x170;
                break;
            }
            case 0x0B: CpuSet(r[0], r[1], r[2], 1); break;
            case 0x0C: CpuFastSet(r[0], r[1], r[2]); break;
            case 0x0D:
                r[0] = Checksum;
                r[1] = 1;
                r[3] = 0x4000;
                break;
            case 0x0E: BgAffineSet(r[0], r[1], (int)r[2]); break;
            case 0x0F: ObjAffineSet(r[0], r[1], (int)r[2], r[3]); break;
            case 0x10: BitUnPack(r[0], r[1], r[2]); break;
            case 0x11: Lz77UnComp(r[0], r[1], vram: false); break;
            case 0x12: Lz77UnComp(r[0], r[1], vram: true); break;
            case 0x13: HuffUnComp(r[0], r[1]); break;
            case 0x14: RlUnComp(r[0], r[1], vram: false); break;
            case 0x15: RlUnComp(r[0], r[1], vram: true); break;
            case 0x16: Diff8UnFilter(r[0], r[1], vram: false); break;
            case 0x17: Diff8UnFilter(r[0], r[1], vram: true); break;
            case 0x18: Diff16UnFilter(r[0], r[1]); break;
            case 0x19: SoundBias(r[0]); break;
            case 0x1A or 0x1B or 0x1C or 0x1D or 0x1E or 0x28 or 0x29:
                Report(function, "is the BIOS sound driver, which games replace with their own; it does nothing");
                break;
            case 0x1F: r[0] = MidiKey2Freq(r[0], (byte)r[1], (byte)r[2]); break;
            case 0x25: r[0] = 1; break; // MultiBoot: booting a slave over the cable isn't emulated, so it fails
            default: Report(function, "is not emulated yet; it does nothing"); break;
        }
        _bus.BiosLatch = LatchAfterSwi;
        return true;
    }

    private void Report(int function, string what)
    {
        if (_reported[function & 0xFF]) return;
        _reported[function & 0xFF] = true;
        Console.Error.WriteLine($"GBA BIOS: SWI 0x{function:X2} {what}.");
    }

    /// <summary>
    /// SWI 19h: ramps SOUNDBIAS's level to 0x000 (r0 = 0) or 0x200, keeping the other bits. GBATEK "BIOS Sound
    /// Functions": the BIOS "increments or decrements the current level of the SOUNDBIAS register (with short delays)
    /// until reaching the desired new level", with "a fixed delay count of 8" on the GBA. Each step moves the level by
    /// <see cref="BiasStep"/> and writes the register, then spends <see cref="BiasStepCycles"/> through the bus, so
    /// the mixer and every other event see each level as time passes, as with the BIOS's busy loop.
    /// </summary>
    private void SoundBias(uint level)
    {
        int target = level != 0 ? 0x200 : 0;
        int current = _io.Read16(SoundBiasOffset) & BiasLevelMask;
        while (current != target)
        {
            current += current < target ? BiasStep : -BiasStep;
            ushort bias = _io.Read16(SoundBiasOffset);
            _io.Write16(SoundBiasOffset, (ushort)((bias & ~0x3FF) | current));
            _bus.Idle(BiasStepCycles);
        }
    }

    private const uint SoundBiasOffset = 0x088;

    // GBATEK "GBA Sound Control Registers": the level is SOUNDBIAS bits 1-9 (bit 0 is unused), so the smallest step
    // of the level is 2.
    private const int BiasLevelMask = 0x3FE;

    /// <summary>
    /// The level's change per step: one unit of the 9-bit level (bits 1-9). GBATEK doesn't give the BIOS's step; this
    /// is an assumption (the finest step the register has).
    /// </summary>
    internal const int BiasStep = 2;

    /// <summary>
    /// The cycles each step takes: GBATEK gives the GBA's "fixed delay count of 8", a count for the BIOS's delay
    /// loop ("SUB R0,1 / BGT LOP", GBATEK "BIOS Misc Functions", WaitByLoop). Run from the BIOS in Thumb state, an
    /// iteration is SUB (1S) plus a taken BGT (2S + 1N), 4 cycles at the BIOS's 1-cycle accesses: 8 x 4 = 32. The
    /// step's own register read and write aren't counted. An assumption: GBATEK documents only the count.
    /// </summary>
    internal const int BiasStepCycles = 8 * 4;

    /// <summary>
    /// SWI 1Fh: the sample rate for MIDI key <paramref name="key"/> with fine adjustment <paramref name="fine"/>
    /// (1/256 halftones) of the wave whose rate is the word at <paramref name="wave"/> + 4. That read isn't BIOS
    /// protected, which games and test ROMs use to read the BIOS (GBATEK "BIOS Sound Functions").
    /// </summary>
    private uint MidiKey2Freq(uint wave, byte key, byte fine)
    {
        uint at = wave + 4;
        uint rate = at < GbaBus.BiosSize
            ? (uint)(_bus.Peek(at & ~3u) | _bus.Peek((at & ~3u) + 1) << 8 | _bus.Peek((at & ~3u) + 2) << 16 | _bus.Peek((at & ~3u) + 3) << 24)
            : _bus.Read32(at, Access.NonSequential);
        return BiosMath.MidiKey2Freq(rate, key, fine);
    }

    private static void Div(uint[] r, int numerator, int denominator)
    {
        var (quotient, remainder, abs) = BiosMath.Div(numerator, denominator);
        r[0] = (uint)quotient;
        r[1] = (uint)remainder;
        r[3] = (uint)abs;
    }

    /// <summary>
    /// SWI 04h: waits until one of <paramref name="mask"/>'s flags is set in <see cref="IrqFlags"/> (games' IRQ
    /// handlers set them), then clears it. It sets IME, halts the CPU and moves PC back onto the SWI: the IRQ that
    /// wakes the CPU returns to the SWI, which runs again and checks the flags, and halts again if needed.
    /// </summary>
    private void IntrWait(Arm7Tdmi cpu, bool discardOld, ushort mask)
    {
        uint address = cpu.ExecutingAddress;
        bool rerun = _waitAddress == address;
        _waitAddress = NoWait;
        _interrupts.MasterEnable = true;
        if (discardOld && !rerun)
        {
            IrqFlags &= (ushort)~mask;
        }
        else if ((IrqFlags & mask) != 0)
        {
            IrqFlags &= (ushort)~mask;
            return;
        }
        cpu.Halted = true;
        _waitAddress = address;
        cpu.Branch(address, cpu.Thumb);
    }

    /// <summary>SWI 00h: clears the top 0x200 bytes of IWRAM, resets the registers and restarts the game.</summary>
    private void SoftReset(Arm7Tdmi cpu)
    {
        bool toRam = _bus.Iwram[0x7FFA] != 0;
        _bus.Iwram.AsSpan(0x7E00, 0x200).Clear();
        _waitAddress = NoWait;
        _suspended = default;
        GbaBios.ResetRegisters(cpu);
        _bus.BiosLatch = LatchAfterSwi;
        cpu.Branch(toRam ? 0x02000000u : 0x08000000u, false);
    }

    /// <summary>SWI 01h: clears the memories and register groups the flags in <paramref name="flags"/> select.</summary>
    private void RegisterRamReset(uint flags)
    {
        _io.Write16(0x000, 0x0080); // DISPCNT: forced blank, always
        if ((flags & 0x01) != 0) _bus.Ewram.AsSpan().Clear();
        if ((flags & 0x02) != 0) _bus.Iwram.AsSpan(0, GbaBus.IwramSize - 0x200).Clear();
        if ((flags & 0x04) != 0) _bus.Palette.AsSpan().Clear();
        if ((flags & 0x08) != 0) _bus.Vram.AsSpan().Clear();
        if ((flags & 0x10) != 0) _bus.Oam.AsSpan().Clear();
        if ((flags & 0x20) != 0)
        {
            ClearIo(0x120, 0x12E);
            _io.Write16(0x134, 0x8000); // RCNT
            ClearIo(0x140, 0x15A);
        }
        if ((flags & 0x40) != 0)
        {
            // The FIFOs are emptied rather than written with zeros, which would queue silent samples.
            ClearIo(0x060, 0x09E);
            _io.Write16(0x082, 0x8800); // SOUNDCNT_H: reset FIFO A and B
            _io.Write16(0x082, 0);
            ClearIo(0x0A8, 0x0AE);
            _io.Write16(0x088, 0x0200); // SOUNDBIAS
        }
        if ((flags & 0x80) != 0)
        {
            ClearIo(0x002, 0x05E);
            // The affine BGs' PA and PD come back as 1.0 (0x100), the identity.
            _io.Write16(0x020, 0x100);
            _io.Write16(0x026, 0x100);
            _io.Write16(0x030, 0x100);
            _io.Write16(0x036, 0x100);
            ClearIo(0x0B0, 0x0DE);
            ClearIo(0x100, 0x10E);
            ClearIo(0x200, 0x20A); // IE, IF (writing 0 leaves it), WAITCNT, IME; HALTCNT is left alone
        }
    }

    private void ClearIo(uint first, uint last)
    {
        for (uint offset = first; offset <= last; offset += 2)
            _io.Write16(offset, 0);
    }

    /// <summary>
    /// SWI 0Bh: copies or fills (r2 bit 24) r2's bits 0-20 halfwords, or words with bit 26, from r0 to r1.
    /// Like the BIOS, it does nothing when the source is in the BIOS area. It stops for an IRQ every
    /// <paramref name="step"/> units (<see cref="Suspended"/>); a fill keeps the value it read first, as the BIOS
    /// keeps it in a register.
    /// </summary>
    private void CpuSet(uint source, uint destination, uint control, int step)
    {
        if ((source & 0x0E000000) == 0) return;
        int count = (int)(control & 0x1FFFFF);
        bool fill = (control & (1u << 24)) != 0;
        bool words = (control & (1u << 26)) != 0;
        uint unit = words ? 4u : 2u;
        source &= ~(unit - 1);
        destination &= ~(unit - 1);
        byte function = step == 1 ? (byte)0x0B : (byte)0x0C;
        int start = 0;
        uint value = 0;
        if (TryResume(function, out var progress))
        {
            start = progress.Done;
            value = progress.Value;
        }
        for (int i = start; i < count; i++)
        {
            var access = i == start ? Access.NonSequential : Access.Sequential;
            uint from = fill ? source : source + (uint)i * unit, to = destination + (uint)i * unit;
            if (i == 0 || !fill) value = words ? _bus.Read32(from, access) : _bus.Read16(from, access);
            if (words) _bus.Write32(to, value, access);
            else _bus.Write16(to, (ushort)value, access);
            if ((i + 1) % step == 0 && i + 1 < count && IrqWaiting)
            {
                Suspend(function, new Suspended { Done = i + 1, Value = value });
                return;
            }
        }
    }

    /// <summary>SWI 0Ch: CpuSet in words, in blocks of 8 (the BIOS's LDM/STM), which an IRQ doesn't split.</summary>
    private void CpuFastSet(uint source, uint destination, uint control)
    {
        if ((source & 0x0E000000) == 0) return;
        int count = (int)((control & 0x1FFFFF) + 7) & ~7;
        CpuSet(source, destination, (control & (1u << 24)) | (1u << 26) | (uint)count, 8);
    }

    /// <summary>True when the CPU would take an IRQ now (IME, IE and IF, and the caller's CPSR I clear) and no SWI is suspended.</summary>
    private bool IrqWaiting => _interrupts.IrqLine && (_caller!.Cpsr & 0x80) == 0 && !_suspended.Active;

    /// <summary>Keeps <paramref name="progress"/> and moves PC back onto the SWI, so the IRQ returns to it.</summary>
    private void Suspend(byte function, Suspended progress)
    {
        Arm7Tdmi cpu = _caller!;
        uint[] r = cpu.R;
        progress.Active = true;
        progress.Function = function;
        progress.Address = cpu.ExecutingAddress;
        (progress.R0, progress.R1, progress.R2, progress.Sp) = (r[0], r[1], r[2], r[13]);
        _suspended = progress;
        cpu.Branch(progress.Address, cpu.Thumb);
    }

    /// <summary>True, with its progress, when this SWI is the one <see cref="Suspend"/> left; that ends the suspension.</summary>
    private bool TryResume(byte function, out Suspended progress)
    {
        progress = _suspended;
        uint[] r = _caller!.R;
        if (!progress.Active || progress.Function != function || progress.Address != _caller.ExecutingAddress
            || progress.R0 != r[0] || progress.R1 != r[1] || progress.R2 != r[2] || progress.Sp != r[13])
            return false;
        _suspended = default;
        return true;
    }

    /// <summary>
    /// SWI 0Eh: per 20-byte source entry (center in the original picture as 24.8, center on screen, 8.8 scales,
    /// angle), writes the 16-byte BG rotation/scaling parameters: PA, PB, PC, PD and the 24.8 start X and Y.
    /// </summary>
    private void BgAffineSet(uint source, uint destination, int count)
    {
        for (int i = 0; i < count; i++)
        {
            int originX = (int)_bus.Read32(source, Access.NonSequential);
            int originY = (int)_bus.Read32(source + 4, Access.Sequential);
            int centerX = (short)_bus.Read16(source + 8, Access.Sequential);
            int centerY = (short)_bus.Read16(source + 10, Access.Sequential);
            int scaleX = (short)_bus.Read16(source + 12, Access.Sequential);
            int scaleY = (short)_bus.Read16(source + 14, Access.Sequential);
            ushort angle = _bus.Read16(source + 16, Access.Sequential);
            source += 20;

            var (pa, pb, pc, pd) = BiosMath.Affine(scaleX, scaleY, angle);
            int startX = originX - (pa * centerX + pb * centerY);
            int startY = originY - (pc * centerX + pd * centerY);
            _bus.Write16(destination, (ushort)pa, Access.NonSequential);
            _bus.Write16(destination + 2, (ushort)pb, Access.Sequential);
            _bus.Write16(destination + 4, (ushort)pc, Access.Sequential);
            _bus.Write16(destination + 6, (ushort)pd, Access.Sequential);
            _bus.Write32(destination + 8, (uint)startX, Access.Sequential);
            _bus.Write32(destination + 12, (uint)startY, Access.Sequential);
            destination += 16;
        }
    }

    /// <summary>
    /// SWI 0Fh: per 8-byte source entry (8.8 scales, angle), writes PA, PB, PC and PD <paramref name="stride"/>
    /// bytes apart (2 for a packed array, 8 to write straight into OAM).
    /// </summary>
    private void ObjAffineSet(uint source, uint destination, int count, uint stride)
    {
        for (int i = 0; i < count; i++)
        {
            int scaleX = (short)_bus.Read16(source, Access.NonSequential);
            int scaleY = (short)_bus.Read16(source + 2, Access.Sequential);
            ushort angle = _bus.Read16(source + 4, Access.Sequential);
            source += 8;

            var (pa, pb, pc, pd) = BiosMath.Affine(scaleX, scaleY, angle);
            _bus.Write16(destination, (ushort)pa, Access.NonSequential);
            _bus.Write16(destination + stride, (ushort)pb, Access.NonSequential);
            _bus.Write16(destination + stride * 2, (ushort)pc, Access.NonSequential);
            _bus.Write16(destination + stride * 3, (ushort)pd, Access.NonSequential);
            destination += stride * 4;
        }
    }
}
