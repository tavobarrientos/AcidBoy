using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.GB;

namespace AcidBoy.Client;

/// <summary>A game in the <see cref="GameLibrary"/>.</summary>
/// <param name="Sha1">Lowercase hex SHA-1 of the ROM; names the ROM copy and the save.</param>
/// <param name="Title">The title in the ROM header, such as "POKEMON RED".</param>
/// <param name="FileName">The file name the ROM was added from.</param>
/// <param name="Name">The No-Intro name, once <see cref="GameDatabase"/> found the game (see <see cref="InfoChecked"/>).</param>
/// <param name="Platform">Game Boy Color for color and dual-mode cartridges; null in libraries made before it was kept.</param>
/// <param name="PlayTime">Time spent playing, not counting pauses.</param>
/// <param name="InfoChecked">The name and cover were looked up (found or not), so the lookup isn't repeated.</param>
/// <param name="Skin">The skin chosen for this game alone (see <see cref="Skins.SkinChoice"/>); null follows the console's or the global one.</param>
/// <param name="RomExtension">The extension of the ROM copy, such as ".gba"; null in libraries made before it was kept, whose copies are all ".gb".</param>
public sealed record GameEntry(
    string Sha1, string Title, string FileName, DateTimeOffset Added, DateTimeOffset? LastPlayed = null,
    string? Name = null, GamePlatform? Platform = null, TimeSpan PlayTime = default, bool InfoChecked = false,
    string? Skin = null, string? RomExtension = null)
{
    /// <summary>The name to show: the database's, else a No-Intro style file name's, else the header title's, without region tags.</summary>
    [JsonIgnore]
    public string DisplayName =>
        (Name ?? GameDatabase.NameFromFileName(FileName)) is { } name ? GameDatabase.FriendlyName(name) : GameDatabase.FromHeaderTitle(Title);
}

/// <summary>
/// The games an app keeps in its own storage (the mobile app, where a picked file can't be reopened later):
/// <c>roms/&lt;sha1&gt;.gb</c> (or the game's own extension, such as <c>.gba</c>), <c>saves/&lt;sha1&gt;.sav</c> and the
/// list in <c>library.json</c>, all under one folder.
/// </summary>
public sealed class GameLibrary
{
    private readonly string _root;
    private readonly string _listPath;
    private readonly EmulatorFactory _factory;
    private List<GameEntry> _games;

    /// <param name="factory">The cores that read added games and open them; <see cref="Emulators.Default"/> if null.</param>
    public GameLibrary(string root, TimeProvider? time = null, EmulatorFactory? factory = null)
    {
        _root = root;
        _factory = factory ?? Emulators.Default;
        _listPath = Path.Combine(root, "library.json");
        Time = time ?? TimeProvider.System;
        _games = LoadList();
    }

    private TimeProvider Time { get; }

    /// <summary>Most recently played first, then most recently added.</summary>
    public IReadOnlyList<GameEntry> Games =>
        _games.OrderByDescending(g => g.LastPlayed ?? DateTimeOffset.MinValue).ThenByDescending(g => g.Added).ToList();

    public string RomPath(GameEntry game) => Path.Combine(_root, "roms", game.Sha1 + (game.RomExtension ?? ".gb"));
    public string SavePath(GameEntry game) => Path.Combine(_root, "saves", game.Sha1 + ".sav");

    /// <summary>The save of a game's second copy, when it is linked with itself on one device (the desktop's ".2.sav").</summary>
    public string PartnerSavePath(GameEntry game) => Path.Combine(_root, "saves", game.Sha1 + ".2.sav");

    /// <summary>The box art, if one was downloaded (a PNG the app writes; see <see cref="GameDatabase"/>).</summary>
    public string CoverPath(GameEntry game) => Path.Combine(_root, "covers", game.Sha1 + ".png");

    /// <summary>The last picture of the game when you left it, shown when there is no box art.</summary>
    public string ScreenshotPath(GameEntry game) => Path.Combine(_root, "screenshots", game.Sha1 + ".png");

    /// <summary>The folder of a game's save states (<c>states/&lt;sha1&gt;/</c>), for a <c>SaveStateStore</c>.</summary>
    public string StatesFolder(GameEntry game) => Path.Combine(_root, "states", game.Sha1);

    /// <summary>Where the app keeps downloaded databases.</summary>
    public string CacheDirectory => Path.Combine(_root, "cache");

    /// <summary>The library's current entry for a ROM hash, with the latest play time and info.</summary>
    public GameEntry? Find(string sha1) => _games.FirstOrDefault(g => g.Sha1 == sha1);

    /// <summary>
    /// Copies a ROM into the library and returns its entry; adding the same ROM again returns the existing one.
    /// Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/> for files the emulator can't run.
    /// </summary>
    public GameEntry Add(byte[] rom, string fileName)
    {
        var (_, media) = _factory.Load(rom); // validates the header and the mapper
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(rom));
        if (_games.FirstOrDefault(g => g.Sha1 == sha1) is { } existing) return existing;

        string title = string.IsNullOrWhiteSpace(media.Title)
            ? Path.GetFileNameWithoutExtension(fileName)
            : media.Title.Trim();
        var platform = media.Platform;
        var game = new GameEntry(sha1, title, Path.GetFileName(fileName), Time.GetUtcNow(), Platform: platform, RomExtension: media.RomExtension);
        Directory.CreateDirectory(Path.Combine(_root, "roms"));
        File.WriteAllBytes(RomPath(game), rom);
        _games.Add(game);
        SaveList();
        return game;
    }

    /// <summary>
    /// Opens a game: a session whose battery save lives in the library. <paramref name="partner"/> opens the second
    /// copy of a game linked with itself, which keeps its own save (<see cref="PartnerSavePath"/>).
    /// </summary>
    public EmulatorSession Open(GameEntry game, EmulatorOptions options, bool partner = false) =>
        new(File.ReadAllBytes(RomPath(game)), partner ? PartnerSavePath(game) : SavePath(game), options, _factory);

    public GameEntry MarkPlayed(GameEntry game) => Update(game, g => g with { LastPlayed = Time.GetUtcNow() });

    public GameEntry AddPlayTime(GameEntry game, TimeSpan time) =>
        time <= TimeSpan.Zero ? game : Update(game, g => g with { PlayTime = g.PlayTime + time });

    /// <summary>Records a lookup: the database's name and console, or none (the game stays named by its file or header).</summary>
    public GameEntry SetInfo(GameEntry game, CatalogEntry? info) =>
        Update(game, g => g with { Name = info?.Name ?? g.Name, Platform = info?.Platform ?? g.Platform ?? ReadPlatform(g), InfoChecked = true });

    /// <summary>Chooses a skin for this game alone; null (or empty) goes back to the console's or the global one.</summary>
    public GameEntry SetSkin(GameEntry game, string? skin) =>
        Update(game, g => g with { Skin = string.IsNullOrWhiteSpace(skin) ? null : skin });

    /// <summary>Forgets a lookup and the box art, so the next one starts over.</summary>
    public GameEntry ClearInfo(GameEntry game)
    {
        DeleteIfPresent(CoverPath(game));
        return Update(game, g => g with { Name = null, InfoChecked = false });
    }

    /// <summary><see cref="File.Delete"/> throws when the folder doesn't exist yet.</summary>
    private static void DeleteIfPresent(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>The console from the ROM itself, for entries made before the library kept it.</summary>
    private GamePlatform ReadPlatform(GameEntry game)
    {
        try
        {
            return _factory.Load(File.ReadAllBytes(RomPath(game))).Media.Platform;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return GamePlatform.GameBoy;
        }
    }

    private GameEntry Update(GameEntry game, Func<GameEntry, GameEntry> change)
    {
        int index = _games.FindIndex(g => g.Sha1 == game.Sha1);
        if (index < 0) return game;
        _games[index] = change(_games[index]);
        SaveList();
        return _games[index];
    }

    public bool HasSave(GameEntry game) => File.Exists(SavePath(game));

    /// <summary>The largest file worth reading as a battery save.</summary>
    public const int MaxSaveSize = BatterySaveFile.MaxSize;

    /// <summary>The save an import replaced (see <see cref="ImportSave"/>); not the ".sav.bak" that loading a state makes.</summary>
    public string ReplacedSavePath(GameEntry game) => SavePath(game) + ".replaced";

    public bool HasReplacedSave(GameEntry game) => File.Exists(ReplacedSavePath(game));

    /// <summary>The game has an automatic state, which holds the battery save of when it was left.</summary>
    public bool HasAutoState(GameEntry game) => File.Exists(AutoStatePath(game));

    /// <summary>
    /// A file name for the exported save: the ROM's own name with ".sav", which is where the desktop app and other
    /// emulators look for it next to the ROM.
    /// </summary>
    public static string SaveFileName(GameEntry game) =>
        FileNames.Clean(Path.GetFileNameWithoutExtension(game.FileName)) + ".sav";

    /// <summary>Copies the battery save to <paramref name="path"/>, as other emulators read it. The game must be closed.</summary>
    /// <exception cref="IOException">There is no save, or a file can't be read or written.</exception>
    public void ExportSave(GameEntry game, string path) => File.Copy(SavePath(game), path, overwrite: true);

    /// <summary>Checks that <paramref name="data"/> can be this game's battery save, changing nothing.</summary>
    /// <returns>The bytes <see cref="ImportSave"/> would keep.</returns>
    /// <exception cref="InvalidDataException">The game has no battery save, or the file isn't one of its size.</exception>
    public byte[] CheckSave(GameEntry game, byte[] data) =>
        BatterySaveFile.Check(_factory.Load(File.ReadAllBytes(RomPath(game))).Media, data);

    /// <summary>
    /// Replaces the battery save, keeping the old one at <see cref="ReplacedSavePath"/>. The automatic state goes too:
    /// it holds the old save, so resuming from it would undo the import. Slots 1 to 9 stay. The game must be closed.
    /// If the new save can't be written, the old one and the automatic state are left as they were.
    /// </summary>
    /// <exception cref="InvalidDataException">The game has no battery save, or the file isn't one of its size.</exception>
    public void ImportSave(GameEntry game, byte[] data) => ReplaceSave(game, CheckSave(game, data));

    /// <summary>Goes back to the save the last import replaced; the current one takes its place, so this can be undone.</summary>
    /// <exception cref="IOException">There is no replaced save, or a file can't be read or written.</exception>
    public void RestoreReplacedSave(GameEntry game) => ReplaceSave(game, File.ReadAllBytes(ReplacedSavePath(game)));

    private string AutoStatePath(GameEntry game) =>
        new SaveStateStore(StatesFolder(game), Convert.FromHexString(game.Sha1), null).PathFor(SaveStateStore.AutoSlot);

    private void ReplaceSave(GameEntry game, byte[] save)
    {
        string path = SavePath(game), temp = path + ".tmp";
        string auto = AutoStatePath(game), autoAside = auto + ".old";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bool moved = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(save);
                stream.Flush(flushToDisk: true);
            }
            // Aside before the save changes: never a new save with an old state still offered to resume.
            if (File.Exists(auto))
            {
                File.Move(auto, autoAside, overwrite: true);
                moved = true;
            }
            if (File.Exists(path)) File.Replace(temp, path, ReplacedSavePath(game));
            else File.Move(temp, path);
        }
        catch
        {
            try
            {
                if (moved) File.Move(autoAside, auto);
                DeleteIfPresent(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the first failure is the one to report
            throw;
        }
        try
        {
            DeleteIfPresent(autoAside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // nothing reads it
    }

    /// <summary>
    /// Removes the game, its ROM copy and its save states; the battery save (and its backups) stays unless
    /// <paramref name="deleteSave"/>.
    /// </summary>
    public void Remove(GameEntry game, bool deleteSave)
    {
        _games.RemoveAll(g => g.Sha1 == game.Sha1);
        SaveList();
        File.Delete(RomPath(game));
        DeleteIfPresent(CoverPath(game));
        DeleteIfPresent(ScreenshotPath(game));
        if (Directory.Exists(StatesFolder(game))) Directory.Delete(StatesFolder(game), recursive: true);
        if (deleteSave)
        {
            File.Delete(SavePath(game));
            File.Delete(PartnerSavePath(game));
            File.Delete(SavePath(game) + ".bak"); // the backup the first state load in a session makes
            File.Delete(ReplacedSavePath(game));
        }
    }

    private List<GameEntry> LoadList()
    {
        try
        {
            if (!File.Exists(_listPath)) return [];
            var games = JsonSerializer.Deserialize(File.ReadAllText(_listPath), LibraryJson.Default.ListGameEntry) ?? [];
            return games.Where(g => File.Exists(RomPath(g))).ToList(); // drop entries whose ROM went missing
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void SaveList()
    {
        Directory.CreateDirectory(_root);
        string temp = _listPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_games, LibraryJson.Default.ListGameEntry));
        File.Move(temp, _listPath, overwrite: true);
    }
}

/// <summary>Source-generated, so the list loads in trimmed mobile builds.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<GameEntry>))]
internal sealed partial class LibraryJson : JsonSerializerContext;
