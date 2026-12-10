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

    public Scheduler() => Array.Fill(_at, long.MaxValue);

    /// <summary>Cycles since power-on.</summary>
    public long Now { get; private set; }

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
        _at[(int)id] = at;
        if (at < _next) _next = at;
        else UpdateNext();
    }

    /// <summary>Schedules <paramref name="id"/> <paramref name="cycles"/> from now.</summary>
    public void ScheduleIn(EventId id, long cycles) => Schedule(id, Now + cycles);

    public void Cancel(EventId id)
    {
        _at[(int)id] = long.MaxValue;
        UpdateNext();
    }

    public bool IsScheduled(EventId id) => _at[(int)id] != long.MaxValue;

    /// <summary>Lets <paramref name="cycles"/> pass, running every event that falls due, in time order.</summary>
    public void Advance(int cycles)
    {
        Now += cycles;
        while (Now >= _next) RunNext();
    }

    /// <summary>Jumps to the next event and runs it (a halted CPU); does nothing when none is scheduled.</summary>
    public void SkipToNextEvent()
    {
        if (_next == long.MaxValue) return;
        if (_next > Now) Now = _next;
        while (Now >= _next) RunNext();
    }

    private void RunNext()
    {
        int id = 0;
        for (int i = 1; i < _at.Length; i++)
            if (_at[i] < _at[id]) id = i;
        long late = Now - _at[id];
        _at[id] = long.MaxValue;
        UpdateNext();
        _handlers[id]?.Invoke(late);
    }

    private void UpdateNext()
    {
        long next = long.MaxValue;
        foreach (long at in _at)
            if (at < next) next = at;
        _next = next;
    }
}
