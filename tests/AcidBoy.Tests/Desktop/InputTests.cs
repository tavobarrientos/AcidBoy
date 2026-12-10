using AcidBoy.Core;
using AcidBoy.Desktop;
using AcidBoy.Desktop.Input;
using AcidBoy.Desktop.Ui;

namespace AcidBoy.Tests.Desktop;

internal sealed class FakePad(string name, GamepadKind kind = GamepadKind.Xbox, string? identity = null) : IGamepad
{
    private static uint _nextId;
    public readonly HashSet<PadInput> Held = [];
    public readonly List<(float Low, float High, int Ms)> Rumbles = [];

    public uint Id { get; } = ++_nextId;
    public string Name => name;
    public GamepadKind Kind => kind;
    public string Identity => identity ?? name;
    public bool CanRumble => true;
    public int Player { get; private set; } = -1;

    public bool IsDown(PadInput input, float threshold) => Held.Contains(input);
    public string Describe(PadInput input) => PadInputs.Describe(input, kind);
    public void Rumble(float low, float high, int durationMs) => Rumbles.Add((low, high, durationMs));
    public void SetPlayer(int player) => Player = player;
}

internal sealed class FakeBackend : IInputBackend
{
    public readonly List<IGamepad> Pads = [];
    public string Name => "fake";
    public IReadOnlyList<IGamepad> Gamepads => Pads;
    public void Update() { }
    public void LoadMappings(string path) { }
    public void Dispose() { }
}

public class InputManagerTests
{
    private static (InputManager, FakeBackend, Settings) Create()
    {
        var settings = new Settings { KeyBindings = [] }; // keyboard is not under test
        var backend = new FakeBackend();
        return (new InputManager(settings, backend), backend, settings);
    }

    [Fact]
    public void Controllers_Get_The_First_Free_Player_And_Show_It()
    {
        var (input, backend, _) = Create();
        var first = new FakePad("one");
        var second = new FakePad("two");
        backend.Pads.AddRange([first, second]);
        var messages = new List<string>();
        input.Message += messages.Add;

        input.Update();

        Assert.Equal([0, 1], input.Pads.Select(p => p.Player));
        Assert.Equal(0, first.Player);
        Assert.Equal(1, second.Player);
        Assert.Contains("two connected: player 2", messages);
    }

    [Fact]
    public void Remembered_Player_Is_Restored_And_Assign_Swaps()
    {
        var (input, backend, settings) = Create();
        settings.ControllerPlayers["dualsense"] = 2;
        var xbox = new FakePad("xbox");
        var ps = new FakePad("ps", GamepadKind.PlayStation, "dualsense");
        backend.Pads.AddRange([xbox, ps]);
        input.Update();

        Assert.Equal(2, input.Pads[1].Player);

        input.Assign(input.Pads[1], 0); // take player 1 from the Xbox pad
        Assert.Equal(0, ps.Player);
        Assert.Equal(2, xbox.Player);
        Assert.Equal(0, settings.ControllerPlayers["dualsense"]);
        Assert.Equal(2, settings.ControllerPlayers["xbox"]);
    }

    [Fact]
    public void Actions_Follow_Bindings_And_The_Controllers_Player()
    {
        var (input, backend, _) = Create();
        var p1 = new FakePad("p1");
        var p2 = new FakePad("p2");
        backend.Pads.AddRange([p1, p2]);
        input.Update();

        p2.Held.Add(PadInput.East); // default: Game Boy A is the right face button
        input.Update();
        Assert.True(input.ActionDown(InputAction.A, 1));
        Assert.True(input.ActionPressed(InputAction.A, 1));
        Assert.False(input.ActionDown(InputAction.A, 0));
        Assert.True(input.HasPlayer(1));
        Assert.False(input.HasPlayer(3));

        input.Update();
        Assert.True(input.ActionDown(InputAction.A, 1));
        Assert.False(input.ActionPressed(InputAction.A, 1)); // only on the first frame

        p1.Held.Add(PadInput.LeftStickLeft);
        input.Update();
        Assert.True(input.ActionDown(InputAction.Left, 0));
    }

    [Fact]
    public void Shoulders_Fast_Forward_In_Game_Boy_Games()
    {
        var (input, backend, _) = Create(); // default bindings: the right shoulder is R and fast-forward
        var pad = new FakePad("pad");
        backend.Pads.Add(pad);
        input.Update();

        pad.Held.Add(PadInput.RightShoulder);
        input.Update();
        Assert.True(input.ActionDown(InputAction.FastForward));
        Assert.True(input.ActionPressed(InputAction.FastForward));
    }

    [Fact]
    public void Shoulders_Are_L_And_R_In_Games_That_Have_Them()
    {
        var (input, backend, settings) = Create();
        settings.PadBindings[InputAction.Pause] = [PadInput.LeftShoulder];
        var pad = new FakePad("pad");
        backend.Pads.Add(pad);
        input.ShouldersAreButtons = true;
        input.Update();

        pad.Held.UnionWith([PadInput.RightShoulder, PadInput.LeftShoulder]);
        input.Update();
        Assert.True(input.ActionDown(InputAction.R));
        Assert.True(input.ActionDown(InputAction.L));
        Assert.False(input.ActionDown(InputAction.FastForward));
        Assert.False(input.ActionPressed(InputAction.FastForward));
        Assert.False(input.ActionPressed(InputAction.Pause)); // no hotkey on a shoulder

        pad.Held.Add(PadInput.RightTrigger); // fast-forward keeps its trigger
        input.Update();
        Assert.True(input.ActionDown(InputAction.FastForward));

        input.ShouldersAreButtons = false;
        Assert.True(input.ActionDown(InputAction.Pause)); // back to a Game Boy game
    }

    [Fact]
    public void Game_Buttons_Match_The_Console_Buttons()
    {
        for (int b = 0; b < Buttons.Count; b++)
        {
            var action = InputActions.ForButton((Button)b);
            Assert.Equal(((Button)b).ToString(), action.ToString());
            Assert.True(action.IsGameButton());
        }
        Assert.False(InputAction.FastForward.IsGameButton());
    }

    [Fact]
    public void Rebinding_Takes_A_Control_Only_From_Actions_Of_The_Same_Kind()
    {
        var bindings = Settings.DefaultPadBindings();

        // R and fast-forward share the right shoulder; binding it to R again leaves fast-forward alone.
        Assert.Empty(ControlsScreen.Bind(bindings, InputAction.R, PadInput.RightShoulder));
        Assert.Contains(PadInput.RightShoulder, bindings[InputAction.FastForward]);

        // Another game button loses it.
        Assert.Equal([InputAction.R], ControlsScreen.Bind(bindings, InputAction.L, PadInput.RightShoulder));
        Assert.Empty(bindings[InputAction.R]);
        Assert.Equal([PadInput.RightShoulder], bindings[InputAction.L]);

        // And another hotkey takes it from fast-forward only.
        Assert.Equal([InputAction.FastForward], ControlsScreen.Bind(bindings, InputAction.Pause, PadInput.RightShoulder));
        Assert.Equal([PadInput.RightTrigger], bindings[InputAction.FastForward]);
        Assert.Equal([PadInput.RightShoulder], bindings[InputAction.L]);
    }

    [Fact]
    public void Menu_Opens_With_Guide_Or_Select_Plus_Start()
    {
        var (input, backend, _) = Create();
        var pad = new FakePad("pad");
        backend.Pads.Add(pad);
        input.Update();

        pad.Held.Add(PadInput.Back);
        input.Update();
        Assert.False(input.MenuRequested());
        pad.Held.Add(PadInput.Start);
        input.Update();
        Assert.True(input.MenuRequested());
        input.Update();
        Assert.False(input.MenuRequested()); // held, not pressed again

        pad.Held.Clear();
        input.Update();
        pad.Held.Add(PadInput.Guide);
        input.Update();
        Assert.True(input.MenuRequested());
    }

    [Fact]
    public void Nintendo_Controllers_Confirm_With_The_Right_Button()
    {
        var (input, backend, _) = Create();
        var pro = new FakePad("pro", GamepadKind.Nintendo);
        backend.Pads.Add(pro);
        input.Update();

        pro.Held.Add(PadInput.South);
        input.Update();
        Assert.False(input.ConfirmPressed());
        Assert.True(input.CancelPressed());

        pro.Held.Clear();
        input.Update();
        pro.Held.Add(PadInput.East);
        input.Update();
        Assert.True(input.ConfirmPressed());
    }

    [Fact]
    public void Rumble_Goes_To_The_Players_Controllers_And_Respects_The_Setting()
    {
        var (input, backend, settings) = Create();
        var p1 = new FakePad("p1");
        var p2 = new FakePad("p2");
        backend.Pads.AddRange([p1, p2]);
        input.Update();

        input.SetRumble(0, true);
        input.SetRumble(0, false);
        input.SetRumble(0, false); // already stopped: nothing sent
        Assert.Equal(2, p1.Rumbles.Count);
        Assert.True(p1.Rumbles[0].Low > 0);
        Assert.Equal(0, p1.Rumbles[1].Low);
        Assert.Empty(p2.Rumbles);

        settings.Rumble = false;
        input.SetRumble(0, true);
        Assert.Equal(2, p1.Rumbles.Count);
    }

    [Fact]
    public void Disconnect_Frees_The_Player()
    {
        var (input, backend, _) = Create();
        var a = new FakePad("a");
        backend.Pads.Add(a);
        input.Update();
        backend.Pads.Clear();
        input.Update();
        Assert.Empty(input.Pads);

        var b = new FakePad("b");
        backend.Pads.Add(b);
        input.Update();
        Assert.Equal(0, b.Player);
    }

    [Theory]
    [InlineData(PadInput.South, GamepadKind.Xbox, "A")]
    [InlineData(PadInput.South, GamepadKind.PlayStation, "Cross")]
    [InlineData(PadInput.South, GamepadKind.Nintendo, "B")]
    [InlineData(PadInput.East, GamepadKind.Nintendo, "A")]
    [InlineData(PadInput.Start, GamepadKind.Nintendo, "+")]
    [InlineData(PadInput.LeftTrigger, GamepadKind.PlayStation, "L2")]
    [InlineData(PadInput.West, GamepadKind.Generic, "Left button")]
    public void Controls_Are_Named_For_The_Controller(PadInput input, GamepadKind kind, string expected) =>
        Assert.Equal(expected, PadInputs.Describe(input, kind));
}

public class ControllerMappingTests
{
    [Theory]
    [InlineData(RawSourceKind.Button, 3, 0, false, "b3")]
    [InlineData(RawSourceKind.Hat, 0, 4, false, "h0.4")]
    [InlineData(RawSourceKind.HalfAxis, 2, 1, false, "+a2")]
    [InlineData(RawSourceKind.HalfAxis, 2, -1, false, "-a2")]
    [InlineData(RawSourceKind.FullAxis, 1, 0, true, "a1~")]
    public void Sources_Use_Sdl_Syntax(RawSourceKind kind, int index, int value, bool inverted, string expected) =>
        Assert.Equal(expected, new RawSource(kind, index, value, inverted).ToString());

    [Fact]
    public void Build_Writes_Fields_In_Order_With_Platform()
    {
        var sources = new Dictionary<string, RawSource>
        {
            ["b"] = RawSource.Button(1),
            ["a"] = RawSource.Button(0),
            ["dpup"] = RawSource.Hat(0, 1),
            ["leftx"] = RawSource.FullAxis(0),
        };
        string line = ControllerMapping.Build("0300abcd", "My, Pad", sources, "Linux");
        Assert.Equal("0300abcd,My  Pad,dpup:h0.1,a:b0,b:b1,leftx:a0,platform:Linux,", line);
    }

    [Fact]
    public void Save_Replaces_The_Same_Controller_And_Platform_Only()
    {
        string path = Path.Combine(Path.GetTempPath(), $"acidboy-db-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(path,
            [
                "# comment",
                "0300abcd,Pad,a:b0,platform:Windows,",
                "0300abcd,Pad,a:b0,platform:Linux,",
                "0300ffff,Other,a:b0,platform:Windows,",
            ]);
            ControllerMapping.Save(path, "0300abcd,Pad,a:b5,platform:Windows,");

            Assert.Equal(
            [
                "# comment",
                "0300abcd,Pad,a:b0,platform:Linux,",
                "0300ffff,Other,a:b0,platform:Windows,",
                "0300abcd,Pad,a:b5,platform:Windows,",
            ], File.ReadAllLines(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class MappingRecorderTests
{
    private sealed class FakeJoystick : IRawJoystick
    {
        public bool[] Buttons = new bool[12];
        public short[] Axes = [0, 0, -32768, 0];
        public short[] Rest = [0, 0, -32768, 0];
        public int[] Hats = [0];
        public int ButtonCount => Buttons.Length;
        public int AxisCount => Axes.Length;
        public int HatCount => Hats.Length;
        public bool Button(int index) => Buttons[index];
        public short Axis(int index) => Axes[index];
        public short AxisRest(int index) => Rest[index];
        public int Hat(int index) => Hats[index];
    }

    /// <summary>Holds an input for a frame, then releases it for a frame.</summary>
    private static void Tap(MappingRecorder recorder, FakeJoystick joystick, Action press, Action release)
    {
        press();
        recorder.Update();
        release();
        recorder.Update();
    }

    [Fact]
    public void Records_Hats_Buttons_Triggers_And_Sticks()
    {
        var js = new FakeJoystick();
        var recorder = new MappingRecorder(js);
        recorder.Update(); // initial release check

        foreach (int mask in new[] { 1, 4, 8, 2 })
            Tap(recorder, js, () => js.Hats[0] = mask, () => js.Hats[0] = 0);
        for (int b = 0; b < 6; b++) // a, b, x, y, back, start
        {
            int button = b;
            Tap(recorder, js, () => js.Buttons[button] = true, () => js.Buttons[button] = false);
        }
        Tap(recorder, js, () => js.Buttons[6] = true, () => js.Buttons[6] = false); // left shoulder
        Tap(recorder, js, () => js.Buttons[7] = true, () => js.Buttons[7] = false); // right shoulder
        Tap(recorder, js, () => js.Axes[2] = 32767, () => js.Axes[2] = -32768);     // left trigger, rests at -32768
        Tap(recorder, js, () => js.Buttons[10] = true, () => js.Buttons[10] = false); // right trigger is digital
        Tap(recorder, js, () => js.Axes[0] = -32768, () => js.Axes[0] = 0);          // stick left = negative
        Tap(recorder, js, () => js.Axes[1] = 32767, () => js.Axes[1] = 0);           // "up" reads positive: inverted

        var s = recorder.Sources;
        Assert.Equal("h0.1", s["dpup"].ToString());
        Assert.Equal("h0.2", s["dpright"].ToString());
        Assert.Equal("b0", s["a"].ToString());
        Assert.Equal("b5", s["start"].ToString());
        Assert.Equal("b7", s["rightshoulder"].ToString());
        Assert.Equal("a2", s["lefttrigger"].ToString());
        Assert.Equal("b10", s["righttrigger"].ToString());
        Assert.Equal("a0", s["leftx"].ToString());
        Assert.Equal("a1~", s["lefty"].ToString());
        Assert.Equal("rightx", recorder.Current?.Field);
    }

    [Fact]
    public void Held_Input_And_Repeated_Input_Are_Not_Recorded_Twice()
    {
        var js = new FakeJoystick();
        var recorder = new MappingRecorder(js);
        js.Buttons[0] = true;
        recorder.Update();
        recorder.Update();
        Assert.Equal(0, recorder.Step); // must be released first

        js.Buttons[0] = false;
        recorder.Update();
        Tap(recorder, js, () => js.Buttons[0] = true, () => js.Buttons[0] = false);
        Assert.Equal(1, recorder.Step);
        Tap(recorder, js, () => js.Buttons[0] = true, () => js.Buttons[0] = false); // already used
        Assert.Equal(1, recorder.Step);
    }

    [Fact]
    public void Skip_And_Back_Move_Between_Steps()
    {
        var js = new FakeJoystick();
        var recorder = new MappingRecorder(js);
        recorder.Update();
        Tap(recorder, js, () => js.Buttons[3] = true, () => js.Buttons[3] = false);
        recorder.Skip();
        Assert.Equal(2, recorder.Step);
        Assert.False(recorder.Sources.ContainsKey("dpdown"));

        recorder.Back();
        recorder.Back();
        Assert.Equal(0, recorder.Step);
        Assert.Empty(recorder.Sources);
    }
}
