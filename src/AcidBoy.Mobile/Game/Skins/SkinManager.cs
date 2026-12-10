using AcidBoy.Client;
using AcidBoy.Core;
using AcidBoy.Client.Skins;

namespace AcidBoy.Mobile.Game.Skins;

/// <summary>
/// The skins the player can choose: the app's own look (<see cref="SkinChoice.Default"/>, drawn in code), the packs
/// that ship in the app (<c>Resources/Raw/Skins/&lt;id&gt;/</c>) and the ones the player imported (a <see cref="SkinStore"/>
/// in the app's storage). Used from the main thread; loading decodes on a worker.
/// </summary>
public static class SkinManager
{
    /// <summary>The packs in the app, by id (their folder under Resources/Raw/Skins).</summary>
    public static readonly IReadOnlyList<SkinInfo> BuiltIn =
    [
        new("classic", "Classic", "AcidBoy", BuiltIn: true),
        new("berry", "Berry", "AcidBoy", BuiltIn: true),
        new("advance", "AcidBoy Advance", "AcidBoy", BuiltIn: true), // made for Game Boy Advance games: L and R, a 3:2 screen
    ];

    public static readonly SkinInfo DefaultSkin = new(SkinChoice.Default, "AcidBoy", "AcidBoy", BuiltIn: true);

    private static SkinStore? s_store;

    /// <summary>Imported skins, under the app's storage next to the library.</summary>
    public static SkinStore Store => s_store ??= new SkinStore(Path.Combine(FileSystem.AppDataDirectory, "skins"), BuiltIn.Select(s => s.Id));

    /// <summary>Every skin: the default, the app's packs, then the imported ones by name.</summary>
    public static IReadOnlyList<SkinInfo> All() => [DefaultSkin, .. BuiltIn, .. Store.List()];

    public static bool Exists(string id) => id == SkinChoice.Default || BuiltIn.Any(s => s.Id == id) || Store.Contains(id);

    /// <summary>A skin's name to show; an id that is gone shows as itself.</summary>
    public static string NameOf(string id) => All().FirstOrDefault(s => s.Id == id)?.Name ?? id;

    /// <summary>
    /// The skin a game is drawn with: its own, else its console's, else the global one. <paramref name="platform"/> is
    /// the console when the library doesn't know it.
    /// </summary>
    public static string Resolve(GameEntry game, GamePlatform platform)
    {
        platform = game.Platform ?? platform;
        return SkinChoice.Resolve(game.Skin, MobileSettings.SkinFor(platform), MobileSettings.Skin, Exists);
    }

    /// <summary>Loads and decodes a skin; null for the default look, or when the skin can't be loaded (the default is drawn instead).</summary>
    public static async Task<LoadedSkin?> LoadAsync(string id)
    {
        if (id == SkinChoice.Default) return null;
        try
        {
            if (BuiltIn.Any(s => s.Id == id))
            {
                var files = await ReadPackageSkinAsync(id);
                return await Task.Run(() => LoadedSkin.Create(SkinPack.FromFiles(files)));
            }
            return await Task.Run(() => Store.Load(id) is { } pack ? LoadedSkin.Create(pack) : null);
        }
        catch (Exception ex) when (ex is SkinException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: skin {id} didn't load: {ex.Message}");
            return null;
        }
    }

    /// <summary>A built-in pack's skin.json and the images it names, from the app package.</summary>
    private static async Task<Dictionary<string, byte[]>> ReadPackageSkinAsync(string id)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        byte[] manifest = await ReadPackageFileAsync($"Skins/{id}/{SkinPack.ManifestName}");
        files[SkinPack.ManifestName] = manifest;
        SkinDefinition definition;
        using (var json = new MemoryStream(manifest)) definition = SkinParser.Parse(json); // the images are read next
        foreach (string name in definition.ImageNames()) files[name] = await ReadPackageFileAsync($"Skins/{id}/{name}");
        return files;
    }

    private static async Task<byte[]> ReadPackageFileAsync(string path)
    {
        await using var stream = await FileSystem.OpenAppPackageFileAsync(path);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }
}
