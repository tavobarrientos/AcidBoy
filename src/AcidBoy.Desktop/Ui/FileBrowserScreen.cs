namespace AcidBoy.Desktop.Ui;

/// <summary>
/// Cross-platform file picker: lists folders and ROMs (.gb, .gbc, .sgb, .gba), files of given extensions (save states),
/// or every file (the GBA BIOS); or, made with <see cref="ChooseFolder"/>, only folders, with a "Use this folder" item.
/// Going up from the top shows the drives on Windows, and places (home, SD cards and other mounts) elsewhere. Type a
/// letter to jump to matching entries; Backspace (controller: X) goes to the parent folder, and the controller's Y goes
/// straight to the drives or places.
/// </summary>
internal sealed class FileBrowserScreen : MenuScreen
{
    private static readonly IReadOnlyList<string> RomExtensions = [".gb", ".gbc", ".sgb", ".cgb", ".gba"];

    /// <summary>The first item of a folder in folder mode.</summary>
    public const string UseFolderLabel = "Use this folder";

    private readonly Action<string> _onFileChosen;
    private readonly IReadOnlyList<string>? _extensions; // null = every file
    private readonly string _emptyLabel;
    private readonly Action<string>? _onFolderChosen; // folder mode: no files listed
    private string? _directory; // null = drive list (Windows) or places (elsewhere)
    private string? _error;
    private bool _padHelp;
    private string _padHelpText = "";

    /// <param name="everyFile">Lists every file instead of only ROMs.</param>
    public FileBrowserScreen(string? startDirectory, Action<string> onFileChosen, string title = "Open ROM", bool everyFile = false)
        : this(startDirectory, onFileChosen, title, everyFile ? null : RomExtensions,
            everyFile ? "(no files or folders here)" : "(no ROMs or folders here)", onFolderChosen: null)
    {
    }

    /// <summary>Lists folders and the files with one of <paramref name="extensions"/> (".state").</summary>
    /// <param name="emptyLabel">Shown in a folder with neither: "(no states or folders here)".</param>
    public FileBrowserScreen(string? startDirectory, Action<string> onFileChosen, string title, IReadOnlyList<string> extensions,
        string emptyLabel)
        : this(startDirectory, onFileChosen, title, extensions, emptyLabel, onFolderChosen: null)
    {
    }

    private FileBrowserScreen(string? startDirectory, Action<string> onFileChosen, string title, IReadOnlyList<string>? extensions,
        string emptyLabel, Action<string>? onFolderChosen)
        : base(title)
    {
        _onFileChosen = onFileChosen;
        _extensions = extensions;
        _emptyLabel = emptyLabel;
        _onFolderChosen = onFolderChosen;
        _directory = startDirectory is not null && Directory.Exists(startDirectory)
            ? Path.GetFullPath(startDirectory)
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <summary>
    /// A folder picker: folders only, each opened with "Use this folder" first (selected), which calls
    /// <paramref name="onFolderChosen"/> with the folder shown. The list of drives or places has no such item.
    /// </summary>
    public static FileBrowserScreen ChooseFolder(string? startDirectory, Action<string> onFolderChosen, string title) =>
        new(startDirectory, _ => { }, title, [], "(no folders here)", onFolderChosen);

    private static string TopName => OperatingSystem.IsWindows() ? "Drives" : "Places";

    public override string? Subtitle => _error ?? _directory ?? TopName;

    protected override bool SubtitleIsPath => _error is null;

    protected override string HelpText => _padHelp ? _padHelpText : _onFolderChosen is null
        ? "Enter: open   Backspace: parent folder   Type: jump   Esc: back"
        : "Enter: open or use   Backspace: parent folder   Type: jump   Esc: back";

    public override void OnShow()
    {
        if (Items.Count == 0) Navigate(_directory, selectName: null);
    }

    protected override bool HandleInput(MenuSystem menu, UiInput input)
    {
        _padHelp = input.LastInputWasPad;
        if (_padHelp)
            _padHelpText = $"{input.PadConfirmName}: {(_onFolderChosen is null ? "open" : "open or use")}   " +
                           $"{input.PadName(Input.PadInput.West)}: parent folder   " +
                           $"{input.PadName(Input.PadInput.North)}: {TopName.ToLowerInvariant()}   {input.PadCancelName}: back";
        if (input.PadNorth)
        {
            if (_directory is not null) Navigate(null, _directory);
            return true;
        }
        if (input.Parent)
        {
            GoUp();
            return true;
        }

        if (input.Typed is { } c && !char.IsWhiteSpace(c))
        {
            JumpTo(c);
            return true;
        }
        return false;
    }

    private void GoUp()
    {
        if (_directory is null) return;
        string current = _directory;
        string? parent = Directory.GetParent(current)?.FullName;
        if (parent is not null) Navigate(parent, Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar)));
        else Navigate(null, current);
    }

    /// <summary>Selects the next entry (after the current one) whose name starts with <paramref name="c"/>.</summary>
    private void JumpTo(char c)
    {
        for (int i = 1; i <= Items.Count; i++)
        {
            int index = (Selected + i) % Items.Count;
            string label = Items[index].Label.TrimStart('[');
            if (label.Length > 0 && char.ToUpperInvariant(label[0]) == char.ToUpperInvariant(c))
            {
                Selected = index;
                EnsureVisible();
                return;
            }
        }
    }

    private void Navigate(string? directory, string? selectName)
    {
        var items = new List<MenuItem>();
        try
        {
            if (directory is null && OperatingSystem.IsWindows())
            {
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                {
                    string root = drive.RootDirectory.FullName;
                    string label = string.IsNullOrEmpty(drive.VolumeLabel) ? root : $"{root}  ({drive.VolumeLabel})";
                    items.Add(new MenuItem { Label = label, Activate = () => Navigate(root, null) });
                }
            }
            else if (directory is null)
            {
                // Select the place the browser came from (the SD card when leaving a folder on it).
                string? from = selectName;
                int best = -1;
                foreach (var place in Places.Current())
                {
                    string path = place.Path;
                    items.Add(new MenuItem { Label = place.Label, Hint = path, Activate = () => Navigate(path, null) });
                    bool contains = from is not null && (from == path || from.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal));
                    if (contains && path.Length > best)
                    {
                        best = path.Length;
                        selectName = place.Label;
                    }
                }
            }
            else
            {
                var info = new DirectoryInfo(directory);
                if (_onFolderChosen is { } chosen)
                {
                    string here = directory;
                    items.Add(new MenuItem { Label = UseFolderLabel, Hint = here, Activate = () => chosen(here) });
                }
                items.Add(new MenuItem { Label = "..", Hint = "Parent folder", Activate = GoUp });

                foreach (var dir in info.EnumerateDirectories()
                             .Where(d => !IsHidden(d))
                             .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                {
                    string path = dir.FullName;
                    items.Add(new MenuItem { Label = dir.Name + "/", Activate = () => Navigate(path, null) });
                }

                foreach (var file in _onFolderChosen is not null ? Enumerable.Empty<FileInfo>() : info.EnumerateFiles()
                             .Where(f => !IsHidden(f) && (_extensions is null || _extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)))
                             .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                {
                    string path = file.FullName;
                    long kib = Math.Max(1, file.Length / 1024);
                    items.Add(new MenuItem
                    {
                        Label = file.Name,
                        Value = () => kib >= 1024 ? $"{kib / 1024} MiB" : $"{kib} KiB",
                        Activate = () => _onFileChosen(path),
                    });
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            _error = $"Cannot open {directory}: {ex.Message}";
            return; // stay in the current folder
        }

        _error = null;
        _directory = directory;
        Items.Clear();
        Items.AddRange(items);
        if (Items.All(i => i.Label is ".." or UseFolderLabel)) // nothing listed but the way up and the choice
            Items.Add(new MenuItem { Label = _emptyLabel, Enabled = () => false });

        ResetScroll();
        Selected = selectName is null ? 0 : Math.Max(0, Items.FindIndex(i => i.Label.TrimEnd('/') == selectName || i.Label.StartsWith(selectName, StringComparison.Ordinal)));
        if (selectName is null && _onFolderChosen is null && Items.Count > 1 && Items[0].Label == ".." && Items[1].IsEnabled)
            Selected = 1; // not the "(nothing here)" line: Enter goes back up
        EnsureVisible();
    }

    private static bool IsHidden(FileSystemInfo info) =>
        info.Name.StartsWith('.') || (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
}
