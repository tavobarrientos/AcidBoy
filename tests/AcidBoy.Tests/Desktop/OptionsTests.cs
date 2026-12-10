using AcidBoy.Core;
using AcidBoy.Desktop;
using AcidBoy.GB;
using AcidBoy.GB.Hardware;

namespace AcidBoy.Tests.Desktop;

public sealed class OptionsTests
{
    [Fact]
    public void Without_A_Model_The_Cartridge_Picks_One()
    {
        var options = Options.Parse(["game.gb"]);

        Assert.False(options.ModelSpecified);
        Assert.Equal("auto", options.ToEmulatorOptions(48000).Model);
    }

    [Theory]
    [InlineData(new[] { "--model", "SGB" }, "sgb")]
    [InlineData(new[] { "--model", "cgb" }, "cgb")]
    [InlineData(new[] { "--model", "Auto" }, "auto")]
    [InlineData(new[] { "--dmg" }, "dmg")]
    public void The_Model_Option_Becomes_The_Emulators_Model_Name(string[] args, string expected)
    {
        var options = Options.Parse(args);

        Assert.True(options.ModelSpecified);
        Assert.Equal(expected, options.Model);
        Assert.Equal(expected, options.ToEmulatorOptions(48000).Model);
    }

    [Fact]
    public void The_Game_Boy_Core_Builds_The_Chosen_Model()
    {
        var options = Options.Parse(["--model", "sgb2", "--no-border"]).ToEmulatorOptions(44100);
        var gameBoy = GameBoyCore.ToGameBoyOptions(options);

        Assert.Same(HardwareModel.Sgb2, gameBoy.Model);
        Assert.False(gameBoy.SgbBorder);
        Assert.Equal(44100, gameBoy.AudioSampleRate);
    }

    [Fact]
    public void Unknown_Models_Are_Refused()
    {
        var error = Assert.Throws<ArgumentException>(() => Options.Parse(["--model", "nes"]));
        Assert.Contains("auto, dmg, mgb, cgb, agb, sgb, sgb2", error.Message);
    }

    [Fact]
    public void Normal_Runs_Load_Only_Game_Boy_Games()
    {
        var options = Options.Parse(["game.gb"]);

        Assert.False(options.ExperimentalGba);
        Assert.Same(Emulators.Default, options.Factory);
    }

    [Fact]
    public void Experimental_Gba_Loads_Through_The_Experimental_Factory()
    {
        var options = Options.Parse(["arm.gba", "--experimental-gba", "--headless"]);

        Assert.True(options.ExperimentalGba);
        Assert.Same(Emulators.WithExperimental, options.Factory);
        Assert.Equal("arm.gba", options.RomPath);
        Assert.True(options.Headless);
    }

    [Fact]
    public void Benchmark_Runs_Headless()
    {
        var options = Options.Parse(["game.gb", "--benchmark", "--seconds", "10"]);

        Assert.True(options.Benchmark);
        Assert.True(options.Headless);
        Assert.Equal(10, options.Seconds);
        Assert.False(Options.Parse(["game.gb", "--headless"]).Benchmark);
    }

    [Fact]
    public void The_Help_Lists_The_New_Options()
    {
        Assert.Contains("--experimental-gba", Options.Usage);
        Assert.Contains("--benchmark", Options.Usage);
    }
}
