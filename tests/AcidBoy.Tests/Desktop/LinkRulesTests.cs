using AcidBoy.Core;
using AcidBoy.Desktop;
using AcidBoy.Online;

namespace AcidBoy.Tests.Desktop;

public sealed class LinkRulesTests
{
    private const ConsoleFamily Gb = ConsoleFamily.GameBoy;
    private const ConsoleFamily Gba = ConsoleFamily.GameBoyAdvance;

    [Theory]
    [InlineData(null)]
    [InlineData(Gb)]
    [InlineData(Gba)]
    public void The_Cable_Works_With_No_Game_And_With_Both_Consoles(ConsoleFamily? family) =>
        Assert.True(LinkRules.CableAllowed(family));

    [Fact]
    public void A_Local_Partner_Must_Be_The_Same_Console()
    {
        Assert.Null(LinkRules.PartnerProblem(Gb, Gb));
        Assert.Null(LinkRules.PartnerProblem(Gba, Gba));

        string? mixed = LinkRules.PartnerProblem(Gba, Gb);
        Assert.NotNull(mixed);
        Assert.Contains("Game Boy Advance game links only with another Game Boy Advance game", mixed);
        Assert.Contains("not a Game Boy one", mixed);
        Assert.NotNull(LinkRules.PartnerProblem(Gb, Gba));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Gb)]
    [InlineData(Gba)]
    public void Online_Takes_Both_Consoles(ConsoleFamily? family) =>
        Assert.True(LinkRules.OnlineAllowed(family));

    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void A_Game_Boy_Game_Or_No_Game_Can_Be_Challenged_By_Anyone()
    {
        Assert.Null(LinkRules.OnlineGameProblem(Gb, Sha, new GameInfo("Other", "ffff")));
        Assert.Null(LinkRules.OnlineGameProblem(Gb, Sha, null));
        Assert.Null(LinkRules.OnlineGameProblem(null, null, new GameInfo("Other", "ffff")));
    }

    [Fact]
    public void A_Game_Boy_Advance_Game_Links_Online_Only_With_The_Same_Game()
    {
        Assert.Null(LinkRules.OnlineGameProblem(Gba, Sha, new GameInfo("Same", Sha)));
        Assert.Null(LinkRules.OnlineGameProblem(Gba, Sha, new GameInfo("Same", Sha.ToUpperInvariant())));

        Assert.Equal(LinkRules.OnlineSameGame, LinkRules.OnlineGameProblem(Gba, Sha, new GameInfo("Other", "ffff")));
        Assert.Equal(LinkRules.OnlineSameGame, LinkRules.OnlineGameProblem(Gba, Sha, new GameInfo("No hash", null)));
        Assert.Equal(LinkRules.OnlineSameGame, LinkRules.OnlineGameProblem(Gba, Sha, null));
        Assert.Contains("only with the same game", LinkRules.OnlineSameGame);
    }

    [Theory]
    [InlineData(Gb, Gb, false, true)]   // another Game Boy game: the partner keeps linking
    [InlineData(Gba, Gba, false, true)] // another GBA game, the same
    [InlineData(null, Gba, false, true)] // hosted with no game, then loaded one
    [InlineData(Gb, Gba, false, false)] // the partner still plays a Game Boy game
    [InlineData(Gba, Gb, false, false)]
    [InlineData(Gb, Gb, true, true)]    // an online match goes on with another Game Boy game
    [InlineData(null, Gb, true, true)]
    [InlineData(null, Gba, true, false)] // an online GBA match is mirrored: it needs the game it started with
    [InlineData(Gba, Gba, true, false)]
    public void A_Link_Survives_Loading_A_Game_Of_The_Same_Console(ConsoleFamily? before, ConsoleFamily after, bool online, bool survives) =>
        Assert.Equal(survives, LinkRules.LinkSurvivesLoad(before, after, online));
}
