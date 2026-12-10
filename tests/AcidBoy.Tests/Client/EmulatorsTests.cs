using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GBA;

namespace AcidBoy.Tests.Client;

public sealed class EmulatorsTests
{
    [Fact]
    public void The_Default_Factory_Has_Only_The_Game_Boy_Core()
    {
        Assert.IsType<GameBoyCore>(Assert.Single(Emulators.Default.Cores));
    }

    [Fact]
    public void The_Experimental_Factory_Adds_The_Gba_Core_After_The_Game_Boy_Core()
    {
        Assert.Collection(Emulators.WithExperimental.Cores,
            core => Assert.IsType<GameBoyCore>(core),
            core => Assert.IsType<GbaCore>(core));
    }

    [Fact]
    public void The_Experimental_Factory_Still_Loads_Game_Boy_Games_With_The_Game_Boy_Core()
    {
        var rom = TestRoms.Create(0x00, romBanks: 2);

        var (core, media) = Emulators.WithExperimental.Load(rom);

        Assert.IsType<GameBoyCore>(core);
        Assert.Equal(ConsoleFamily.GameBoy, core.Family);
        Assert.NotNull(media);
    }
}
