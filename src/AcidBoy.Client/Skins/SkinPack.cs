using System.IO.Compression;

namespace AcidBoy.Client.Skins;

/// <summary>A parsed skin and a way to read its image files.</summary>
public sealed class SkinPack
{
    /// <summary>The largest pack, unpacked.</summary>
    public const long MaxBytes = 20 * 1024 * 1024;

    /// <summary>The most files a pack may hold.</summary>
    public const int MaxFiles = 256;

    public const string ManifestName = "skin.json";

    private readonly Func<string, byte[]?> _read;

    private SkinPack(SkinDefinition definition, Func<string, byte[]?> read)
    {
        Definition = definition;
        _read = read;
    }

    public SkinDefinition Definition { get; }

    /// <summary>The bytes of a file the skin names, or null if it can't be read.</summary>
    public byte[]? Read(string name) => SkinParser.NormalizePath(name) is { } path ? _read(path) : null;

    /// <summary>A pack held in memory: <c>skin.json</c> and the files it names, by their paths in the pack.</summary>
    public static SkinPack FromFiles(IReadOnlyDictionary<string, byte[]> files)
    {
        if (!files.TryGetValue(ManifestName, out var manifest)) throw new SkinException("The skin has no skin.json.");
        using var json = new MemoryStream(manifest, writable: false);
        var definition = SkinParser.Parse(json, files.ContainsKey);
        return new SkinPack(definition, path => files.GetValueOrDefault(path));
    }

    /// <summary>An installed skin: a folder holding <c>skin.json</c> and its images.</summary>
    public static SkinPack FromDirectory(string directory)
    {
        string root = Path.GetFullPath(directory);
        string manifest = Path.Combine(root, ManifestName);
        if (!File.Exists(manifest)) throw new SkinException("The skin has no skin.json.");
        SkinDefinition definition;
        using (var json = File.OpenRead(manifest)) definition = SkinParser.Parse(json, path => Resolve(root, path) is { } file && File.Exists(file));
        return new SkinPack(definition, path =>
        {
            try { return Resolve(root, path) is { } file && File.Exists(file) ? File.ReadAllBytes(file) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        });
    }

    /// <summary>
    /// A pack from a zip file. <c>skin.json</c> may sit at the top or inside one folder (zipping a skin's folder
    /// does that). Refuses names that would leave the pack and packs over <see cref="MaxBytes"/> or <see cref="MaxFiles"/>.
    /// </summary>
    public static SkinPack FromZip(Stream zip) => FromFiles(ReadZip(zip));

    /// <summary>The files of a zipped pack by their path from the folder holding <c>skin.json</c>.</summary>
    internal static Dictionary<string, byte[]> ReadZip(Stream zip)
    {
        ZipArchive archive;
        try { archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { throw new SkinException("This isn't a zip file."); }

        using (archive)
        {
            var entries = new List<(string Path, ZipArchiveEntry Entry)>();
            try
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue; // a folder
                    string name = entry.FullName.Replace('\\', '/');
                    if (name.StartsWith("__MACOSX/", StringComparison.Ordinal) || Path.GetFileName(name) == ".DS_Store") continue;
                    string path = SkinParser.NormalizePath(name) ?? throw new SkinException($"The zip holds a file outside the skin (\"{entry.FullName}\").");
                    entries.Add((path, entry));
                    if (entries.Count > MaxFiles) throw new SkinException($"The skin has more than {MaxFiles} files.");
                }
            }
            catch (InvalidDataException) { throw new SkinException("The zip file is damaged."); }

            string prefix;
            if (entries.Exists(e => e.Path == ManifestName)) prefix = "";
            else
            {
                var nested = entries.Where(e => e.Path.Count(ch => ch == '/') == 1 && e.Path.EndsWith("/" + ManifestName, StringComparison.Ordinal)).ToList();
                if (nested.Count != 1) throw new SkinException("The zip has no skin.json.");
                prefix = nested[0].Path[..^ManifestName.Length];
            }

            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            long total = 0;
            foreach (var (path, entry) in entries)
            {
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                try
                {
                    // Counted while reading: a zip's own sizes can lie.
                    using var input = entry.Open();
                    using var output = new MemoryStream();
                    var buffer = new byte[81920];
                    int read;
                    while ((read = input.Read(buffer)) > 0)
                    {
                        total += read;
                        if (total > MaxBytes) throw new SkinException($"The skin is larger than {MaxBytes / (1024 * 1024)} MB unpacked.");
                        output.Write(buffer, 0, read);
                    }
                    files[path[prefix.Length..]] = output.ToArray();
                }
                catch (InvalidDataException) { throw new SkinException("The zip file is damaged."); }
            }
            return files;
        }
    }

    /// <summary>A pack path as a file under <paramref name="root"/>, or null if it would land outside it.</summary>
    internal static string? Resolve(string root, string path)
    {
        if (SkinParser.NormalizePath(path) is not { } normalized) return null;
        string full = Path.GetFullPath(Path.Combine(root, normalized));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.Ordinal) ? full : null;
    }
}
