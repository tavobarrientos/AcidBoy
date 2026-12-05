namespace AcidBoy.Client.Skins;

/// <summary>Which skin a game uses: its own choice, else its console's, else the global one, else the app's default.</summary>
public static class SkinChoice
{
    /// <summary>The app's own look, drawn in code; always available.</summary>
    public const string Default = "default";

    /// <summary>
    /// The first of <paramref name="gameSkin"/>, <paramref name="consoleSkin"/> and <paramref name="globalSkin"/> that
    /// is set and still <paramref name="exists"/> (a deleted skin falls through to the next choice), or <see cref="Default"/>.
    /// </summary>
    public static string Resolve(string? gameSkin, string? consoleSkin, string? globalSkin, Func<string, bool> exists)
    {
        foreach (string? choice in new[] { gameSkin, consoleSkin, globalSkin })
        {
            if (string.IsNullOrWhiteSpace(choice)) continue;
            if (choice == Default || exists(choice)) return choice;
        }
        return Default;
    }
}
