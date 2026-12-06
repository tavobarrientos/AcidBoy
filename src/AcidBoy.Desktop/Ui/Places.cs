namespace AcidBoy.Desktop.Ui;

/// <summary>
/// The top level of the file browser on Linux and macOS: the home folder, removable media (SteamOS
/// mounts SD cards under <c>/run/media/&lt;user&gt;/</c>, older versions under <c>/run/media/</c>),
/// <c>/media</c>, <c>/mnt</c> and the root of the file system.
/// </summary>
internal static class Places
{
    public sealed record Place(string Label, string Path);

    /// <summary>The places on this machine.</summary>
    public static List<Place> Current() =>
        List(Subdirectories, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);

    /// <summary>
    /// Lists places using <paramref name="subdirectories"/>, which returns the full paths of a
    /// folder's subfolders (none when the folder is missing).
    /// </summary>
    public static List<Place> List(Func<string, IEnumerable<string>> subdirectories, string home, string? user)
    {
        var places = new List<Place> { new("Home", home) };
        var seen = new HashSet<string>(StringComparer.Ordinal) { home };

        void AddMounts(string root, string? skip)
        {
            foreach (string path in subdirectories(root).Order(StringComparer.Ordinal))
            {
                string name = System.IO.Path.GetFileName(path.TrimEnd('/'));
                if (name.Length == 0 || name.StartsWith('.') || path == skip || !seen.Add(path)) continue;
                places.Add(new Place($"{name}  ({root})", path));
            }
        }

        foreach (string root in new[] { "/run/media", "/media" })
        {
            string? userRoot = string.IsNullOrEmpty(user) ? null : $"{root}/{user}";
            if (userRoot is not null) AddMounts(userRoot, null); // SD cards and USB drives
            AddMounts(root, userRoot);
        }
        AddMounts("/mnt", null);
        if (OperatingSystem.IsMacOS()) AddMounts("/Volumes", "/Volumes/Macintosh HD");

        places.Add(new Place("File system  (/)", "/"));
        return places;
    }

    private static IEnumerable<string> Subdirectories(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetDirectories(path) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
