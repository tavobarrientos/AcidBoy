namespace AcidBoy.Core;

/// <summary>
/// A clock that follows a console's emulated time instead of the host's, for a link that runs both players' consoles
/// on each device (a mirrored link). It starts at the owner's local time when the console's state was taken and moves
/// with the console's cycles, so a console and its copy on the other device read the same date and time. Its local
/// time zone is a fixed offset, the owner's at the start, so it never depends on the device it runs on.
/// </summary>
public sealed class SessionClock : TimeProvider
{
    private readonly Func<long> _cycles;
    private readonly TimeZoneInfo _zone;

    /// <param name="start">The owner's local time (with its UTC offset) when the state was taken.</param>
    /// <param name="startCycles">The console's cycle count at that moment.</param>
    /// <param name="cycles">Reads the console's cycle count now (for example <see cref="ILinkPort.Cycles"/>).</param>
    /// <param name="cyclesPerSecond">The console's cycles per emulated second.</param>
    public SessionClock(DateTimeOffset start, long startCycles, Func<long> cycles, long cyclesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(cycles);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cyclesPerSecond);
        Start = start;
        StartCycles = startCycles;
        CyclesPerSecond = cyclesPerSecond;
        _cycles = cycles;
        string id = "AcidBoy session " + start.Offset;
        _zone = TimeZoneInfo.CreateCustomTimeZone(id, start.Offset, id, id);
    }

    /// <summary>The owner's local time when the clock started.</summary>
    public DateTimeOffset Start { get; }

    /// <summary>The console's cycle count when the clock started.</summary>
    public long StartCycles { get; }

    /// <summary>The console's cycles per emulated second.</summary>
    public long CyclesPerSecond { get; }

    /// <summary>A fixed offset: the owner's at the start, with no daylight saving changes.</summary>
    public override TimeZoneInfo LocalTimeZone => _zone;

    /// <summary>The start plus the emulated time since, in whole ticks (integer arithmetic, so every device agrees).</summary>
    public override DateTimeOffset GetUtcNow()
    {
        long elapsed = _cycles() - StartCycles;
        long ticks = (long)(Int128.Max(0, elapsed) * TimeSpan.TicksPerSecond / CyclesPerSecond);
        return Start.ToUniversalTime().AddTicks(ticks);
    }
}
