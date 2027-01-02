using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>The game pak clock's time source: switching it to a mirrored link's session clock never jumps, and back it catches up with the host.</summary>
public class RtcClockTests
{
    private sealed class FakeTime(DateTimeOffset now, TimeSpan zone) : TimeProvider
    {
        private readonly TimeZoneInfo _zone = TimeZoneInfo.CreateCustomTimeZone("test " + zone, zone, "test", "test");
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => _zone;
    }

    private readonly FakeTime _host = new(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero), TimeSpan.FromHours(-6));
    private readonly FakeTime _session = new(new DateTimeOffset(2025, 11, 1, 3, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(9));

    [Fact]
    public void Switching_The_Source_Keeps_The_Time_The_Game_Set()
    {
        var clock = new RtcClock(_host);
        clock.Set(new DateTime(2030, 12, 31, 23, 59, 50));
        clock.Dirty = false;

        clock.Follow(_session);
        Assert.Same(_session, clock.Time);
        Assert.Same(_host, clock.HostTime);
        Assert.Equal(new DateTime(2030, 12, 31, 23, 59, 50), clock.Now);
        Assert.False(clock.Dirty); // the game set nothing new

        _session.Now += TimeSpan.FromSeconds(15); // only the session clock moves the time now
        _host.Now += TimeSpan.FromHours(3);
        Assert.Equal(new DateTime(2031, 1, 1, 0, 0, 5), clock.Now);

        clock.Follow(null);
        Assert.Same(_host, clock.Time);
        Assert.Equal(new DateTime(2031, 1, 1, 2, 59, 50), clock.Now); // the 3 real hours, not the session's 15 seconds
        _host.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(new DateTime(2031, 1, 1, 2, 59, 51), clock.Now);
        Assert.False(clock.Dirty);
    }

    [Fact]
    public void A_Time_Set_While_Switched_Goes_On_From_There_On_The_Host()
    {
        var clock = new RtcClock(_host);
        clock.Follow(_session);
        _host.Now += TimeSpan.FromMinutes(10);
        clock.Set(new DateTime(2004, 6, 1, 12, 0, 0));
        _host.Now += TimeSpan.FromMinutes(5);
        _session.Now += TimeSpan.FromMinutes(4); // a slow link
        clock.Follow(null);
        Assert.Equal(new DateTime(2004, 6, 1, 12, 5, 0), clock.Now);
    }

    [Fact]
    public void The_Footer_Written_During_A_Slow_Link_Loses_No_Time()
    {
        var clock = new RtcClock(_host);
        clock.Set(new DateTime(2004, 6, 1, 12, 0, 0));
        clock.Follow(_session);
        _host.Now += TimeSpan.FromMinutes(5);
        _session.Now += TimeSpan.FromMinutes(4);
        var footer = new byte[RtcClock.FooterLength];
        clock.WriteFooter(footer);

        var later = new RtcClock(_host);
        later.ReadFooter(footer);
        Assert.Equal(new DateTime(2004, 6, 1, 12, 5, 0), later.Now);
    }

    [Fact]
    public void Following_The_Same_Source_Again_Changes_Nothing()
    {
        var clock = new RtcClock(_host);
        clock.Follow(_session);
        var offset = clock.Offset;
        clock.Follow(_session);
        Assert.Equal(offset, clock.Offset);
        clock.Follow(null);
        Assert.Equal(TimeSpan.Zero, clock.Offset);
    }

    [Fact]
    public void Setting_The_Time_While_Switched_Counts_From_The_Session_Clock()
    {
        var clock = new RtcClock(_host);
        clock.Follow(_session);
        clock.Set(new DateTime(2004, 6, 1, 12, 0, 0));
        Assert.True(clock.Dirty);
        _session.Now += TimeSpan.FromMinutes(2);
        Assert.Equal(new DateTime(2004, 6, 1, 12, 2, 0), clock.Now);
    }

    [Fact]
    public void The_Footer_Written_While_Switched_Keeps_The_Hosts_Time_And_Reads_Back_Without_A_Jump()
    {
        var clock = new RtcClock(_host);
        clock.Follow(_session);
        clock.Set(new DateTime(2004, 6, 1, 12, 0, 0));
        var footer = new byte[RtcClock.FooterLength];
        clock.WriteFooter(footer);
        Assert.Equal(_host.Now.ToUnixTimeSeconds(), BitConverter.ToInt64(footer, 8));

        // A day later, on the host's clock only: the clock went on by that day.
        _host.Now += TimeSpan.FromDays(1);
        var later = new RtcClock(_host);
        later.ReadFooter(footer);
        Assert.Equal(new DateTime(2004, 6, 2, 12, 0, 0), later.Now);

        // Read while following a session clock, it shows the same time.
        var switched = new RtcClock(_host);
        switched.Follow(_session);
        switched.ReadFooter(footer);
        Assert.Equal(new DateTime(2004, 6, 2, 12, 0, 0), switched.Now);
    }
}
