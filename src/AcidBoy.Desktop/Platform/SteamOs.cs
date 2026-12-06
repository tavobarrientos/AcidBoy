namespace AcidBoy.Desktop.Platform;

/// <summary>
/// Detects SteamOS and the Steam Deck's Gaming Mode (gamescope), where the app starts fullscreen and
/// is driven by a controller only. The environment and files are read through delegates so the
/// rules can be tested anywhere.
/// </summary>
internal sealed class SteamOs(Func<string, string?> environment, Func<string, string?> readFile)
{
    public const string OsReleasePath = "/etc/os-release";

    /// <summary>The running system.</summary>
    public static SteamOs Current { get; } = new(Environment.GetEnvironmentVariable, ReadFileOrNull);

    /// <summary>The system is SteamOS (Steam Deck, or SteamOS on other hardware).</summary>
    public bool IsSteamOs => OperatingSystem.IsLinux() && OsReleaseId(readFile(OsReleasePath)) == "steamos";

    /// <summary>
    /// Running inside gamescope, the compositor of Gaming Mode (and of some other Steam setups): the
    /// window always fills the screen and there may be no keyboard.
    /// </summary>
    public bool IsGamingMode =>
        string.Equals(environment("XDG_CURRENT_DESKTOP"), "gamescope", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrEmpty(environment("GAMESCOPE_WAYLAND_DISPLAY"));

    /// <summary>Steam says it runs on a Steam Deck (Steam sets SteamDeck=1 for games it starts).</summary>
    public bool IsSteamDeck => environment("SteamDeck") == "1";

    /// <summary>Started by Steam (for example as a non-Steam game).</summary>
    public bool RunningUnderSteam =>
        !string.IsNullOrEmpty(environment("SteamGameId")) || !string.IsNullOrEmpty(environment("SteamAppId"));

    /// <summary>The <c>ID</c> field of an os-release file, lowercase and unquoted, or null.</summary>
    public static string? OsReleaseId(string? osRelease)
    {
        if (osRelease is null) return null;
        foreach (string raw in osRelease.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("ID=", StringComparison.Ordinal)) continue;
            return line[3..].Trim().Trim('"', '\'').ToLowerInvariant();
        }
        return null;
    }

    private static string? ReadFileOrNull(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
