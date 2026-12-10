using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.Desktop;
using AcidBoy.Tests.Client;
using Raylib_cs;

namespace AcidBoy.Tests.Desktop;

public sealed class SaveStateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "acidboy-desktop-states-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly DateTimeOffset Noon = new(2026, 12, 10, 12, 31, 0, TimeSpan.Zero);

    private Settings NewSettings() => new() { StatesFolder = Path.Combine(_dir, "states") };

    private EmulatorSession FakeSession() =>
        new(FakeEmulatorCore.Rom(), Path.Combine(_dir, "fake.sav"), new EmulatorOptions(), new EmulatorFactory(new FakeEmulatorCore()));

    private static FakeEmulatorCore.Emulator Fake(EmulatorSession session) => (FakeEmulatorCore.Emulator)session.Emulator;

    private static void Run(EmulatorSession session, int frames)
    {
        for (int i = 0; i < frames; i++) session.Emulator.RunFrame();
    }

    [Fact]
    public void A_Saved_Slot_Loads_Back_And_Says_So()
    {
        var states = new DesktopStates(NewSettings(), new FixedTime(Noon));
        var session = FakeSession();
        states.Open(session);
        Run(session, 4);

        Assert.Equal((true, "Saved state 3"), states.Save(3, linked: false));
        Run(session, 6);
        Assert.Equal((true, "Loaded state 3"), states.Load(3, linked: false, reset: () => Assert.Fail("no reset")));
        Assert.Equal(4, Fake(session).Frames);
        Assert.Equal(Path.Combine(_dir, "states", Convert.ToHexStringLower(session.RomSha1)), states.Store!.Folder);
    }

    [Fact]
    public void An_Empty_Slot_Leaves_The_Game_Alone()
    {
        var states = new DesktopStates(NewSettings());
        var session = FakeSession();
        states.Open(session);
        Run(session, 2);

        var (applied, message) = states.Load(5, linked: false, reset: () => { });
        Assert.False(applied);
        Assert.Equal("State slot 5 is empty.", message);
        Assert.Equal(2, Fake(session).Frames);
    }

    [Fact]
    public void States_Are_Off_While_Linked_And_Without_A_Game()
    {
        var states = new DesktopStates(NewSettings());
        Assert.NotNull(states.Blocked(linked: false));
        states.Open(FakeSession());

        Assert.Null(states.Blocked(linked: false));
        Assert.Equal((false, DesktopStates.LinkedMessage), states.Save(1, linked: true));
        Assert.Equal((false, DesktopStates.LinkedMessage), states.Load(1, linked: true, reset: () => { }));
        Assert.False(states.Store!.Exists(1));
    }

    [Fact]
    public void The_Auto_State_Is_Written_On_Close_And_Offered_On_Open_Only_With_Auto_Resume()
    {
        var settings = NewSettings();
        var states = new DesktopStates(settings);
        var session = FakeSession();
        states.Open(session);
        Assert.Null(states.ResumeOffer(linked: false));

        Run(session, 7);
        states.WriteAuto(linked: true); // linked: nothing
        Assert.Null(states.ResumeOffer(linked: false));
        states.WriteAuto(linked: false);

        var reopened = FakeSession();
        states.Open(reopened);
        Assert.NotNull(states.ResumeOffer(linked: false));
        Assert.Equal((true, "Loaded the auto state"), states.Load(SaveStateStore.AutoSlot, linked: false, reset: () => { }));
        Assert.Equal(7, Fake(reopened).Frames);

        settings.AutoResume = false;
        Assert.Null(states.ResumeOffer(linked: false));
        Run(reopened, 1);
        states.WriteAuto(linked: false); // Auto resume off: the file stays as it was
        states.Load(SaveStateStore.AutoSlot, linked: false, reset: () => { });
        Assert.Equal(7, Fake(reopened).Frames);
    }

    [Fact]
    public void Slots_Cycle_From_1_To_9_And_Describe_Their_State()
    {
        var settings = NewSettings();
        var time = new FixedTime(Noon);
        var states = new DesktopStates(settings, time);
        states.Open(FakeSession());
        states.Save(9, linked: false);

        settings.StateSlot = 1;
        Assert.Equal("State slot 9 (" + states.Describe(Noon) + ")", states.ChangeSlot(-1));
        Assert.Equal(9, settings.StateSlot);
        Assert.Equal("State slot 1 (empty)", states.ChangeSlot(+1));
        Assert.Equal(1, settings.StateSlot);
    }

    [Fact]
    public void Dates_Are_Short_For_Today_And_Longer_For_Older_States()
    {
        var states = new DesktopStates(NewSettings(), new FixedTime(Noon));
        string today = states.Describe(Noon.AddMinutes(-5));
        Assert.Equal(5, today.Length); // HH:mm
        Assert.Contains("Nov", states.Describe(Noon.AddDays(-30)));
        Assert.StartsWith("2024-", states.Describe(Noon.AddYears(-2)));
    }

    [Fact]
    public void The_Battery_Save_Is_Backed_Up_Before_The_First_Load()
    {
        var states = new DesktopStates(NewSettings());
        var session = FakeSession();
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(session.SavePath, [1, 2, 3]);
        states.Open(session);
        states.Save(1, linked: false);

        states.Load(1, linked: false, reset: () => { });
        Assert.Equal([1, 2, 3], File.ReadAllBytes(session.SavePath + ".bak"));
    }

    [Fact]
    public void A_State_File_Loads_From_Anywhere()
    {
        var states = new DesktopStates(NewSettings());
        var session = FakeSession();
        states.Open(session);
        Run(session, 3);
        var (header, state) = SaveStateFile.Capture(session.Emulator, session.RomSha1, Noon);
        string file = Path.Combine(_dir, "elsewhere", "test.state");
        SaveStateStore.WriteFile(file, header, state);
        Run(session, 3);

        Assert.Equal((true, "Loaded state test.state"), states.LoadFile(file, linked: false, reset: () => { }));
        Assert.Equal(3, Fake(session).Frames);
        Assert.False(states.LoadFile(Path.Combine(_dir, "missing.state"), linked: false, reset: () => { }).Applied);
    }

    [Fact]
    public void Settings_Keep_And_Normalize_The_State_Options()
    {
        string path = Path.Combine(_dir, "settings.json");
        new Settings { StateSlot = 42, AutoResume = false, StatesFolder = "  " }.Save(path);
        var loaded = Settings.Load(path);
        Assert.Equal(9, loaded.StateSlot);
        Assert.False(loaded.AutoResume);
        Assert.Equal("", loaded.StatesFolder);
        Assert.Equal(Path.Combine(_dir, "states"), loaded.StatesRoot(path));

        loaded.RestoreDefaults();
        Assert.Equal(1, loaded.StateSlot);
        Assert.True(loaded.AutoResume);
    }

    [Fact]
    public void The_State_Hotkeys_Default_To_F5_To_F8_And_Are_Not_Game_Buttons()
    {
        var settings = new Settings();
        Assert.Equal([KeyboardKey.F5], settings.KeysFor(InputAction.SaveState));
        Assert.Equal([KeyboardKey.F8], settings.KeysFor(InputAction.LoadState));
        Assert.Equal([KeyboardKey.F6], settings.KeysFor(InputAction.PreviousStateSlot));
        Assert.Equal([KeyboardKey.F7], settings.KeysFor(InputAction.NextStateSlot));
        Assert.Empty(settings.PadInputsFor(InputAction.SaveState));
        Assert.False(InputAction.SaveState.IsGameButton());
        Assert.False(InputAction.NextStateSlot.IsGameButton());
    }

    [Fact]
    public void State_Options_Parse_And_Check_Their_Combinations()
    {
        var options = Options.Parse(["game.gba", "--headless", "--load-state", "a.state", "--save-state", "b.state"]);
        Assert.Equal("a.state", options.LoadStatePath);
        Assert.Equal("b.state", options.SaveStatePath);
        Assert.False(options.Resume);

        Assert.True(Options.Parse(["game.gba", "--resume"]).Resume);
        Assert.Equal("a.state", Options.Parse(["game.gba", "--load-state", "a.state"]).LoadStatePath); // windowed too
        Assert.Throws<ArgumentException>(() => Options.Parse(["game.gba", "--save-state", "b.state"]));
        Assert.Throws<ArgumentException>(() => Options.Parse(["game.gba", "--resume", "--load-state", "a.state"]));
        Assert.Throws<ArgumentException>(() => Options.Parse(["game.gba", "--load-state"]));
        Assert.Contains("--save-state", Options.Usage);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
