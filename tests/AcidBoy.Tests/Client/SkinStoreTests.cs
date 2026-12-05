using System.IO.Compression;
using System.Text;
using AcidBoy.Client.Skins;

namespace AcidBoy.Tests.Client;

public sealed class SkinStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "acidboy-skins-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private SkinStore Store() => new(_root, reserved: ["classic"]);

    /// <summary>A zip of the sample skin, its files under <paramref name="folder"/>, plus <paramref name="extra"/> entries.</summary>
    private static MemoryStream Zip(string json = SkinParserTests.Sample, string folder = "", params (string Name, byte[] Bytes)[] extra)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] bytes)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(bytes);
            }
            Add(folder + "skin.json", Encoding.UTF8.GetBytes(json));
            foreach (string file in SkinParserTests.SampleFiles) Add(folder + file, Encoding.UTF8.GetBytes(file));
            foreach (var (name, bytes) in extra) Add(name, bytes);
        }
        stream.Position = 0;
        return stream;
    }

    private static string Error(Action action) => Assert.Throws<SkinException>(action).Message;

    [Fact]
    public void An_Imported_Skin_Is_Listed_And_Loads()
    {
        var store = Store();
        var definition = store.Import(Zip());

        Assert.Equal("test.skin", definition.Id);
        Assert.True(store.Contains("test.skin"));
        var info = Assert.Single(store.List());
        Assert.Equal(new SkinInfo("test.skin", "Test skin", "Tests", BuiltIn: false), info);

        var pack = store.Load("test.skin")!;
        Assert.Equal("Test skin", pack.Definition.Name);
        Assert.Equal("a.png"u8.ToArray(), pack.Read("a.png"));
        Assert.Null(pack.Read("../skin.json"));
        Assert.Null(store.Load("missing"));
    }

    [Fact]
    public void A_Skin_Zipped_Inside_A_Folder_Imports()
    {
        var store = Store();
        store.Import(Zip(folder: "My Skin/", extra: ("__MACOSX/My Skin/._a.png", [1, 2, 3])));
        Assert.Equal("a.png"u8.ToArray(), store.Load("test.skin")!.Read("a.png"));
    }

    [Fact]
    public void Importing_The_Same_Id_Replaces_The_Skin()
    {
        var store = Store();
        store.Import(Zip());
        store.Import(Zip(SkinParserTests.Sample.Replace("\"Test skin\"", "\"Renamed\"")));
        Assert.Equal("Renamed", Assert.Single(store.List()).Name);
    }

    [Fact]
    public void Bad_Packs_Are_Refused_And_Leave_Nothing_Behind()
    {
        var store = Store();
        Assert.Contains("zip", Error(() => store.Import(new MemoryStream("not a zip"u8.ToArray()))));
        Assert.Contains("outside the skin", Error(() => store.Import(Zip(extra: ("../evil.png", [1])))));
        Assert.Contains("no file", Error(() => store.Import(Zip(SkinParserTests.Sample.Replace("\"a.png\"", "\"missing.png\"")))));
        Assert.Contains("own skins", Error(() => store.Import(Zip(SkinParserTests.Sample.Replace("Test.Skin", "classic")))));
        Assert.Contains("own skins", Error(() => store.Import(Zip(SkinParserTests.Sample.Replace("Test.Skin", "default")))));
        Assert.Empty(store.List());
        Assert.False(Directory.Exists(_root) && Directory.EnumerateFileSystemEntries(_root).Any());
    }

    [Fact]
    public void A_Pack_Larger_Than_The_Limit_Is_Refused()
    {
        var huge = new byte[SkinPack.MaxBytes + 1]; // compresses to almost nothing, so only counting while reading catches it
        Assert.Contains("MB", Error(() => Store().Import(Zip(extra: ("huge.png", huge)))));
    }

    [Fact]
    public void Deleting_Removes_Only_Imported_Skins()
    {
        var store = Store();
        store.Import(Zip());
        Assert.False(store.Delete("classic"));
        Assert.False(store.Delete("../test.skin"));
        Assert.True(store.Delete("test.skin"));
        Assert.False(store.Delete("test.skin"));
        Assert.Empty(store.List());
    }
}

public sealed class BuiltInSkinTests
{
    /// <summary>The mobile app's own packs (src/AcidBoy.Mobile/Resources/Raw/Skins), found from the test's folder.</summary>
    private static string SkinsFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AcidBoy.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "AcidBoy.Mobile", "Resources", "Raw", "Skins");
    }

    [Fact]
    public void Every_Built_In_Skin_Loads_With_All_Its_Pictures()
    {
        var folders = Directory.GetDirectories(SkinsFolder());
        Assert.NotEmpty(folders);
        foreach (string folder in folders)
        {
            var skin = SkinPack.FromDirectory(folder).Definition; // checks every named picture exists
            Assert.Equal(Path.GetFileName(folder), skin.Id);
            Assert.NotNull(skin.Portrait);
            Assert.NotNull(skin.Landscape);
            foreach (var layout in new[] { skin.Portrait!, skin.Landscape! })
                foreach (var element in layout.Elements)
                    Assert.True(element.Rect.Right <= layout.Width && element.Rect.Bottom <= layout.Height, $"{skin.Id}: {element.Type} {element.Input} leaves the layout");
        }
    }
}
