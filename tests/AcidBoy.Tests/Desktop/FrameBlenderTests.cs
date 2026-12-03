using AcidBoy.Desktop.Video;

namespace AcidBoy.Tests.Desktop;

public class FrameBlenderTests
{
    [Theory]
    [InlineData(0xFF000000u, 0xFFFFFFFFu, 0xFF808080u)] // black + white = mid gray, alpha stays opaque
    [InlineData(0xFF102030u, 0xFF102030u, 0xFF102030u)] // identical pixels are unchanged
    [InlineData(0xFF000001u, 0xFF000000u, 0xFF000001u)] // rounds up
    [InlineData(0xFFFF0000u, 0xFF0000FFu, 0xFF800080u)] // channels never bleed into each other
    public void Average_Is_Per_Channel(uint a, uint b, uint expected) =>
        Assert.Equal(expected, FrameBlender.Average(a, b));

    [Fact]
    public void First_Frame_Passes_Through_Then_Frames_Are_Mixed()
    {
        var blender = new FrameBlender();
        blender.Push([0xFF000000u, 0xFFFFFFFFu]);
        Assert.Equal([0xFF000000u, 0xFFFFFFFFu], blender.Output.ToArray());

        blender.Push([0xFFFFFFFFu, 0xFFFFFFFFu]);
        Assert.Equal([0xFF808080u, 0xFFFFFFFFu], blender.Output.ToArray());
    }

    [Fact]
    public void Reset_And_Size_Change_Start_Over()
    {
        var blender = new FrameBlender();
        blender.Push([0xFF000000u]);
        blender.Reset();
        blender.Push([0xFFFFFFFFu]);
        Assert.Equal(0xFFFFFFFFu, blender.Output[0]);

        blender.Push([0xFF000000u, 0xFF000000u]); // e.g. SGB border toggled
        Assert.Equal([0xFF000000u, 0xFF000000u], blender.Output.ToArray());
    }
}
