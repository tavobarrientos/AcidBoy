using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

public class SessionClockTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 19, 30, 15, TimeSpan.FromHours(-6));

    [Fact]
    public void It_Starts_At_The_Owners_Local_Time()
    {
        var clock = new SessionClock(Start, 5000, () => 5000, 16777216);
        Assert.Equal(Start, clock.GetLocalNow());
        Assert.Equal(Start.UtcDateTime, clock.GetUtcNow().UtcDateTime);
        Assert.Equal(TimeSpan.FromHours(-6), clock.LocalTimeZone.BaseUtcOffset);
    }

    [Fact]
    public void It_Moves_With_The_Consoles_Cycles()
    {
        long cycles = 1000;
        var clock = new SessionClock(Start, 1000, () => cycles, 16777216);
        cycles += 16777216 * 90L + 16777216 / 2; // 90.5 emulated seconds
        Assert.Equal(Start.AddSeconds(90.5), clock.GetLocalNow());
    }

    [Fact]
    public void Two_Clocks_From_The_Same_Start_Agree_Whatever_The_Hosts_Zone()
    {
        long cycles = 0;
        var a = new SessionClock(Start, 0, () => cycles, 4194304);
        var b = new SessionClock(Start, 0, () => cycles, 4194304);
        for (int i = 0; i < 50; i++)
        {
            cycles += 70224 * 37 + i;
            Assert.Equal(a.GetLocalNow(), b.GetLocalNow());
            Assert.Equal(Start.Offset, a.GetLocalNow().Offset);
        }
    }

    [Fact]
    public void Hours_Of_Cycles_Do_Not_Overflow_And_Earlier_Cycles_Read_As_The_Start()
    {
        long cycles = 0;
        var clock = new SessionClock(Start, 0, () => cycles, 16777216);
        cycles = 16777216L * 3600 * 1000; // 1000 hours
        Assert.Equal(Start.AddHours(1000), clock.GetLocalNow());
        cycles = -5;
        Assert.Equal(Start, clock.GetLocalNow());
    }
}
