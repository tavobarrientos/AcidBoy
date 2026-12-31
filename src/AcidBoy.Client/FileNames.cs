namespace AcidBoy.Client;

/// <summary>File names made from game titles, for files shared with other devices.</summary>
internal static class FileNames
{
    /// <summary>
    /// <paramref name="title"/> without what some system refuses in a file name, at most 80 characters;
    /// "AcidBoy" if nothing is left.
    /// </summary>
    public static string Clean(string title)
    {
        var name = new System.Text.StringBuilder(title.Length);
        foreach (char c in title)
            name.Append(c < ' ' || c == 0x7F || "<>:\"/\\|?*".Contains(c) ? ' ' : c);
        string clean = string.Join(' ', name.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > 80) clean = clean[..(char.IsHighSurrogate(clean[79]) ? 79 : 80)];
        clean = clean.Trim().TrimEnd('.', ' ').TrimStart('.');
        return clean.Length == 0 ? "AcidBoy" : clean;
    }
}
