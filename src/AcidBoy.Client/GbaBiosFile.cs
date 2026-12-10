namespace AcidBoy.Client;

/// <summary>
/// The optional Game Boy Advance BIOS file both apps let the player choose (<c>EmulatorOptions.GbaBiosPath</c>).
/// Only the size is checked: the repository holds no data from Nintendo's BIOS, not even a hash. Without a file, or
/// when the chosen one is gone or has the wrong size, the GBA core runs its built-in (HLE) BIOS.
/// </summary>
public static class GbaBiosFile
{
    /// <summary>The GBA BIOS is a 16 KB ROM.</summary>
    public const int Size = 16 * 1024;

    /// <summary>Checks a file to use as the BIOS: null when it can be used, otherwise why not, worded for the player.</summary>
    public static string? Validate(string path)
    {
        string name = Path.GetFileName(path);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return $"{name} was not found";
            return file.Length == Size ? null : SizeError(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"{name} can't be read: {ex.Message}";
        }
    }

    /// <summary>
    /// Resolves the configured BIOS when a game is loaded: the path to pass to the core, or null for the built-in BIOS,
    /// with a message to show the player when a configured file can't be used. Nothing configured gives no message.
    /// </summary>
    public static GbaBiosChoice Resolve(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath)) return default;
        return Validate(configuredPath) is { } error
            ? new GbaBiosChoice(null, $"GBA BIOS: {error}; using the built-in BIOS")
            : new GbaBiosChoice(configuredPath, null);
    }

    /// <summary>
    /// Copies a BIOS chosen from a stream (the phone's file picker) to <paramref name="destinationPath"/>, creating its
    /// folder. Returns null when copied, otherwise why not; a stream of the wrong size leaves the destination untouched.
    /// </summary>
    public static async Task<string?> InstallAsync(Stream source, string name, string destinationPath, CancellationToken cancellationToken = default)
    {
        var data = new byte[Size + 1];
        int length = 0;
        int read;
        while (length < data.Length && (read = await source.ReadAsync(data.AsMemory(length), cancellationToken).ConfigureAwait(false)) > 0)
            length += read;
        if (length != Size) return SizeError(name);

        string? folder = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (folder is not null) Directory.CreateDirectory(folder);
        string temporary = destinationPath + ".tmp";
        await File.WriteAllBytesAsync(temporary, data.AsMemory(0, Size), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, destinationPath, overwrite: true);
        return null;
    }

    private static string SizeError(string name) => $"{name} is not a GBA BIOS: it must be exactly 16 KB ({Size} bytes)";
}

/// <summary>What <see cref="GbaBiosFile.Resolve"/> chose: a BIOS file (null: the built-in one) and a message for the player.</summary>
public readonly record struct GbaBiosChoice(string? Path, string? Message);
