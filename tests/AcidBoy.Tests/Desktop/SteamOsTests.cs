using AcidBoy.Desktop.Platform;

namespace AcidBoy.Tests.Desktop;

public class SteamOsTests
{
    private static SteamOs With(Dictionary<string, string> environment, string? osRelease = null) =>
        new(name => environment.GetValueOrDefault(name), path => path == SteamOs.OsReleasePath ? osRelease : null);

    [Theory]
    [InlineData("NAME=\"SteamOS\"\nID=steamos\nID_LIKE=arch\n", "steamos")]
    [InlineData("ID=\"SteamOS\"\n", "steamos")]
    [InlineData("NAME=Ubuntu\nID=ubuntu\nID_LIKE=debian\n", "ubuntu")]
    [InlineData("ID_LIKE=arch\n", null)]
    [InlineData(null, null)]
    public void ReadsTheOsReleaseId(string? osRelease, string? expected) =>
        Assert.Equal(expected, SteamOs.OsReleaseId(osRelease));

    [Fact]
    public void IdLikeDoesNotCountAsTheId() =>
        Assert.Equal("arch", SteamOs.OsReleaseId("ID_LIKE=steamos\nID=arch\n"));

    [Fact]
    public void SteamOsOnlyOnLinux()
    {
        var steamOs = With([], "ID=steamos\n");
        Assert.Equal(OperatingSystem.IsLinux(), steamOs.IsSteamOs);
        Assert.False(With([], "ID=arch\n").IsSteamOs);
    }

    [Theory]
    [InlineData("XDG_CURRENT_DESKTOP", "gamescope", true)]
    [InlineData("XDG_CURRENT_DESKTOP", "KDE", false)]
    [InlineData("GAMESCOPE_WAYLAND_DISPLAY", "gamescope-0", true)]
    [InlineData("GAMESCOPE_WAYLAND_DISPLAY", "", false)]
    public void DetectsGamingMode(string name, string value, bool expected) =>
        Assert.Equal(expected, With(new() { [name] = value }).IsGamingMode);

    [Fact]
    public void DetectsTheDeckAndSteam()
    {
        var deck = With(new() { ["SteamDeck"] = "1", ["SteamGameId"] = "123456" });
        Assert.True(deck.IsSteamDeck);
        Assert.True(deck.RunningUnderSteam);

        var desktop = With([]);
        Assert.False(desktop.IsSteamDeck);
        Assert.False(desktop.RunningUnderSteam);
        Assert.False(desktop.IsGamingMode);
    }
}
