using AcidBoy.Client;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.Desktop;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.Tests.GBA;

namespace AcidBoy.Tests.Client;

/// <summary>The MBC3 clock runs on emulated time; both apps make it catch up after a state load and after the device slept.</summary>
public sealed class ClockCatchUpTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-clock-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 2, 0, 42, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private EmulatorSession ClockSession(string name = "game") =>
        new(TestRoms.Create(0x10, 4, ramSizeCode: 3, program: [0x18, 0xFE]), Path.Combine(_folder, name + ".sav"), new EmulatorOptions());

    private static RealTimeClock Clock(EmulatorSession session) => ((Mbc3Cartridge)((GameBoy)session.Emulator).Cartridge).Clock!;

    private static (int Days, int Hours, int Minutes, int Seconds) Read(EmulatorSession session)
    {
        var clock = Clock(session);
        return (clock.Days, clock.Hours, clock.Minutes, clock.Seconds);
    }

    private DesktopStates States(EmulatorSession session)
    {
        var states = new DesktopStates(new Settings { StatesFolder = Path.Combine(_folder, "states") }, _time);
        states.Open(session);
        return states;
    }

    /// <summary>The same header over a state cut short, which the core refuses.</summary>
    private static void Damage(SaveStateStore store, int slot)
    {
        var (header, state) = store.Read(slot);
        store.Write(slot, header, state[..(state.Length / 2)]);
    }

    [Fact]
    public void A_State_Loaded_On_The_Desktop_Catches_Up()
    {
        var session = ClockSession();
        var states = States(session);
        Clock(session).AdvanceSeconds(3600);
        Assert.True(states.Save(1, linked: false).Saved);

        _time.Now += new TimeSpan(1, 2, 3, 4);
        Assert.True(states.Load(1, linked: false, reset: () => Assert.Fail("no reset")).Applied);
        Assert.Equal((1, 3, 3, 4), Read(session));
    }

    [Fact]
    public void A_State_From_The_Future_Moves_Nothing()
    {
        var session = ClockSession();
        var states = States(session);
        Clock(session).AdvanceSeconds(3600);
        states.Save(1, linked: false);

        _time.Now -= TimeSpan.FromHours(5); // the computer's time was set back
        states.Load(1, linked: false, reset: () => Assert.Fail("no reset"));
        Assert.Equal((0, 1, 0, 0), Read(session));
    }

    [Fact]
    public void A_Refused_State_Moves_Nothing()
    {
        var session = ClockSession();
        var states = States(session);
        Clock(session).AdvanceSeconds(3600);
        states.Save(1, linked: false);
        Damage(states.Store!, 1);

        _time.Now += TimeSpan.FromDays(1);
        Assert.NotEqual("Loaded state 1", states.Load(1, linked: false, reset: () => Assert.Fail("put back, not reset")).Message);
        Assert.Equal((0, 1, 0, 0), Read(session));
    }

    [Fact]
    public void A_Clock_The_Game_Stopped_Stays_Stopped()
    {
        var session = ClockSession();
        Clock(session).Write(4, 0x40);
        Assert.True(States(session).CatchUpAfterSleep(TimeSpan.FromHours(1), linked: false));
        Assert.Equal((0, 0, 0, 0), Read(session));
    }

    [Fact]
    public void Sleep_Moves_The_Desktop_Clock_Only_When_Not_Linked()
    {
        var session = ClockSession();
        var states = States(session);
        Assert.False(states.CatchUpAfterSleep(TimeSpan.FromMinutes(7), linked: true));
        Assert.Equal((0, 0, 0, 0), Read(session));

        Assert.True(states.CatchUpAfterSleep(TimeSpan.FromMinutes(7), linked: false));
        Assert.Equal((0, 0, 7, 0), Read(session));
    }

    [Fact]
    public void Games_Without_This_Clock_Are_Left_Alone()
    {
        // A GBA clock follows the host's time by itself.
        var gba = new EmulatorSession(GbaTestRoms.Create([0xEAFFFFFE]), Path.Combine(_folder, "gba.sav"), new EmulatorOptions());
        Assert.False(States(gba).CatchUpAfterSleep(TimeSpan.FromMinutes(7), linked: false));

        var plain = new EmulatorSession(TestRoms.Create(0x00, 2), Path.Combine(_folder, "plain.sav"), new EmulatorOptions());
        States(plain).CatchUpAfterSleep(TimeSpan.FromMinutes(7), linked: false); // no clock: nothing to move, no error
    }

    [Fact]
    public void Only_A_Loop_That_Stood_Still_Counts_As_Sleep()
    {
        var watch = new SleepWatch(_time);
        Assert.Equal(TimeSpan.Zero, watch.Observe());
        for (int i = 0; i < 1000; i++) // a long pause: the loop keeps turning
        {
            _time.Now += TimeSpan.FromSeconds(1);
            Assert.Equal(TimeSpan.Zero, watch.Observe());
        }
        _time.Now += TimeSpan.FromMinutes(7);
        Assert.Equal(TimeSpan.FromMinutes(7), watch.Observe());
        Assert.Equal(TimeSpan.Zero, watch.Observe()); // counted once
        _time.Now -= TimeSpan.FromHours(1);
        Assert.Equal(TimeSpan.Zero, watch.Observe());
    }

    [Fact]
    public async Task A_State_Loaded_On_The_Phone_Catches_Up()
    {
        var session = ClockSession();
        using var host = new EmulatorHost(session) { SoundEnabled = false, Time = _time };
        var store = SaveStateStore.For(Path.Combine(_folder, "states"), session);
        host.Inspect(_ => { Clock(session).AdvanceSeconds(3600); return 0; });
        await host.SaveStateAsync(store, 1);

        _time.Now += new TimeSpan(1, 2, 3, 4);
        await host.LoadStateAsync(store, 1);
        Assert.Equal((1, 3, 3, 4), host.Inspect(_ => Read(session)));

        Damage(store, 1);
        _time.Now += TimeSpan.FromDays(1);
        await Assert.ThrowsAsync<StateException>(() => host.LoadStateAsync(store, 1));
        Assert.Equal((1, 3, 3, 4), host.Inspect(_ => Read(session)));
    }

    [Fact]
    public void Time_Away_From_The_Phone_App_Counts_Once()
    {
        var session = ClockSession();
        using var host = new EmulatorHost(session) { SoundEnabled = false, Time = _time };
        _time.Now += TimeSpan.FromHours(1);
        host.Return(); // never left: a pause alone moves nothing
        Assert.Equal((0, 0, 0, 0), host.Inspect(_ => Read(session)));

        host.Leave();
        _time.Now += TimeSpan.FromMinutes(7);
        host.Return();
        host.Return();
        Assert.Equal((0, 0, 7, 0), host.Inspect(_ => Read(session)));
    }

    [Fact]
    public void Time_Away_While_Linked_Moves_Nothing()
    {
        var session = ClockSession();
        using var host = new EmulatorHost(session) { SoundEnabled = false, Time = _time };
        host.AttachPartner(ClockSession("partner"));
        host.Leave();
        _time.Now += TimeSpan.FromMinutes(7);
        host.Return();
        host.DetachLink();
        host.Return();
        Assert.Equal((0, 0, 0, 0), host.Inspect(_ => Read(session)));
    }
}
