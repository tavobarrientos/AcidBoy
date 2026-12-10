using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GBA;

namespace AcidBoy.Tests.Client;

public sealed class EmulatorsTests
{
    [Fact]
    public void The_Default_Factory_Has_The_Game_Boy_Core_Then_The_Gba_Core()
    {
        Assert.Collection(Emulators.Default.Cores,
            core => Assert.IsType<GameBoyCore>(core),
            core => Assert.IsType<GbaCore>(core));
    }

    [Fact]
    public void The_Experimental_Factory_Is_The_Default_Factory()
    {
        Assert.Same(Emulators.Default, Emulators.WithExperimental);
    }

    [Fact]
    public void The_Default_Factory_Still_Loads_Game_Boy_Games_With_The_Game_Boy_Core()
    {
        var rom = TestRoms.Create(0x00, romBanks: 2);

        var (core, media) = Emulators.Default.Load(rom);

        Assert.IsType<GameBoyCore>(core);
        Assert.Equal(ConsoleFamily.GameBoy, core.Family);
        Assert.NotNull(media);
    }
}
