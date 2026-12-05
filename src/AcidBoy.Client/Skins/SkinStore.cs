namespace AcidBoy.Client.Skins;

/// <summary>A skin the player can choose.</summary>
/// <param name="BuiltIn">Ships with the app (can't be deleted).</param>
public sealed record SkinInfo(string Id, string Name, string? Author, bool BuiltIn);

/// <summary>
/// The skins a player imported: one folder per skin, named by its id, under one root (<c>&lt;root&gt;/&lt;id&gt;/skin.json</c>).
/// Importing a skin with an id that is already installed replaces it. Some ids are <paramref name="reserved"/> for the
/// app's own skins and can't be imported.
/// </summary>
public sealed class SkinStore(string root, IEnumerable<string>? reserved = null)
{
    private const string TempPrefix = ".import-";
    private readonly HashSet<string> _reserved = new(reserved ?? [], StringComparer.Ordinal) { SkinChoice.Default };

    public string Root { get; } = Path.GetFullPath(root);

    /// <summary>The imported skins that still load, by name.</summary>
    public IReadOnlyList<SkinInfo> List()
    {
        if (!Directory.Exists(Root)) return [];
        var skins = new List<SkinInfo>();
        foreach (string directory in Directory.EnumerateDirectories(Root))
        {
            string id = Path.GetFileName(directory);
            if (!SkinParser.IsValidId(id) || _reserved.Contains(id)) continue; // also skips unfinished imports
            try
            {
                var definition = SkinPack.FromDirectory(directory).Definition;
                if (definition.Id == id) skins.Add(new SkinInfo(id, definition.Name, definition.Author, BuiltIn: false));
            }
            catch (Exception ex) when (ex is SkinException or IOException or UnauthorizedAccessException) { }
        }
        return skins.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public bool Contains(string id) =>
        SkinParser.IsValidId(id) && !_reserved.Contains(id) && File.Exists(Path.Combine(Root, id, SkinPack.ManifestName));

    /// <summary>An imported skin, or null if it isn't installed.</summary>
    /// <exception cref="SkinException">It is installed but no longer loads.</exception>
    public SkinPack? Load(string id) => Contains(id) ? SkinPack.FromDirectory(Path.Combine(Root, id)) : null;

    /// <summary>Checks a zipped pack and installs it, replacing an installed skin with the same id.</summary>
    /// <exception cref="SkinException">The pack can't be used; nothing changed.</exception>
    public SkinDefinition Import(Stream zip)
    {
        var files = SkinPack.ReadZip(zip);
        var definition = SkinPack.FromFiles(files).Definition; // checks it all before anything is written
        if (_reserved.Contains(definition.Id))
            throw new SkinException($"\"{definition.Id}\" is the id of one of AcidBoy's own skins; give the skin another id.");

        Directory.CreateDirectory(Root);
        CleanUnfinishedImports();
        string temp = Path.Combine(Root, TempPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            foreach (var (path, bytes) in files)
            {
                string file = SkinPack.Resolve(temp, path) ?? throw new SkinException($"\"{path}\" is outside the skin.");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
            }
            string target = Path.Combine(Root, definition.Id);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(temp, target);
            return definition;
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Removes an imported skin; false if it wasn't installed.</summary>
    public bool Delete(string id)
    {
        if (!SkinParser.IsValidId(id) || _reserved.Contains(id)) return false;
        string directory = Path.Combine(Root, id);
        if (!Directory.Exists(directory)) return false;
        Directory.Delete(directory, recursive: true);
        return true;
    }

    private void CleanUnfinishedImports()
    {
        foreach (string directory in Directory.EnumerateDirectories(Root, TempPrefix + "*"))
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
