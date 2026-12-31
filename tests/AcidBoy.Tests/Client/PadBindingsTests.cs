using AcidBoy.Client.Input;
using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

public sealed class PadBindingsTests
{
    [Fact]
    public void Actions_Start_With_The_Buttons_In_Their_Order()
    {
        for (int b = 0; b < Buttons.Count; b++) Assert.Equal(((Button)b).ToString(), ((PadAction)b).ToString());
        Assert.Equal(PadControls.Count, Enum.GetValues<PadControl>().Length);
        Assert.Equal(PadBindings.ActionCount, Enum.GetValues<PadAction>().Length);
    }

    [Fact]
    public void Stored_Bindings_Read_Back()
    {
        var bindings = PadBindings.Default.Bind(PadAction.A, PadControl.North, add: true, out _).Clear(PadAction.L);
        var read = PadBindings.Parse(bindings.Serialize());

        Assert.Equal(bindings, read);
        Assert.Equal([PadControl.East, PadControl.North], read.ControlsOf(PadAction.A));
        Assert.Empty(read.ControlsOf(PadAction.L)); // cleared, not missing
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("=;==;A;,;Jump=East;4=East")]
    [InlineData("A=Paddle9,99,1")]
    public void Unreadable_Text_Gives_The_Defaults(string? text) => Assert.Equal(PadBindings.Default, PadBindings.Parse(text));

    [Fact]
    public void Missing_Actions_Get_Their_Defaults_Less_What_Is_Bound_Elsewhere()
    {
        var bindings = PadBindings.Parse("Start=South; a = north , Paddle9");

        Assert.Equal([PadControl.South], bindings.ControlsOf(PadAction.Start));
        Assert.Equal([PadControl.North], bindings.ControlsOf(PadAction.A));
        Assert.Equal([PadControl.West], bindings.ControlsOf(PadAction.B));
        Assert.Equal([PadControl.RightShoulder, PadControl.RightTrigger], bindings.ControlsOf(PadAction.FastForward));
    }

    [Fact]
    public void Of_Two_Stored_Actions_With_One_Input_The_First_Keeps_It()
    {
        var bindings = PadBindings.Parse("A=East;B=East,West");

        Assert.Equal([PadControl.East], bindings.ControlsOf(PadAction.A));
        Assert.Equal([PadControl.West], bindings.ControlsOf(PadAction.B));
    }

    [Fact]
    public void Binding_Replaces_Or_Adds_And_Takes_The_Input_From_The_Other_Action()
    {
        var replaced = PadBindings.Default.Bind(PadAction.A, PadControl.South, add: false, out var moved);
        Assert.Equal([PadControl.South], replaced.ControlsOf(PadAction.A));
        Assert.Equal([PadControl.West], replaced.ControlsOf(PadAction.B));
        Assert.Equal([PadAction.B], moved);

        var added = PadBindings.Default.Bind(PadAction.A, PadControl.North, add: true, out moved);
        Assert.Equal([PadControl.East, PadControl.North], added.ControlsOf(PadAction.A));
        Assert.Empty(moved);
    }

    [Fact]
    public void Only_L_And_R_Share_An_Input_With_Fast_Forward()
    {
        var shared = PadBindings.Default.Bind(PadAction.FastForward, PadControl.LeftShoulder, add: true, out var moved);
        Assert.Empty(moved);
        Assert.Equal([PadControl.LeftShoulder], shared.ControlsOf(PadAction.L));

        PadBindings.Default.Bind(PadAction.FastForward, PadControl.East, add: false, out moved);
        Assert.Equal([PadAction.A], moved);

        PadBindings.Default.Bind(PadAction.L, PadControl.RightShoulder, add: false, out moved);
        Assert.Equal([PadAction.R], moved);
    }
}
