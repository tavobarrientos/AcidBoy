using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AcidBoy.Core.Cartridges;

namespace AcidBoy.Client;

/// <summary>A game in the <see cref="GameLibrary"/>.</summary>
/// <param name="Sha1">Lowercase hex SHA-1 of the ROM; names the ROM copy and the save.</param>
/// <param name="FileName">The file name the ROM was added from, shown under the title.</param>
public sealed record GameEntry(string Sha1, string Title, string FileName, DateTimeOffset Added, DateTimeOffset? LastPlayed = null);

/// <summary>
/// The games an app keeps in its own storage (the mobile app, where a picked file can't be reopened later):
/// <c>roms/&lt;sha1&gt;.gb</c>, <c>saves/&lt;sha1&gt;.sav</c> and the list in <c>library.json</c>, all under one folder.
/// </summary>
public sealed class GameLibrary
{
    private readonly string _root;
    private readonly string _listPath;
    private List<GameEntry> _games;

    public GameLibrary(string root, TimeProvider? time = null)
    {
        _root = root;
        _listPath = Path.Combine(root, "library.json");
        Time = time ?? TimeProvider.System;
        _games = LoadList();
    }

    private TimeProvider Time { get; }

    /// <summary>Most recently played first, then most recently added.</summary>
    public IReadOnlyList<GameEntry> Games =>
        _games.OrderByDescending(g => g.LastPlayed ?? DateTimeOffset.MinValue).ThenByDescending(g => g.Added).ToList();

    public string RomPath(GameEntry game) => Path.Combine(_root, "roms", game.Sha1 + ".gb");
    public string SavePath(GameEntry game) => Path.Combine(_root, "saves", game.Sha1 + ".sav");

    /// <summary>
    /// Copies a ROM into the library and returns its entry; adding the same ROM again returns the existing one.
    /// Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/> for files the emulator can't run.
    /// </summary>
    public GameEntry Add(byte[] rom, string fileName)
    {
        var cartridge = Cartridge.Load(rom); // validates the header and the mapper
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(rom));
        if (_games.FirstOrDefault(g => g.Sha1 == sha1) is { } existing) return existing;

        string title = string.IsNullOrWhiteSpace(cartridge.Header.Title)
            ? Path.GetFileNameWithoutExtension(fileName)
            : cartridge.Header.Title.Trim();
        var game = new GameEntry(sha1, title, Path.GetFileName(fileName), Time.GetUtcNow());
        Directory.CreateDirectory(Path.Combine(_root, "roms"));
        File.WriteAllBytes(RomPath(game), rom);
        _games.Add(game);
        SaveList();
        return game;
    }

    /// <summary>Opens a game: a session whose battery save lives in the library.</summary>
    public EmulatorSession Open(GameEntry game, AcidBoy.Core.GameBoyOptions options) =>
        new(File.ReadAllBytes(RomPath(game)), SavePath(game), options);

    public GameEntry MarkPlayed(GameEntry game)
    {
        int index = _games.FindIndex(g => g.Sha1 == game.Sha1);
        if (index < 0) return game;
        _games[index] = _games[index] with { LastPlayed = Time.GetUtcNow() };
        SaveList();
        return _games[index];
    }

    public bool HasSave(GameEntry game) => File.Exists(SavePath(game));

    /// <summary>Removes the game and its ROM copy; the save stays unless <paramref name="deleteSave"/>.</summary>
    public void Remove(GameEntry game, bool deleteSave)
    {
        _games.RemoveAll(g => g.Sha1 == game.Sha1);
        SaveList();
        File.Delete(RomPath(game));
        if (deleteSave) File.Delete(SavePath(game));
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
