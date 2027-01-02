using System.Text;
using AcidBoy.Core;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// <see cref="GameBoyAdvance"/> as an <see cref="ISessionClock"/>: the game pak's clock follows a mirrored link's
/// session clock, so a console and its copy on another device (another host time and time zone) read the same time.
/// </summary>
public class SessionClockTests
{
    private sealed class FakeTime(DateTimeOffset now, TimeSpan zone) : TimeProvider
    {
        private readonly TimeZoneInfo _zone = TimeZoneInfo.CreateCustomTimeZone("test " + zone, zone, "test", "test");
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => _zone;
    }

    // Two devices: their clocks are hours apart and in different zones.
    private readonly FakeTime _ownerHost = new(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero), TimeSpan.FromHours(-6));
    private readonly FakeTime _otherHost = new(new DateTimeOffset(2026, 3, 6, 2, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(9));

    /// <summary>A game with the clock (its "SIIRTC_V" ID) that idles in <c>b .</c>.</summary>
    private static byte[] ClockRom()
    {
        var rom = GbaTestRoms.Create([0xE1A00000, GbaTestRoms.ArmBranchToSelf], title: "CLOCK", size: 0x1000);
        Encoding.ASCII.GetBytes("SIIRTC_V001").CopyTo(rom.AsSpan(0x800));
        return rom;
    }

    private static GameBoyAdvance Console(byte[] rom, TimeProvider host) =>
        new(GbaCartridge.Load(rom, host), new EmulatorOptions());

    private static SessionClock Clock(GameBoyAdvance gba, DateTimeOffset start, long startCycles) =>
        new(start, startCycles, () => gba.Cycles, GameBoyAdvance.ClockRate);

    private static byte[] Save(GameBoyAdvance gba)
    {
        var writer = new StateWriter();
        gba.SaveState(writer);
        return writer.ToArray();
    }

    private static void Frames(GameBoyAdvance gba, int count)
    {
        for (int i = 0; i < count; i++) gba.RunFrame();
    }

    [Fact]
    public void A_Console_Without_A_Clock_Ignores_The_Session_Clock()
    {
        var gba = Console(GbaTestRoms.Create(), _ownerHost);
        Assert.Null(gba.Cartridge.Clock);
        gba.UseSessionClock(Clock(gba, _ownerHost.GetLocalNow(), gba.Cycles));
        gba.UseSessionClock(null);
    }

    [Fact]
    public void The_Clock_Follows_Emulated_Time_And_Then_Catches_Up_With_The_Host()
    {
        var gba = Console(ClockRom(), _ownerHost);
        Frames(gba, 10);
        gba.Cartridge.Clock!.Set(new DateTime(2004, 6, 1, 12, 0, 0));
        gba.Cartridge.SaveDirty = false;

        gba.UseSessionClock(Clock(gba, _ownerHost.GetLocalNow(), gba.Cycles));
        Assert.Equal(new DateTime(2004, 6, 1, 12, 0, 0), gba.Rtc!.Now);
        Assert.False(gba.Cartridge.SaveDirty);

        _ownerHost.Now += TimeSpan.FromHours(1); // the host's time no longer counts
        long before = gba.Cycles;
        Frames(gba, 120);
        var elapsed = TimeSpan.FromTicks((gba.Cycles - before) * TimeSpan.TicksPerSecond / GameBoyAdvance.ClockRate);
        Assert.Equal(new DateTime(2004, 6, 1, 12, 0, 0) + elapsed, gba.Rtc.Now);

        gba.UseSessionClock(null);
        Assert.Equal(new DateTime(2004, 6, 1, 13, 0, 0), gba.Rtc.Now); // the hour that really passed
        _ownerHost.Now += TimeSpan.FromSeconds(3);
        Assert.Equal(new DateTime(2004, 6, 1, 13, 0, 3), gba.Rtc.Now);
        Assert.False(gba.Cartridge.SaveDirty);
    }

    [Fact]
    public void Sleep_And_An_Old_State_Leave_The_Clock_At_The_Hosts_Time()
    {
        var gba = Console(ClockRom(), _ownerHost);
        gba.Cartridge.Clock!.Set(new DateTime(2004, 6, 1, 12, 0, 0));
        Frames(gba, 10);
        byte[] state = Save(gba);

        _ownerHost.Now += TimeSpan.FromMinutes(7); // the device slept: no frame ran
        Assert.Equal(new DateTime(2004, 6, 1, 12, 7, 0), gba.Rtc!.Now);

        _ownerHost.Now += TimeSpan.FromDays(1);
        var resumed = Console(ClockRom(), _ownerHost);
        resumed.LoadState(new StateReader(state));
        Assert.Equal(new DateTime(2004, 6, 2, 12, 7, 0), resumed.Rtc!.Now);
    }

    [Fact]
    public void A_Copy_On_Another_Device_Reads_The_Same_Time_And_Stays_Identical()
    {
        var rom = ClockRom();
        var owner = Console(rom, _ownerHost);
        Frames(owner, 30);
        owner.Cartridge.Clock!.Set(new DateTime(2030, 12, 31, 23, 59, 59));

        // The owner switches first, then saves; the copy switches to the same session clock first, then loads.
        var start = _ownerHost.GetLocalNow();
        long startCycles = owner.Cycles;
        owner.UseSessionClock(Clock(owner, start, startCycles));
        byte[] state = Save(owner);

        var copy = Console(rom, _otherHost);
        copy.UseSessionClock(Clock(copy, start, startCycles));
        copy.LoadState(new StateReader(state));

        Assert.Equal(StateHash.Of(owner), StateHash.Of(copy));
        Assert.Equal(owner.Rtc!.Now, copy.Rtc!.Now);
        for (int i = 0; i < 12; i++)
        {
            Frames(owner, 10);
            Frames(copy, 10);
            _otherHost.Now += TimeSpan.FromMilliseconds(170); // the hosts' clocks run on regardless
            Assert.Equal(owner.Rtc.Now, copy.Rtc.Now);
            Assert.Equal(StateHash.Of(owner), StateHash.Of(copy));
        }
        Assert.True(owner.Rtc.Now > new DateTime(2031, 1, 1)); // past midnight on emulated time
    }

    [Fact]
    public void Switching_After_Loading_Would_Bring_The_Copys_Host_Time_In()
    {
        var rom = ClockRom();
        var owner = Console(rom, _ownerHost);
        Frames(owner, 5);
        var start = _ownerHost.GetLocalNow();
        owner.UseSessionClock(Clock(owner, start, owner.Cycles));
        byte[] state = Save(owner);

        var copy = Console(rom, _otherHost);
        copy.LoadState(new StateReader(state)); // the wrong order: the offset is taken from the copy's host
        copy.UseSessionClock(Clock(copy, start, owner.Cycles));

        Assert.NotEqual(owner.Rtc!.Now, copy.Rtc!.Now);
        Assert.NotEqual(StateHash.Of(owner), StateHash.Of(copy));
    }
}
