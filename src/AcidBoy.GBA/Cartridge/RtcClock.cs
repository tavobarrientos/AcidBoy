using System.Buffers.Binary;

namespace AcidBoy.GBA;

/// <summary>
/// What the game pak's clock keeps with its battery: the time it counts, as an offset the game set from the host's
/// local time, and the control register. It belongs to the <see cref="GbaCartridge"/>, so it outlives a reset of the
/// console, and travels in the .sav as mGBA's 16-byte RTC footer (<see cref="WriteFooter"/>). The serial transfer
/// itself is the console's (<see cref="Rtc"/>).
/// </summary>
public sealed class RtcClock
{
    /// <summary>
    /// The size of mGBA's footer, <c>struct GBASavedataRTCBuffer { uint8_t time[7]; uint8_t control;
    /// uint64_t lastLatch; }</c> (include/mgba/internal/gba/savedata.h), appended after the chip's data
    /// (<c>GBASavedataRTCWrite</c>/<c>GBASavedataRTCRead</c> in src/gba/savedata.c, at the save size rounded down to
    /// 256 bytes, which is the chip's size for every chip).
    /// </summary>
    public const int FooterLength = 16;

    private TimeSpan _offset;

    /// <summary>While following another clock: the offset from the host's local time, to go back to. Otherwise null.</summary>
    private TimeSpan? _hostOffset;

    private byte _control = Rtc.PowerOnControl;

    public RtcClock(TimeProvider time)
    {
        HostTime = time;
        Time = time;
    }

    /// <summary>The host's clock, which the game pak's clock follows unless it was switched to another one.</summary>
    public TimeProvider HostTime { get; }

    /// <summary>The clock the game pak's clock follows: <see cref="HostTime"/>, or the one given to <see cref="Follow"/>.</summary>
    public TimeProvider Time { get; private set; }

    /// <summary>
    /// Switches the clock to follow <paramref name="time"/> (a mirrored link's session clock), or the host's clock
    /// again with null. Switching to another clock rebases the offset, so <see cref="Now"/> doesn't jump. Back on the
    /// host's clock it catches up with the real time that passed: a session runs on emulated time, which falls behind
    /// when the link is slow or paused. The save isn't made <see cref="Dirty"/>, as the time the game set hasn't
    /// changed. A state saved afterwards holds an offset from the new clock, so a console loading it must follow the
    /// same clock first.
    /// </summary>
    public void Follow(TimeProvider? time)
    {
        time ??= HostTime;
        if (ReferenceEquals(time, Time)) return;
        if (ReferenceEquals(time, HostTime))
        {
            Time = time;
            _offset = _hostOffset!.Value;
            _hostOffset = null;
            return;
        }
        _hostOffset ??= _offset;
        DateTime now = Now;
        Time = time;
        _offset = now - time.GetLocalNow().DateTime;
    }

    /// <summary>The time the clock shows on the host's clock: <see cref="Now"/>, without the time a session lost.</summary>
    private DateTime HostNow => HostTime.GetLocalNow().DateTime + (_hostOffset ?? _offset);

    /// <summary>What the game set: the clock's time minus the local time of <see cref="Time"/>.</summary>
    public TimeSpan Offset
    {
        get => _offset;
        set
        {
            if (value == _offset) return;
            _offset = value;
            if (_hostOffset is not null) _hostOffset = Now - HostTime.GetLocalNow().DateTime; // goes on from here
            Dirty = true;
        }
    }

    /// <summary>The chip's control register (see <see cref="Rtc.Control"/>).</summary>
    public byte Control
    {
        get => _control;
        set
        {
            if (value == _control) return;
            _control = value;
            Dirty = true;
        }
    }

    /// <summary>Set when the offset or the control register changes, so the apps write the .sav.</summary>
    public bool Dirty { get; set; }

    /// <summary>The time the chip counts: the local time of <see cref="Time"/> plus what the game set.</summary>
    public DateTime Now => Time.GetLocalNow().DateTime + _offset;

    /// <summary>Sets the clock to <paramref name="time"/>, from now on counting with <see cref="Time"/>.</summary>
    public void Set(DateTime time) => Offset = time - Time.GetLocalNow().DateTime;

    /// <summary>
    /// Writes mGBA's footer: the date and time registers as the chip would answer them (BCD year, month, day, day of
    /// the week, hour, minute, second; src/gba/cart/gpio.c <c>_rtcUpdateClock</c>), the control register, then the
    /// host's time they were taken at in Unix seconds, little-endian (the host's even while the clock follows another
    /// one, and the time as it would be on it, so the file goes on from real time). The hour is always written 0-23 without the PM flag: mGBA reads the
    /// byte as plain BCD.
    /// </summary>
    public void WriteFooter(Span<byte> footer)
    {
        var host = HostTime.GetLocalNow();
        var now = HostNow;
        footer[0] = Bcd(now.Year % 100);
        footer[1] = Bcd(now.Month);
        footer[2] = Bcd(now.Day);
        footer[3] = Bcd((int)now.DayOfWeek);
        footer[4] = Bcd(now.Hour);
        footer[5] = Bcd(now.Minute);
        footer[6] = Bcd(now.Second);
        footer[7] = _control;
        BinaryPrimitives.WriteInt64LittleEndian(footer[8..], host.ToUnixTimeSeconds());
    }

    /// <summary>
    /// Reads mGBA's footer: the clock goes on from the saved time by as long as the host's clock moved since it was
    /// written, as mGBA does (its offset becomes <c>lastLatch - mktime(time)</c>). A control byte of 1 is left
    /// alone, as mGBA does: older FlashGBX dumps put 0x01 there. A date or time that isn't valid BCD is ignored.
    /// The clock isn't <see cref="Dirty"/> afterwards.
    /// </summary>
    public void ReadFooter(ReadOnlySpan<byte> footer)
    {
        if (footer[7] != 1) _control = footer[7];
        int year = FromBcd(footer[0]), month = FromBcd(footer[1]), day = FromBcd(footer[2]);
        int hour = FromBcd(footer[4] & 0x3F), minute = FromBcd(footer[5]), second = FromBcd(footer[6]);
        if ((footer[4] & 0x80) != 0 && hour is >= 0 and < 12) hour += 12; // a 12-hour value with the PM flag
        if (year >= 0 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(2000 + year, month)
            && hour is >= 0 and <= 23 && minute is >= 0 and <= 59 && second is >= 0 and <= 59)
        {
            var saved = new DateTime(2000 + year, month, day, hour, minute, second);
            long latched = BinaryPrimitives.ReadInt64LittleEndian(footer[8..]);
            long elapsed = HostTime.GetLocalNow().ToUnixTimeSeconds() - latched;
            // A timestamp a century away is garbage: the clock then starts from the saved time.
            const long Century = 100L * 366 * 24 * 3600;
            if (elapsed is > Century or < -Century) elapsed = 0;
            var now = saved.AddSeconds(elapsed);
            _offset = now - Time.GetLocalNow().DateTime;
            if (_hostOffset is not null) _hostOffset = now - HostTime.GetLocalNow().DateTime;
        }
        Dirty = false;
    }

    internal static byte Bcd(int value) => (byte)(value / 10 << 4 | value % 10);

    /// <summary>The value of a BCD byte, or -1 when a digit isn't 0-9.</summary>
    internal static int FromBcd(int value)
    {
        int high = value >> 4, low = value & 0xF;
        return high > 9 || low > 9 ? -1 : high * 10 + low;
    }
}
