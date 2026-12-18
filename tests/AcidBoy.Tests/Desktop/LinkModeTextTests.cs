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

    [Theory]
    [InlineData(0, "Starting fast link... 0%")]
    [InlineData(0.456, "Starting fast link... 45%")]
    [InlineData(0.99, "Starting fast link... 99%")]
    public void A_Starting_Fast_Link_Shows_Its_Progress(double progress, string text)
    {
        Assert.Equal(text, LinkModeText.Describe(LinkMode.Mirrored, 0, progress));
        Assert.Equal(text, LinkModeText.For(ConsoleFamily.GameBoyAdvance, LinkMode.Mirrored, 0, linked: true, progress));
    }

    [Fact]
    public void A_Link_That_Requires_Mirroring_Is_Starting_Until_Its_Session_Runs()
    {
        Assert.Equal("Starting fast link... 0%",
            LinkModeText.For(ConsoleFamily.GameBoyAdvance, LinkMode.Classic, 0, linked: true, requiresMirroring: true));
        Assert.Equal("Fast link, input delay 3 frames",
            LinkModeText.For(ConsoleFamily.GameBoyAdvance, LinkMode.Mirrored, 3, linked: true, 1, requiresMirroring: true));
        Assert.Null(LinkModeText.For(ConsoleFamily.GameBoy, LinkMode.Classic, 0, linked: true, requiresMirroring: true));
    }

    [Fact]
    public void A_Running_Fast_Link_Shows_Its_Delay_Whatever_The_Progress() =>
        Assert.Equal("Fast link, input delay 12 frames", LinkModeText.Describe(LinkMode.Mirrored, 12, 1));

    [Fact]
    public void The_Errors_Of_A_Link_That_Requires_Mirroring_Are_Short_And_Plain()
    {
        foreach (string error in new[] { NetworkLink.NeedsSameGame, NetworkLink.MirrorDeclined })
        {
            Assert.InRange(error.Length, 1, 80);
            Assert.DoesNotContain("mirror", error, StringComparison.OrdinalIgnoreCase); // players know it as the fast link
        }
    }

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
