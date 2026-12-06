using AcidBoy.Desktop.Ui;

namespace AcidBoy.Tests.Desktop;

public class PlacesTests
{
    private static List<Places.Place> List(Dictionary<string, string[]> tree, string user = "deck") =>
        Places.List(path => tree.GetValueOrDefault(path) ?? [], "/home/deck", user);

    [Fact]
    public void HomeFirstAndRootLast()
    {
        var places = List([]);
        Assert.Equal(["/home/deck", "/"], places.Select(p => p.Path));
        Assert.Equal("Home", places[0].Label);
    }

    [Fact]
    public void ListsSdCardsUnderTheUsersMediaFolder()
    {
        var places = List(new()
        {
            ["/run/media"] = ["/run/media/deck"],
            ["/run/media/deck"] = ["/run/media/deck/SD-Games", "/run/media/deck/USB"],
        });
        Assert.Equal(["/home/deck", "/run/media/deck/SD-Games", "/run/media/deck/USB", "/"], places.Select(p => p.Path));
        Assert.Equal("SD-Games  (/run/media/deck)", places[1].Label);
    }

    [Fact]
    public void ListsOlderSteamOsMountsDirectlyUnderRunMedia()
    {
        var places = List(new() { ["/run/media"] = ["/run/media/mmcblk0p1"] });
        Assert.Contains(places, p => p.Path == "/run/media/mmcblk0p1");
    }

    [Fact]
    public void ListsMediaAndMntAndSkipsHiddenFolders()
    {
        var places = List(new()
        {
            ["/media"] = ["/media/deck", "/media/cdrom"],
            ["/media/deck"] = ["/media/deck/Stick"],
            ["/mnt"] = ["/mnt/roms", "/mnt/.snapshots"],
        });
        Assert.Equal(["/home/deck", "/media/deck/Stick", "/media/cdrom", "/mnt/roms", "/"], places.Select(p => p.Path));
    }
}
