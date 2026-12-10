using AcidBoy.Core;
using AcidBoy.Desktop.Video;

namespace AcidBoy.Tests.Desktop;

public class VideoEffectsTests
{
    [Theory]
    [InlineData(true, ColorCorrection.Gbc, ColorCorrection.Gbc, 1)]
    [InlineData(true, ColorCorrection.Gba, ColorCorrection.Gba, 2)]
    [InlineData(true, ColorCorrection.None, ColorCorrection.None, 0)]
    [InlineData(false, ColorCorrection.Gbc, ColorCorrection.None, 0)]
    [InlineData(false, ColorCorrection.Gba, ColorCorrection.None, 0)]
    public void Color_Correction_Follows_The_Setting_And_The_Console(bool setting, ColorCorrection console, ColorCorrection expected, int shaderMode)
    {
        var correction = VideoEffects.CorrectionFor(setting, console);
        Assert.Equal(expected, correction);
        Assert.Equal(shaderMode, VideoEffects.ShaderMode(correction));
    }
}
