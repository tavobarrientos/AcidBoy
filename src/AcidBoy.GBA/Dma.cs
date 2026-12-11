using System.Numerics;
using System.Runtime.CompilerServices;
using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>
/// The four DMA channels (0xB0-0xDE). GBATEK "GBA DMA Transfers".
/// Each transfer goes through the bus, which charges its waitstates and lets time pass, so the CPU is stalled for
/// as long as the transfer takes. Transfers run inside scheduler events (the LCD's blanks, <see cref="EventId.Dma"/>),
/// whose bus accesses advance the scheduler again: triggers that arrive meanwhile only mark a channel active, and one
/// non-recursive loop moves a unit of the highest-priority (lowest-numbered) active channel at a time, which gives
/// DMA0 &gt; 1 &gt; 2 &gt; 3 and lets a higher channel interrupt a lower one between units.
/// </summary>
public sealed class Dma
{
    public const uint BaseOffset = 0xB0;
    private const int ChannelStride = 12;

    /// <summary>The start delay of an immediate transfer after its enable write.</summary>
    public const int StartDelay = 2;

    private const ushort DestControl = 0x0060, SourceControl = 0x0180, Repeat = 0x0200, Word = 0x0400;
    private const ushort Timing = 0x3000, IrqEnable = 0x4000, Enable = 0x8000;
    private const int TimingImmediate = 0, TimingVBlank = 1, TimingHBlank = 2, TimingSpecial = 3;

    /// <summary>The words a sound FIFO request moves (GBATEK "DMA Transfers", Sound DMA).</summary>
    public const int FifoUnits = 4;
    private const int Increment = 0, Decrement = 1, Fixed = 2, IncrementReload = 3;

    // GBATEK: DMA0 is limited to internal memory; only DMA3 reaches the game pak with its destination.
    private static readonly uint[] SourceMask = [0x07FF_FFFF, 0x0FFF_FFFF, 0x0FFF_FFFF, 0x0FFF_FFFF];
    private static readonly uint[] DestMask = [0x07FF_FFFF, 0x07FF_FFFF, 0x07FF_FFFF, 0x0FFF_FFFF];
    private static readonly int[] CountMask = [0x3FFF, 0x3FFF, 0x3FFF, 0xFFFF];
    private static readonly ushort[] ControlMask = [0xF7E0, 0xF7E0, 0xF7E0, 0xFFE0]; // bit 11: DMA3's game pak DRQ

    private readonly Scheduler _scheduler;
    private readonly InterruptController _interrupts;
    private readonly IArmBus _bus;
    private readonly GbaBus? _gba; // the console's bus, called directly (tests pass other buses)

    // The registers as written.
    private readonly uint[] _sad = new uint[4];
    private readonly uint[] _dad = new uint[4];
    private readonly ushort[] _count = new ushort[4];
    private readonly ushort[] _control = new ushort[4];

    // The internal latches, loaded when a channel is enabled.
    private readonly uint[] _source = new uint[4];
    private readonly uint[] _dest = new uint[4];
    private readonly int[] _remaining = new int[4];
    private readonly int[] _latchedCount = new int[4];
    private readonly bool[] _fresh = new bool[4];
    private readonly bool[] _fifo = new bool[4]; // DMA1/2 with special timing: sound FIFO mode
    private readonly long[] _startAt = new long[4];

    private int _active;
    private bool _running;
    private uint _latch;

    public Dma(Scheduler scheduler, IoRegisters io, InterruptController interrupts, IArmBus bus)
    {
        _scheduler = scheduler;
        _interrupts = interrupts;
        _bus = bus;
        _gba = bus as GbaBus;
        Array.Fill(_startAt, long.MaxValue);
        for (int i = 0; i < 4; i++)
        {
            int ch = i;
            uint offset = BaseOffset + (uint)(ChannelStride * i);
            // SAD, DAD and CNT_L are write-only.
            io.Register(offset, null, (v, m) => _sad[ch] = MergeLow(_sad[ch], v, m));
            io.Register(offset + 2, null, (v, m) => _sad[ch] = MergeHigh(_sad[ch], v, m));
            io.Register(offset + 4, null, (v, m) => _dad[ch] = MergeLow(_dad[ch], v, m));
            io.Register(offset + 6, null, (v, m) => _dad[ch] = MergeHigh(_dad[ch], v, m));
            io.Register(offset + 8, null, (v, m) => _count[ch] = IoRegisters.Merge(_count[ch], v, m));
            io.Register(offset + 10, () => _control[ch], (v, m) => WriteControl(ch, IoRegisters.Merge(_control[ch], v, m)));
        }
        scheduler.Register(EventId.Dma, OnStartEvent);
    }

    /// <summary>DMAxCNT_H.</summary>
    public ushort Control(int channel) => _control[channel];

    /// <summary>True while a transfer is moving data.</summary>
    public bool IsRunning => _running;

    /// <summary>The LCD entered VBlank (line 160): starts the enabled VBlank-timed channels.</summary>
    public void OnVBlank() => TriggerTiming(TimingVBlank);

    /// <summary>The LCD entered HBlank on a visible line: starts the enabled HBlank-timed channels.</summary>
    public void OnHBlank() => TriggerTiming(TimingHBlank);

    // Special timing: DMA1/2 feed the sound FIFOs (RequestFifo) and DMA3 does video capture (OnVideoLine); on DMA0 it
    // is prohibited and never starts.

    /// <summary>The first line a video capture transfer runs on, and the line that stops it.</summary>
    public const int CaptureFirstLine = 2, CaptureStopLine = 162;

    /// <summary>
    /// A new line started (VCOUNT is <paramref name="line"/>): DMA3 video capture. GBATEK "GBA DMA Transfers", Video
    /// Capture Mode: with special timing, DMA3 "is started when VCOUNT=2, it is then repeated each scanline, and it gets
    /// stopped when VCOUNT=162", working like an HBlank DMA. Each start moves the count latched at enable or at the last
    /// repeat (games set the repeat bit and the units per line); without the repeat bit the first transfer ends it as any
    /// transfer would. At line 162 the hardware clears DMA3's enable bit.
    /// </summary>
    public void OnVideoLine(int line)
    {
        const int ch = 3;
        ushort control = _control[ch];
        if ((control & Enable) == 0 || TimingOf(control) != TimingSpecial) return;
        if (line == CaptureStopLine)
        {
            _control[ch] = (ushort)(control & ~Enable);
            _active &= ~(1 << ch);
            return;
        }
        if (line < CaptureFirstLine || line >= CaptureStopLine) return;
        Activate(ch);
        Run();
    }

    /// <summary>
    /// A sound FIFO ran low (GBATEK "GBA Sound Channel A and B - DMA Sound"): starts DMA1 or DMA2 if it is enabled
    /// with special timing and its destination is that FIFO (0x040000A0 or 0x040000A4). In this mode a channel moves
    /// <see cref="FifoUnits"/> words to the fixed destination, whatever its count and word bit say.
    /// </summary>
    public void RequestFifo(uint fifoAddress)
    {
        bool any = false;
        for (int ch = 1; ch <= 2; ch++)
        {
            if (!_fifo[ch] || (_control[ch] & Enable) == 0 || _dest[ch] != fifoAddress) continue;
            Activate(ch);
            any = true;
        }
        if (any) Run();
    }

    private static uint MergeLow(uint current, ushort value, ushort mask) =>
        (current & 0xFFFF_0000) | IoRegisters.Merge((ushort)current, value, mask);

    private static uint MergeHigh(uint current, ushort value, ushort mask) =>
        (current & 0x0000_FFFF) | ((uint)IoRegisters.Merge((ushort)(current >> 16), value, mask) << 16);

    private static int TimingOf(ushort control) => (control & Timing) >> 12;

    private void WriteControl(int ch, ushort value)
    {
        value &= ControlMask[ch];
        ushort old = _control[ch];
        _control[ch] = value;
        _fifo[ch] = ch is 1 or 2 && TimingOf(value) == TimingSpecial;

        if ((old & Enable) == 0 && (value & Enable) != 0)
        {
            int size = _fifo[ch] || (value & Word) != 0 ? 4 : 2;
            _source[ch] = _sad[ch] & SourceMask[ch] & (uint)~(size - 1);
            _dest[ch] = _dad[ch] & DestMask[ch] & (uint)~(size - 1);
            _latchedCount[ch] = CountOf(ch);
            _remaining[ch] = _fifo[ch] ? FifoUnits : _latchedCount[ch];
            if (TimingOf(value) == TimingImmediate)
            {
                _startAt[ch] = _scheduler.Now + StartDelay;
                ScheduleStart();
            }
        }
        else if ((old & Enable) != 0 && (value & Enable) == 0)
        {
            _active &= ~(1 << ch);
            if (_startAt[ch] != long.MaxValue)
            {
                _startAt[ch] = long.MaxValue;
                ScheduleStart();
            }
        }
    }

    /// <summary>
    /// The number of units the channel latched when it was last enabled (0 in the count register means the maximum).
    /// The EEPROM uses DMA3's to tell its address width.
    /// </summary>
    public int LatchedCount(int ch) => _latchedCount[ch];

    /// <summary>
    /// The registers, every channel's latches and pending start, and the transfer latch. States are taken between
    /// frames, where no transfer is moving (they run to the end inside the event that starts them).
    /// </summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("DMA ", 1);
        writer.Write(_sad);
        writer.Write(_dad);
        writer.Write(_count);
        writer.Write(_control);
        writer.Write(_source);
        writer.Write(_dest);
        writer.Write(_remaining);
        writer.Write(_latchedCount);
        writer.Write(_fresh);
        writer.Write(_fifo);
        writer.Write(_startAt);
        writer.Write(_active);
        writer.Write(_latch);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("DMA ", 1);
        reader.ReadInto<uint>(_sad);
        reader.ReadInto<uint>(_dad);
        reader.ReadInto<ushort>(_count);
        reader.ReadInto<ushort>(_control);
        reader.ReadInto<uint>(_source);
        reader.ReadInto<uint>(_dest);
        reader.ReadInto<int>(_remaining);
        reader.ReadInto<int>(_latchedCount);
        reader.ReadInto<bool>(_fresh);
        reader.ReadInto<bool>(_fifo);
        reader.ReadInto<long>(_startAt);
        _active = reader.ReadInt32() & 0xF;
        _latch = reader.ReadUInt32();
        reader.EndChunk();
        _running = false;
    }

    private int CountOf(int ch)
    {
        int count = _count[ch] & CountMask[ch];
        return count == 0 ? CountMask[ch] + 1 : count;
    }

    private void ScheduleStart()
    {
        long next = long.MaxValue;
        foreach (long at in _startAt)
            if (at < next) next = at;
        if (next == long.MaxValue) _scheduler.Cancel(EventId.Dma);
        else _scheduler.Schedule(EventId.Dma, next);
    }

    private void OnStartEvent(long late)
    {
        long now = _scheduler.Now;
        for (int ch = 0; ch < 4; ch++)
        {
            if (_startAt[ch] > now) continue;
            _startAt[ch] = long.MaxValue;
            Activate(ch);
        }
        ScheduleStart();
        Run();
    }

    private void TriggerTiming(int timing)
    {
        bool any = false;
        for (int ch = 0; ch < 4; ch++)
        {
            ushort control = _control[ch];
            if ((control & Enable) == 0 || TimingOf(control) != timing) continue;
            Activate(ch);
            any = true;
        }
        if (any) Run();
    }

    private void Activate(int ch)
    {
        int bit = 1 << ch;
        if ((_active & bit) != 0) return; // still busy with the last trigger
        _active |= bit;
        _fresh[ch] = true;
    }

    /// <summary>Moves units until no channel is active. A call made while a transfer runs returns at once.</summary>
    private void Run()
    {
        if (_running) return;
        _running = true;
        int last = -1;
        while (_active != 0)
        {
            int ch = BitOperations.TrailingZeroCount(_active);
            if (_fresh[ch])
            {
                // GBATEK: 2I of processing per transfer, 4I when both ends are in the game pak.
                _fresh[ch] = false;
                BusIdle(_source[ch] >= 0x0800_0000 && _dest[ch] >= 0x0800_0000 ? 4 : 2);
                last = -1;
                continue;
            }
            MoveUnit(ch, ch == last ? Access.Sequential : Access.NonSequential);
            last = ch;
            if (--_remaining[ch] == 0) Finish(ch);
        }
        _running = false;
    }

    private void MoveUnit(int ch, Access access)
    {
        ushort control = _control[ch];
        uint source = _source[ch], dest = _dest[ch];
        bool fifo = _fifo[ch];
        int size;
        if (fifo || (control & Word) != 0)
        {
            size = 4;
            if (source >= 0x0200_0000) _latch = BusRead32(source, access);
            else BusIdle(1); // BIOS and unused memory: the DMA writes its last value again (hardware behaviour, not in GBATEK)
            BusWrite32(dest, _latch, access);
        }
        else
        {
            size = 2;
            if (source >= 0x0200_0000)
            {
                uint half = BusRead16(source, access);
                _latch = half | (half << 16);
            }
            else BusIdle(1);
            BusWrite16(dest, (ushort)(_latch >> (int)((dest & 2) * 8)), access);
        }

        // Hardware behaviour (as mGBA and NanoBoyAdvance emulate it, not stated in GBATEK): a game pak ROM source always increments.
        int sourceStep = source is >= 0x0800_0000 and < 0x0E00_0000
            ? size
            : Step((control & SourceControl) >> 7, size);
        _source[ch] = (uint)(source + sourceStep) & SourceMask[ch];
        if (!fifo) _dest[ch] = (uint)(dest + Step((control & DestControl) >> 5, size)) & DestMask[ch];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort BusRead16(uint address, Access access) =>
        _gba is { } bus ? bus.Read16(address, access) : _bus.Read16(address, access);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint BusRead32(uint address, Access access) =>
        _gba is { } bus ? bus.Read32(address, access) : _bus.Read32(address, access);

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

    private static int Step(int mode, int size) => mode switch
    {
        Decrement => -size,
        Fixed => 0,
        _ => size, // Increment, IncrementReload, and the prohibited source mode 3
    };

    private void Finish(int ch)
    {
        _active &= ~(1 << ch);
        ushort control = _control[ch];
        if ((control & Repeat) != 0 && TimingOf(control) != TimingImmediate)
        {
            _latchedCount[ch] = CountOf(ch);
            _remaining[ch] = _fifo[ch] ? FifoUnits : _latchedCount[ch];
            if (!_fifo[ch] && (control & DestControl) >> 5 == IncrementReload)
                _dest[ch] = _dad[ch] & DestMask[ch] & (uint)~((control & Word) != 0 ? 3 : 1);
        }
        else
        {
            _control[ch] = (ushort)(control & ~Enable);
        }

        if ((control & IrqEnable) != 0)
            _interrupts.Request((GbaInterrupt)((int)GbaInterrupt.Dma0 << ch));
    }
}
