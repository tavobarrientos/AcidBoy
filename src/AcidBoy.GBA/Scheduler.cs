using System.Runtime.CompilerServices;
using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>The scheduled events. One slot each, so scheduling never allocates.</summary>
public enum EventId
{
    LcdHBlank,
    LcdLineEnd,
    Timer0,
    Timer1,
    Timer2,
    Timer3,
    Dma,
    Irq,
    /// <summary>The audio mixer takes its next sample (phase 5).</summary>
    AudioSample,
    /// <summary>The PSG's 512 Hz frame sequencer steps (phase 5).</summary>
    PsgFrame,
    /// <summary>A serial transfer ends (phase 9).</summary>
    Serial,
    /// <summary>
    /// <see cref="GameBoyAdvance.RunCycles"/>'s limit: last, so the events due at the same cycle run first. Being an
    /// event, it stops a halted CPU and the idle-loop skip too.
    /// </summary>
    RunLimit,
    Count,
}

/// <summary>
/// The system clock (16.78 MHz cycles) and its events. The bus advances it by each access's cycles; components
/// schedule their next event instead of being ticked. CONTRACT (phase 3, T0).
/// </summary>
public sealed class Scheduler
{
    private readonly long[] _at = new long[(int)EventId.Count];
    private readonly Action<long>?[] _handlers = new Action<long>?[(int)EventId.Count];
    private long _next = long.MaxValue;
    private long _now;

    public Scheduler() => Array.Fill(_at, long.MaxValue);

    /// <summary>Cycles since power-on.</summary>
    public long Now => _now;

    /// <summary>How many events have run (the CPU's idle-loop skip checks that none ran during an iteration).</summary>
    internal long EventsRun { get; private set; }

    /// <summary>
    /// Lets <paramref name="cycles"/> pass when the caller knows no event falls due in them (the CPU skipping
    /// iterations of an idle loop): the clock moves and nothing else happens.
    /// </summary>
    internal void SkipIdle(long cycles)
    {
        if (cycles <= 0 || _now + cycles >= _next) throw new InvalidOperationException("An idle skip would cross an event.");
        _now += cycles;
    }

    /// <summary>The cycle of the next event, or <see cref="long.MaxValue"/>.</summary>
    public long NextEvent => _next;

    /// <summary>
    /// Registers the handler of <paramref name="id"/>. It receives how many cycles late it runs, so periodic
    /// events can reschedule exactly (<c>Schedule(id, Now - late + period)</c>).
    /// </summary>
    public void Register(EventId id, Action<long> handler) => _handlers[(int)id] = handler;

    /// <summary>Schedules (or moves) <paramref name="id"/> to the absolute cycle <paramref name="at"/>.</summary>
    public void Schedule(EventId id, long at)
    {
        long old = _at[(int)id];
        _at[(int)id] = at;
        if (at < _next) _next = at;
        else if (old == _next) UpdateNext(); // only the slot holding the next event can move it later
    }

    /// <summary>Schedules <paramref name="id"/> <paramref name="cycles"/> from now.</summary>
    public void ScheduleIn(EventId id, long cycles) => Schedule(id, _now + cycles);

    public void Cancel(EventId id)
    {
        long old = _at[(int)id];
        _at[(int)id] = long.MaxValue;
        if (old == _next) UpdateNext();
    }

    public bool IsScheduled(EventId id) => _at[(int)id] != long.MaxValue;

    /// <summary>Lets <paramref name="cycles"/> pass, running every event that falls due, in time order.</summary>
    /// <remarks>Runs on every memory access: kept small enough to inline, with the events out of line.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Advance(int cycles)
    {
        long now = _now + cycles;
        _now = now;
        if (now >= _next) RunDue();
    }

    /// <summary>Jumps to the next event and runs it (a halted CPU); does nothing when none is scheduled.</summary>
    public void SkipToNextEvent()
    {
        if (_next == long.MaxValue) return;
        if (_next > _now) _now = _next;
        RunDue();
    }

    private void RunDue()
    {
        while (_now >= _next) RunNext();
    }

    private void RunNext()
    {
        // The due event is the lowest-numbered slot at _next: ties run in EventId order.
        long due = _next;
        int id = 0;
        while (_at[id] != due) id++;
        long late = _now - due;
        EventsRun++;
        _at[id] = long.MaxValue;
        UpdateNext();
        _handlers[id]?.Invoke(late);
    }

    /// <summary>The clock and every slot's due cycle; the handlers are wired by the constructors, not saved.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("SCHD", 2);
        writer.Write(_now);
        writer.Write(EventsRun);
        writer.Write(_at);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        // Version 1 had the events up to PsgFrame; version 2 added Serial and RunLimit after them. A slot the state
        // doesn't have is unscheduled.
        reader.OpenChunk("SCHD", 2);
        _now = reader.ReadInt64();
        EventsRun = reader.ReadInt64();
        long[] at = reader.ReadArray<long>();
        if (at.Length > _at.Length)
            throw new StateException("The state has more scheduled events than this console; it may be damaged.");
        Array.Fill(_at, long.MaxValue);
        at.CopyTo(_at, 0);
        reader.EndChunk();
        UpdateNext();
    }

    private void UpdateNext()
    {
        long next = long.MaxValue;
        foreach (long at in _at)
            if (at < next) next = at;
        _next = next;
    }
}
