using AcidBoy.Client.Link;
using AcidBoy.Core;

namespace AcidBoy.Tests.Desktop;

/// <summary>The link mode shown in the desktop's link status (and the phone's, which shares the text).</summary>
public sealed class LinkModeTextTests
{
    [Theory]
    [InlineData(1, "Fast link, input delay 1 frame")]
    [InlineData(2, "Fast link, input delay 2 frames")]
    [InlineData(8, "Fast link, input delay 8 frames")]
    public void A_Mirrored_Link_Shows_Its_Input_Delay(int delay, string text) =>
        Assert.Equal(text, LinkModeText.Describe(LinkMode.Mirrored, delay));

    [Fact]
    public void A_Classic_Link_Says_So() =>
        Assert.Equal("Classic link", LinkModeText.Describe(LinkMode.Classic, 0));

    [Fact]
    public void Game_Boy_Advance_Links_Show_Their_Mode_Once_Linked()
    {
        Assert.Equal("Classic link", LinkModeText.For(ConsoleFamily.GameBoyAdvance, LinkMode.Classic, 0, linked: true));
        Assert.Equal("Fast link, input delay 2 frames",
            LinkModeText.For(ConsoleFamily.GameBoyAdvance, LinkMode.Mirrored, 2, linked: true));
        Assert.Null(LinkModeText.For(ConsoleFamily.GameBoyAdvance, LinkMode.Classic, 0, linked: false));
    }

    [Theory]
    [InlineData(ConsoleFamily.GameBoy)]
    [InlineData(null)]
    public void Game_Boy_Links_Keep_Their_Status(ConsoleFamily? family) =>
        Assert.Null(LinkModeText.For(family, LinkMode.Classic, 0, linked: true));
}
