using AcidBoy.Client.Input;
using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

public sealed class GamepadMapperTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-pads-" + Guid.NewGuid().ToString("N"));
    private readonly EmulatorHost _host;
    private readonly GamepadMapper _mapper;

    public GamepadMapperTests()
    {
        _host = new EmulatorHost(Session("game")) { SoundEnabled = false };
        _mapper = new GamepadMapper { Host = _host };
    }

    public void Dispose()
    {
        _host.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private EmulatorSession Session(string name) =>
        new(TestRoms.Create(0x00, romBanks: 2, program: [0x18, 0xFE]), Path.Combine(_folder, name + ".sav"), new EmulatorOptions());

    private static int Bits(params Button[] buttons) => buttons.Aggregate(0, (mask, b) => mask | (1 << (int)b));
    private static int Held(params PadControl[] controls) => controls.Aggregate(0, (mask, c) => mask | PadControls.Bit(c));

    [Theory]
    [InlineData(PadControl.East, Button.A)]
    [InlineData(PadControl.South, Button.B)]
    [InlineData(PadControl.West, Button.B)]
    [InlineData(PadControl.Start, Button.Start)]
    [InlineData(PadControl.Select, Button.Select)]
    [InlineData(PadControl.DpadUp, Button.Up)]
    [InlineData(PadControl.DpadDown, Button.Down)]
    [InlineData(PadControl.DpadLeft, Button.Left)]
    [InlineData(PadControl.DpadRight, Button.Right)]
    [InlineData(PadControl.LeftStickUp, Button.Up)]
    [InlineData(PadControl.LeftStickDown, Button.Down)]
    [InlineData(PadControl.LeftStickLeft, Button.Left)]
    [InlineData(PadControl.LeftStickRight, Button.Right)]
    public void By_Default_Inputs_Map_By_Position(PadControl control, Button button)
    {
        Assert.True(_mapper.SetKey(1, control, true));
        Assert.Equal(Bits(button), _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);
        Assert.True(_mapper.SetKey(1, control, false));
        Assert.Equal(0, _host.Buttons);

        _mapper.SetAxes(1, Held(control));
        Assert.Equal(Bits(button), _host.Buttons);
        _mapper.SetAxes(1, 0);
        Assert.Equal(0, _host.Buttons);
    }

    [Theory]
    [InlineData(PadControl.North)]
    [InlineData(PadControl.LeftTrigger)]
    [InlineData(PadControl.LeftStick)]
    [InlineData(PadControl.RightStick)]
    [InlineData(PadControl.LeftShoulder)] // on a game without L
    public void Inputs_With_Nothing_To_Do_Are_Left_To_The_System(PadControl control)
    {
        Assert.False(_mapper.Uses(control));
        Assert.False(_mapper.SetKey(1, control, true));
        Assert.Equal(0, _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);
    }

    [Fact]
    public void Without_L_And_R_The_Right_Shoulder_And_Trigger_Fast_Forward()
    {
        foreach (var control in new[] { PadControl.RightShoulder, PadControl.RightTrigger })
        {
            Assert.True(_mapper.SetKey(1, control, true));
            Assert.True(_mapper.FastForwardHeld);
            Assert.Equal(0, _host.Buttons);
            _mapper.SetKey(1, control, false);
            Assert.False(_mapper.FastForwardHeld);
        }
    }

    [Fact]
    public void With_L_And_R_The_Shoulders_Are_Buttons_And_Only_The_Trigger_Fast_Forwards()
    {
        _mapper.ShouldersAreButtons = true;
        Assert.True(_mapper.SetKey(1, PadControl.LeftShoulder, true));
        Assert.True(_mapper.SetKey(1, PadControl.RightShoulder, true));
        Assert.Equal(Bits(Button.L, Button.R), _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);

        _mapper.SetKey(1, PadControl.RightTrigger, true);
        Assert.True(_mapper.FastForwardHeld);
    }

    [Fact]
    public void The_Shoulder_Rule_Follows_The_Bindings()
    {
        _mapper.Bindings = PadBindings.Default.Bind(PadAction.R, PadControl.RightTrigger, add: false, out _);
        _mapper.ShouldersAreButtons = true;

        _mapper.SetKey(1, PadControl.RightTrigger, true);
        Assert.Equal(Bits(Button.R), _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);
        _mapper.SetKey(1, PadControl.RightShoulder, true);
        Assert.True(_mapper.FastForwardHeld);
    }

    [Fact]
    public void Held_Shoulders_Change_Meaning_With_The_Game()
    {
        _mapper.SetKey(1, PadControl.RightShoulder, true);
        _mapper.ShouldersAreButtons = true;
        Assert.Equal(Bits(Button.R), _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);

        _mapper.ShouldersAreButtons = false;
        Assert.Equal(0, _host.Buttons);
        Assert.True(_mapper.FastForwardHeld);
    }

    [Fact]
    public void A_Button_Stays_Down_While_Any_Of_Its_Inputs_Is_Held()
    {
        _mapper.SetKey(1, PadControl.South, true);
        _mapper.SetKey(1, PadControl.West, true);
        _mapper.SetKey(1, PadControl.South, false);
        Assert.Equal(Bits(Button.B), _host.Buttons);
        _mapper.SetKey(1, PadControl.West, false);
        Assert.Equal(0, _host.Buttons);
    }

    [Fact]
    public void The_Same_Input_As_Key_And_Axis_Is_Held_Until_Both_Let_Go()
    {
        _mapper.SetKey(1, PadControl.RightTrigger, true);
        _mapper.SetAxes(1, Held(PadControl.RightTrigger));
        _mapper.SetKey(1, PadControl.RightTrigger, false);
        Assert.True(_mapper.FastForwardHeld);
        _mapper.SetAxes(1, 0);
        Assert.False(_mapper.FastForwardHeld);
    }

    [Fact]
    public void Two_Controllers_On_One_Player_Do_Not_Release_Each_Others_Button()
    {
        _mapper.SetKey(1, PadControl.East, true);
        _mapper.SetKey(2, PadControl.East, true);
        _mapper.SetKey(1, PadControl.East, false);
        Assert.Equal(Bits(Button.A), _host.Buttons);
        Assert.Equal(0, _host.PlayerButtons(1));
    }

    [Fact]
    public void Linked_Controllers_Take_The_Players_In_The_Order_They_Are_Used()
    {
        _host.AttachPartner(Session("partner"));
        _mapper.ResetPlayers();
        _mapper.SetKey(7, PadControl.East, true);
        _mapper.SetKey(3, PadControl.Start, true);
        Assert.Equal(Bits(Button.A), _host.PlayerButtons(0));
        Assert.Equal(Bits(Button.Start), _host.PlayerButtons(1));

        _mapper.ResetPlayers();
        Assert.Equal(0, _host.PlayerButtons(0) | _host.PlayerButtons(1));
        _mapper.SetKey(3, PadControl.South, true); // still holds Start
        Assert.Equal(Bits(Button.B, Button.Start), _host.PlayerButtons(0));
        Assert.Equal(0, _host.PlayerButtons(1));
    }

    [Fact]
    public void Changing_The_Host_Or_The_Bindings_Lets_Go_Of_Everything()
    {
        _mapper.SetKey(1, PadControl.East, true);
        _mapper.SetKey(1, PadControl.RightTrigger, true);
        _mapper.Bindings = PadBindings.Default.Bind(PadAction.A, PadControl.North, add: false, out _);
        Assert.Equal(0, _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);

        _mapper.SetKey(1, PadControl.North, true);
        _mapper.SetKey(1, PadControl.RightTrigger, true);
        Assert.Equal(Bits(Button.A), _host.Buttons);
        _mapper.Host = null;
        Assert.Equal(0, _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);
    }

    [Fact]
    public void Setting_The_Same_Bindings_Again_Releases_Nothing()
    {
        _mapper.SetKey(1, PadControl.East, true);
        _mapper.Bindings = PadBindings.Parse("");
        Assert.Equal(Bits(Button.A), _host.Buttons);
    }

    [Fact]
    public void When_The_Last_Controller_Goes_Nothing_Is_Held()
    {
        _mapper.SetKey(1, PadControl.East, true);
        _mapper.SetAxes(1, Held(PadControl.RightTrigger));
        _mapper.ReleaseAll();
        Assert.Equal(0, _host.Buttons);
        Assert.False(_mapper.FastForwardHeld);
    }

    [Fact]
    public void An_Unbound_Select_Does_Not_Fall_Through_To_The_Systems_Back()
    {
        _mapper.Bindings = PadBindings.Default.Clear(PadAction.Select);
        Assert.True(_mapper.SetKey(1, PadControl.Select, true));
        Assert.Equal(0, _host.Buttons);
    }

    [Fact]
    public void Capture_Takes_The_Next_New_Press_Once_And_Keeps_It_From_The_Game()
    {
        _mapper.SetAxes(1, Held(PadControl.LeftStickUp));
        var captured = new List<PadControl>();
        _mapper.CaptureNext(captured.Add);
        _mapper.SetAxes(1, Held(PadControl.LeftStickUp)); // already held
        _mapper.SetAxes(1, 0);
        Assert.Empty(captured);

        Assert.True(_mapper.SetKey(1, PadControl.North, true)); // unbound, but wanted
        Assert.Equal([PadControl.North], captured);
        _mapper.SetKey(1, PadControl.East, true);
        Assert.Equal([PadControl.North], captured);
        Assert.Equal(Bits(Button.A), _host.Buttons);

        _mapper.CaptureNext(captured.Add);
        _mapper.CaptureNext(null);
        _mapper.SetKey(1, PadControl.Start, true);
        Assert.Single(captured);
    }
}
