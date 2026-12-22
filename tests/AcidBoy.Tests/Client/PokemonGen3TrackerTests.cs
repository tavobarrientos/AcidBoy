using AcidBoy.Online.Games;

namespace AcidBoy.Tests.Client;

public class PokemonGen3TrackerTests
{
    [Theory]
    [InlineData(1, "Bulbasaur")]
    [InlineData(251, "Celebi")]
    [InlineData(252, "?")]
    [InlineData(276, "?")]
    [InlineData(277, "Treecko")]
    [InlineData(280, "Torchic")]
    [InlineData(406, "Rayquaza")]
    [InlineData(410, "Deoxys")]
    [InlineData(411, "Chimecho")]
    [InlineData(412, "Egg")]
    [InlineData(413, "#413")]
    [InlineData(0, "#0")]
    public void Gen3_Species_Use_The_Internal_Index(int species, string name) =>
        Assert.Equal(name, PokemonNames.Name(3, species));
}
