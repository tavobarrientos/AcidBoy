namespace AcidBoy.Client;

/// <summary>
/// Notices that the device slept: an app's loop, which otherwise turns many times a second (also in menus and while
/// the game is paused), stood still for a while. It compares wall-clock times, since whether a system's monotonic
/// clock counts sleep differs between systems.
/// </summary>
public sealed class SleepWatch(TimeProvider? time = null)
{
    /// <summary>Shorter stops aren't sleep: a slow disk, a window being dragged.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private DateTimeOffset? _last;

    /// <summary>Call once per loop: how long the loop stood still since the last call, or zero when it was running.</summary>
    public TimeSpan Observe()
    {
        DateTimeOffset now = _time.GetUtcNow();
        TimeSpan gap = now - (_last ?? now);
        _last = now;
        return gap >= Shortest ? gap : TimeSpan.Zero;
    }
}
