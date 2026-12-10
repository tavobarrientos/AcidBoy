using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>
/// The four timers (TM0CNT_L-TM3CNT_H, 0x100-0x10E). GBATEK "GBA Timers".
/// A running timer's counter is computed from the cycle it was last rebased at, so nothing ticks per cycle; only the
/// overflows are scheduler events (<see cref="EventId.Timer0"/> to <see cref="EventId.Timer3"/>). A count-up timer has
/// no event: it ticks when the timer below it overflows.
/// </summary>
public sealed class Timers
{
    public const uint BaseOffset = 0x100;

    private const ushort ControlMask = 0x00C7; // prescaler, count-up, IRQ, enable
    private const int Prescaler = 0x0003, CountUp = 0x0004, IrqEnable = 0x0040, Enable = 0x0080;
    private static readonly int[] PrescalerShift = [0, 6, 8, 10]; // F/1, F/64, F/256, F/1024

    private readonly Scheduler _scheduler;
    private readonly InterruptController _interrupts;

    private readonly ushort[] _reload = new ushort[4];
    private readonly ushort[] _control = new ushort[4];
    /// <summary>The counter at <see cref="_start"/> (running, not count-up) or the counter itself (otherwise).</summary>
    private readonly int[] _counter = new int[4];
    private readonly long[] _start = new long[4];

    /// <summary>Raised on every overflow with the timer's index (0-3): the sound FIFOs' clock.</summary>
    public event Action<int>? Overflow;

    public Timers(Scheduler scheduler, IoRegisters io, InterruptController interrupts)
    {
        _scheduler = scheduler;
        _interrupts = interrupts;
        for (int i = 0; i < 4; i++)
        {
            int timer = i;
            uint offset = BaseOffset + (uint)(4 * i);
            io.Register(offset, () => Counter(timer), (v, m) => _reload[timer] = IoRegisters.Merge(_reload[timer], v, m));
            io.Register(offset + 2, () => _control[timer], (v, m) => WriteControl(timer, IoRegisters.Merge(_control[timer], v, m)));
            scheduler.Register(EventId.Timer0 + i, late => OnOverflowEvent(timer, late));
        }
    }

    /// <summary>The registers and the lazy counters' bases; the overflow events are in the scheduler's state.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("TIMR", 1);
        writer.Write(_reload);
        writer.Write(_control);
        writer.Write(_counter);
        writer.Write(_start);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("TIMR", 1);
        reader.ReadInto<ushort>(_reload);
        reader.ReadInto<ushort>(_control);
        reader.ReadInto<int>(_counter);
        reader.ReadInto<long>(_start);
        reader.EndChunk();
        for (int i = 0; i < 4; i++) _control[i] &= ControlMask;
        _control[0] &= unchecked((ushort)~CountUp);
    }

    /// <summary>The reload value last written to TMxCNT_L.</summary>
    public ushort Reload(int timer) => _reload[timer];

    /// <summary>TMxCNT_H.</summary>
    public ushort Control(int timer) => _control[timer];

    /// <summary>The counter as TMxCNT_L reads it.</summary>
    public ushort Counter(int timer)
    {
        if (!Ticking(timer)) return (ushort)_counter[timer];
        long ticks = (_scheduler.Now - _start[timer]) >> PrescalerShift[_control[timer] & Prescaler];
        long value = _counter[timer] + ticks;
        if (value >= 0x10000)
        {
            // Only possible while the overflow event is due but has not run yet (a read from inside another event).
            int reload = _reload[timer];
            value = reload + (value - 0x10000) % (0x10000 - reload);
        }
        return (ushort)value;
    }

    /// <summary>True when the timer counts cycles itself (enabled and not count-up).</summary>
    private bool Ticking(int timer) => (_control[timer] & Enable) != 0 && !IsCountUp(timer);

    private bool IsCountUp(int timer) => timer > 0 && (_control[timer] & CountUp) != 0;

    private void WriteControl(int timer, ushort value)
    {
        value &= ControlMask;
        if (timer == 0) value &= unchecked((ushort)~CountUp);
        ushort old = _control[timer];
        if (old == value) return;

        // Latch the live counter before the prescaler, count-up or enable bit changes under it.
        _counter[timer] = Counter(timer);
        _control[timer] = value;
        if ((old & Enable) == 0 && (value & Enable) != 0)
            _counter[timer] = _reload[timer]; // GBATEK: the reload is copied when the start bit goes from 0 to 1
        _start[timer] = _scheduler.Now;
        ScheduleOverflow(timer, _scheduler.Now);
    }

    private void ScheduleOverflow(int timer, long from)
    {
        var id = EventId.Timer0 + timer;
        if (Ticking(timer))
            _scheduler.Schedule(id, from + ((long)(0x10000 - _counter[timer]) << PrescalerShift[_control[timer] & Prescaler]));
        else
            _scheduler.Cancel(id);
    }

    private void OnOverflowEvent(int timer, long late)
    {
        long at = _scheduler.Now - late;
        _counter[timer] = _reload[timer];
        _start[timer] = at;
        ScheduleOverflow(timer, at);
        Overflowed(timer);
    }

    /// <summary>One overflow: the IRQ, the cascade into the next timer, then the hook.</summary>
    private void Overflowed(int timer)
    {
        if ((_control[timer] & IrqEnable) != 0)
            _interrupts.Request((GbaInterrupt)((int)GbaInterrupt.Timer0 << timer));

        int next = timer + 1;
        if (next < 4 && (_control[next] & Enable) != 0 && IsCountUp(next) && ++_counter[next] > 0xFFFF)
        {
            _counter[next] = _reload[next];
            Overflowed(next);
        }

        Overflow?.Invoke(timer);
    }
}
