using System.Text.RegularExpressions;

namespace AcidBoy.Client;

public enum GamePlatform { GameBoy, GameBoyColor }

/// <summary>A cartridge as the No-Intro database knows it.</summary>
/// <param name="Name">The full No-Intro name, such as "Pokemon - Red Version (USA, Europe) (SGB Enhanced)".</param>
public sealed record CatalogEntry(string Name, GamePlatform Platform);

/// <summary>
/// Looks up games by the SHA-1 of their ROM in the No-Intro databases that libretro publishes, and finds their box art
/// in libretro's thumbnail collection. Both are downloaded on demand: the databases once a month into
/// <c>cacheDir</c>, a cover when a game needs one. Renamed ROMs are still recognized, because the lookup uses the hash.
/// </summary>
public sealed partial class GameDatabase(HttpClient http, string cacheDir, TimeProvider? time = null)
{
    private const string DatBase = "https://raw.githubusercontent.com/libretro/libretro-database/master/metadat/no-intro/";
    private const string ThumbnailBase = "https://raw.githubusercontent.com/libretro-thumbnails/";
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private Dictionary<string, CatalogEntry>? _bySha1;
    private Dictionary<string, List<CatalogEntry>>? _byTitle; // by friendly name, for ROMs the lists don't have

    /// <summary>
    /// The game with this ROM hash, or null if the database doesn't list it. Throws <see cref="HttpRequestException"/>
    /// when a database can't be downloaded and there is no cached copy.
    /// </summary>
    public async Task<CatalogEntry?> LookUpAsync(string sha1, CancellationToken cancel = default)
    {
        _bySha1 ??= await LoadAsync(cancel).ConfigureAwait(false);
        return _bySha1.GetValueOrDefault(sha1.ToLowerInvariant());
    }

    /// <summary>
    /// For a ROM the lists don't have (a different dump or revision): the listed game whose name matches a No-Intro
    /// style file name, else one with the same title, preferring the same region. Null for plain file names.
    /// </summary>
    public async Task<CatalogEntry?> LookUpByFileNameAsync(string fileName, CancellationToken cancel = default)
    {
        if (NameFromFileName(fileName) is not { } name) return null;
        _bySha1 ??= await LoadAsync(cancel).ConfigureAwait(false);
        _byTitle ??= _bySha1.Values.DistinctBy(g => g.Name).GroupBy(g => FriendlyName(g.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        if (!_byTitle.TryGetValue(FriendlyName(name), out var candidates)) return null;
        string region = FirstTag().Match(name).Value;
        return candidates.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(g => FirstTag().Match(g.Name).Value.Equals(region, StringComparison.OrdinalIgnoreCase))
            ?? candidates[0];
    }

    /// <summary>
    /// The box art PNG, or null if libretro has none for this game. Regional variants are often git symlinks to
    /// another game's picture, which the raw URL serves as the target's file name; those are followed.
    /// </summary>
    public async Task<byte[]?> DownloadCoverAsync(CatalogEntry game, CancellationToken cancel = default)
    {
        string url = CoverUrl(game);
        for (int hop = 0; hop < 4; hop++)
        {
            using var response = await http.GetAsync(url, cancel).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            byte[] data = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
            if (SymlinkTarget(data) is not { } target) return data;
            url = url[..(url.LastIndexOf('/') + 1)] + Uri.EscapeDataString(target);
        }
        return null; // a chain of links
    }

    /// <summary>A symlink's body: a short file name in the same folder, such as "Tetris (World).png".</summary>
    private static string? SymlinkTarget(byte[] data)
    {
        if (data.Length is 0 or > 300) return null;
        string text = System.Text.Encoding.UTF8.GetString(data).Trim();
        bool fileName = text.IndexOfAny(['/', '\\', '\n']) < 0;
        return fileName && text.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? text : null;
    }

    /// <summary>libretro names thumbnails after the No-Intro name, with <c>&amp;*/:`&lt;&gt;?\|"</c> replaced by <c>_</c>.</summary>
    public static string CoverUrl(CatalogEntry game)
    {
        string repo = game.Platform == GamePlatform.GameBoyColor ? "Nintendo_-_Game_Boy_Color" : "Nintendo_-_Game_Boy";
        string file = ThumbnailUnsafe().Replace(game.Name, "_") + ".png";
        return $"{ThumbnailBase}{repo}/master/Named_Boxarts/{Uri.EscapeDataString(file)}";
    }

    /// <summary>
    /// A name for people: "Pokemon - Red Version (USA, Europe) (SGB Enhanced)" becomes "Pokemon - Red Version", and
    /// "Legend of Zelda, The - Link's Awakening (USA)" becomes "The Legend of Zelda - Link's Awakening".
    /// </summary>
    public static string FriendlyName(string name)
    {
        string bare = Tags().Replace(name, "").Trim();
        if (bare.Length == 0) return name.Trim();
        var article = MovedArticle().Match(bare);
        return article.Success ? $"{article.Groups[2].Value} {article.Groups[1].Value}{article.Groups[3].Value}" : bare;
    }

    /// <summary>
    /// A No-Intro style file name ("Tetris (World) (Rev 1).gb") gives a name, without GoodTools dump flags such as
    /// "[C][!]"; "tetris.gb" doesn't.
    /// </summary>
    public static string? NameFromFileName(string fileName)
    {
        string name = DumpFlags().Replace(Path.GetFileNameWithoutExtension(fileName), "").Trim();
        return name.Contains(" (", StringComparison.Ordinal) && name.EndsWith(')') ? name : null;
    }

    /// <summary>"POKEMON RED" becomes "Pokemon Red"; header titles are upper case and cut to 11–16 characters.</summary>
    public static string FromHeaderTitle(string title) =>
        System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(title.Replace('_', ' ').Trim().ToLowerInvariant());

    /// <summary>Reads a clrmamepro DAT: each <c>game (</c> block's name, keyed by its ROM's SHA-1.</summary>
    public static void ParseDat(TextReader reader, GamePlatform platform, Dictionary<string, CatalogEntry> into)
    {
        string? name = null;
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.AsSpan().Trim();
            if (trimmed.StartsWith("name \"") && name is null && trimmed.EndsWith("\""))
            {
                name = trimmed[6..^1].ToString();
            }
            else if (trimmed.StartsWith("rom (") && name is not null && Sha1Field().Match(line) is { Success: true } sha1)
            {
                into.TryAdd(sha1.Groups[1].Value.ToLowerInvariant(), new CatalogEntry(name, platform));
            }
            else if (trimmed.SequenceEqual(")"))
            {
                name = null; // end of the game block
            }
        }
    }

    private async Task<Dictionary<string, CatalogEntry>> LoadAsync(CancellationToken cancel)
    {
        var games = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        // Color first: dual-mode cartridges are listed there, and the Color box art fits them.
        foreach (var (file, platform) in new[] { ("Nintendo - Game Boy Color.dat", GamePlatform.GameBoyColor), ("Nintendo - Game Boy.dat", GamePlatform.GameBoy) })
        {
            string path = await EnsureDatAsync(file, cancel).ConfigureAwait(false);
            using var reader = new StreamReader(path);
            ParseDat(reader, platform, games);
        }
        return games;
    }

    private async Task<string> EnsureDatAsync(string file, CancellationToken cancel)
    {
        string path = Path.Combine(cacheDir, file);
        bool fresh = File.Exists(path) && _time.GetUtcNow() - File.GetLastWriteTimeUtc(path) < MaxAge;
        if (fresh) return path;
        try
        {
            byte[] data = await http.GetByteArrayAsync(DatBase + Uri.EscapeDataString(file), cancel).ConfigureAwait(false);
            Directory.CreateDirectory(cacheDir);
            await File.WriteAllBytesAsync(path + ".tmp", data, cancel).ConfigureAwait(false);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (HttpRequestException) when (File.Exists(path))
        {
            // Offline: the stale copy still knows every game it knew last month.
        }
        return path;
    }

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]")]
    private static partial Regex Tags();

    [GeneratedRegex(@"^(.*?), (The|A|An)( - .*)?$")]
    private static partial Regex MovedArticle();

    [GeneratedRegex(@"(\s*\[[^\]]*\])+$")]
    private static partial Regex DumpFlags();

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex FirstTag();

    [GeneratedRegex(@"sha1 ([0-9A-Fa-f]{40})")]
    private static partial Regex Sha1Field();

    [GeneratedRegex(@"[&*/:`<>?\\|""]")]
    private static partial Regex ThumbnailUnsafe();
}
