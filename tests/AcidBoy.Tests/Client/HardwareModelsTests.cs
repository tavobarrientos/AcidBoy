using AcidBoy.GB.Hardware;

namespace AcidBoy.Tests.Client;

public sealed class HardwareModelsTests
{
    [Fact]
    public void Every_Choice_Is_Valid_And_Auto_Means_No_Model()
    {
        foreach (string choice in HardwareModels.Choices) Assert.True(HardwareModels.IsValid(choice), choice);
        Assert.Null(HardwareModels.Parse("auto"));
        Assert.Null(HardwareModels.Parse("AUTO"));
        Assert.Same(HardwareModel.Sgb2, HardwareModels.Parse("SGB2"));
        Assert.False(HardwareModels.IsValid("gba"));
        Assert.False(HardwareModels.IsValid(null));
    }

    [Fact]
    public void Descriptions_Name_The_Model()
    {
        Assert.Equal("Auto", HardwareModels.Describe("auto"));
        Assert.StartsWith("CGB - ", HardwareModels.Describe("cgb"));
        Assert.Equal("AGB - Game Boy Color games on a GBA", HardwareModels.Describe("agb"));
    }

    [Fact]
    public void Filters_Have_Names_And_Only_The_Line_Effects_Have_A_Strength()
    {
        Assert.Equal("LCD grid", VideoFilter.LcdGrid.Describe());
        Assert.Equal("CRT", VideoFilter.Crt.Describe());
        Assert.Equal("Smooth", VideoFilter.Smooth.Describe());
        Assert.Equal([VideoFilter.Scanlines, VideoFilter.LcdGrid, VideoFilter.Crt],
            Enum.GetValues<VideoFilter>().Where(f => f.HasStrength()));
    }
}
