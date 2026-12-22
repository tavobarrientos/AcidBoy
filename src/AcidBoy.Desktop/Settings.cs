using System.Text.Json;
using System.Text.Json.Serialization;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Hardware;
using AcidBoy.Desktop.Input;
using AcidBoy.Desktop.Video;
using AcidBoy.Online;
using Raylib_cs;

namespace AcidBoy.Desktop;

/// <summary>
/// Actions that can be bound to keyboard keys and gamepad controls: the game's buttons (Right to R; L and R only on
/// Game Boy Advance games), then the emulator's hotkeys. Settings store the names, so new actions may go anywhere.
/// </summary>
public enum InputAction
{
    Right, Left, Up, Down, A, B, Select, Start, L, R,
    FastForward, Pause, Reset, ToggleBorder, Fullscreen, SwitchLinkSide, Chat,
    SaveState, LoadState, PreviousStateSlot, NextStateSlot,
}

internal static class InputActions
{
    /// <summary>True for the game's buttons, false for the emulator's hotkeys.</summary>
    public static bool IsGameButton(this InputAction action) => action <= InputAction.R;

    /// <summary>The action for a console button: the game buttons have the same order as <see cref="Button"/>.</summary>
    public static InputAction ForButton(Button button) => (InputAction)(int)button;
}

/// <summary>
/// User preferences persisted as JSON in the per-user configuration folder:
/// Windows <c>%APPDATA%\AcidBoy</c>, macOS <c>~/Library/Application Support/AcidBoy</c>,
/// Linux <c>~/.config/AcidBoy</c>.
/// </summary>
internal sealed class Settings
{
    public const int MaxRecentRoms = 10;
    /// <summary>What older versions shipped as the server; migrated only if the player signed in to it.</summary>
    private const string OldDefaultOnlineServer = "http://localhost:5280/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>"auto" or a hardware model short name (dmg, mgb, cgb, agb, sgb, sgb2).</summary>
    public string Model { get; set; } = "auto";
    public string DmgPalette { get; set; } = "Green";
    public bool SgbBorder { get; set; } = true;
    /// <summary>A Game Boy Advance BIOS file (16 KB) to boot GBA games with; null runs the built-in one.</summary>
    public string? GbaBiosPath { get; set; }
    public int WindowScale { get; set; } = 4;
    public bool Fullscreen { get; set; }
    public int Volume { get; set; } = 100;
    public int FastForwardSpeed { get; set; } = 5;
    public VideoFilter Filter { get; set; } = VideoFilter.None;
    /// <summary>Scanline / grid / CRT intensity, 0-100.</summary>
    public int EffectStrength { get; set; } = 60;
    public bool FrameBlending { get; set; }
    public bool ColorCorrection { get; set; }
    public Dictionary<InputAction, KeyboardKey[]> KeyBindings { get; set; } = DefaultKeyBindings();
    /// <summary>Gamepad controls per action, shared by every controller (positions, not labels).</summary>
    public Dictionary<InputAction, PadInput[]> PadBindings { get; set; } = DefaultPadBindings();
    /// <summary>How far (percent) a stick or trigger must move to count as pressed.</summary>
    public int StickThreshold { get; set; } = 50;
    public bool Rumble { get; set; } = true;
    /// <summary>Last player (0-3) of each controller, by <see cref="IGamepad.Identity"/>.</summary>
    public Dictionary<string, int> ControllerPlayers { get; set; } = [];
    /// <summary>TCP port for hosting link-cable games.</summary>
    public int LinkPort { get; set; } = NetworkLink.DefaultPort;
    /// <summary>The last address joined ("host" or "host:port").</summary>
    public string LinkAddress { get; set; } = "";
    /// <summary>Let linked consoles drift further apart, for high-latency (internet) connections.</summary>
    public bool LinkInternetSync { get; set; }
    /// <summary>
    /// Offer a fast (mirrored) network link, used when both players run the same game (Game Boy or Game Boy Advance);
    /// off means classic links, except GBA links online and over Bluetooth, which are always fast.
    /// </summary>
    public bool FastNetworkLink { get; set; } = true;
    /// <summary>AcidBoy Online servers the player added (anyone can run one), each with its own sign-in.</summary>
    public List<SavedServer> OnlineServers { get; set; } = [];
    /// <summary>URL of the server in use, one of <see cref="OnlineServers"/>; null until one is added.</summary>
    public string? OnlineCurrentServer { get; set; }

    /// <summary>Before the server list: the one server. Read once by <see cref="Normalize"/>, then dropped.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OnlineServerUrl { get; set; }
    /// <summary>Before the server list: the sign-in for <see cref="OnlineServerUrl"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OnlineRefreshToken { get; set; }
    /// <summary>The save-state slot the hotkeys save to and load from (1-9).</summary>
    public int StateSlot { get; set; } = 1;
    /// <summary>Write the automatic state when a game closes and offer to resume from it when the game opens.</summary>
    public bool AutoResume { get; set; } = true;
    /// <summary>Where save states go, one folder per game; empty: <c>states</c> next to the settings file.</summary>
    public string StatesFolder { get; set; } = "";
    /// <summary>The folder states were last exported to (to move them to another device); empty: the Documents folder.</summary>
    public string StatesExportFolder { get; set; } = "";

    /// <summary>The folder save states go in (<see cref="StatesFolder"/> or its default).</summary>
    public string StatesRoot(string? settingsPath = null) =>
        string.IsNullOrWhiteSpace(StatesFolder)
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath ?? FilePath))!, "states")
            : StatesFolder;

    public List<string> RecentRoms { get; set; } = [];
    public string? LastRomDirectory { get; set; }

    public static string FilePath { get; } = Path.Combine(ConfigDirectory(), "settings.json");

    public static Dictionary<InputAction, KeyboardKey[]> DefaultKeyBindings() => new()
    {
        [InputAction.Right] = [KeyboardKey.Right],
        [InputAction.Left] = [KeyboardKey.Left],
        [InputAction.Up] = [KeyboardKey.Up],
        [InputAction.Down] = [KeyboardKey.Down],
        [InputAction.A] = [KeyboardKey.X],
        [InputAction.B] = [KeyboardKey.Z],
        [InputAction.Select] = [KeyboardKey.Backspace, KeyboardKey.RightShift],
        [InputAction.Start] = [KeyboardKey.Enter],
        [InputAction.L] = [KeyboardKey.A],
        [InputAction.R] = [KeyboardKey.S],
        [InputAction.FastForward] = [KeyboardKey.Tab],
        [InputAction.Pause] = [KeyboardKey.P],
        [InputAction.Reset] = [KeyboardKey.R],
        [InputAction.ToggleBorder] = [KeyboardKey.B],
        [InputAction.Fullscreen] = [KeyboardKey.F11],
        [InputAction.SwitchLinkSide] = [KeyboardKey.F2],
        [InputAction.Chat] = [KeyboardKey.T],
        [InputAction.SaveState] = [KeyboardKey.F5],
        [InputAction.LoadState] = [KeyboardKey.F8],
        [InputAction.PreviousStateSlot] = [KeyboardKey.F6],
        [InputAction.NextStateSlot] = [KeyboardKey.F7],
    };

    /// <summary>
    /// Game Boy A/B follow the console's layout: A is the right face button, B the bottom (and
    /// left) one. That also matches the printed A/B on Nintendo controllers.
    /// </summary>
    public static Dictionary<InputAction, PadInput[]> DefaultPadBindings() => new()
    {
        [InputAction.Right] = [PadInput.DpadRight, PadInput.LeftStickRight],
        [InputAction.Left] = [PadInput.DpadLeft, PadInput.LeftStickLeft],
        [InputAction.Up] = [PadInput.DpadUp, PadInput.LeftStickUp],
        [InputAction.Down] = [PadInput.DpadDown, PadInput.LeftStickDown],
        [InputAction.A] = [PadInput.East],
        [InputAction.B] = [PadInput.South, PadInput.West],
        [InputAction.Select] = [PadInput.Back],
        [InputAction.Start] = [PadInput.Start],
        // The shoulders also fast-forward; on Game Boy Advance games they are L and R instead (InputManager).
        [InputAction.L] = [PadInput.LeftShoulder],
        [InputAction.R] = [PadInput.RightShoulder],
        [InputAction.FastForward] = [PadInput.RightShoulder, PadInput.RightTrigger],
        [InputAction.Pause] = [],
        [InputAction.Reset] = [],
        [InputAction.ToggleBorder] = [],
        [InputAction.Fullscreen] = [],
        [InputAction.SwitchLinkSide] = [],
        [InputAction.Chat] = [],
        [InputAction.SaveState] = [],
        [InputAction.LoadState] = [],
        [InputAction.PreviousStateSlot] = [],
        [InputAction.NextStateSlot] = [],
    };

    public PadInput[] PadInputsFor(InputAction action) =>
        PadBindings.TryGetValue(action, out var inputs) ? inputs : [];

    public HardwareModel? GetModel() => HardwareModels.Parse(Model);

    public KeyboardKey[] KeysFor(InputAction action) =>
        KeyBindings.TryGetValue(action, out var keys) ? keys : [];

    public void AddRecentRom(string path)
    {
        string full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        RecentRoms.RemoveAll(p => string.Equals(p, full, comparison));
        RecentRoms.Insert(0, full);
        if (RecentRoms.Count > MaxRecentRoms) RecentRoms.RemoveRange(MaxRecentRoms, RecentRoms.Count - MaxRecentRoms);
        LastRomDirectory = Path.GetDirectoryName(full);
    }

    /// <summary>
    /// Restores every preference except the recent-ROM history, controller-to-player assignments,
    /// link addresses and the online server and sign-in.
    /// </summary>
    public void RestoreDefaults()
    {
        var defaults = new Settings();
        Model = defaults.Model;
        DmgPalette = defaults.DmgPalette;
        SgbBorder = defaults.SgbBorder;
        GbaBiosPath = defaults.GbaBiosPath;
        WindowScale = defaults.WindowScale;
        Fullscreen = defaults.Fullscreen;
        Volume = defaults.Volume;
        FastForwardSpeed = defaults.FastForwardSpeed;
        Filter = defaults.Filter;
        EffectStrength = defaults.EffectStrength;
        FrameBlending = defaults.FrameBlending;
        ColorCorrection = defaults.ColorCorrection;
        KeyBindings = DefaultKeyBindings();
        PadBindings = DefaultPadBindings();
        StickThreshold = defaults.StickThreshold;
        Rumble = defaults.Rumble;
        LinkInternetSync = defaults.LinkInternetSync;
        FastNetworkLink = defaults.FastNetworkLink;
        StateSlot = defaults.StateSlot;
        AutoResume = defaults.AutoResume;
        StatesFolder = defaults.StatesFolder;
        StatesExportFolder = defaults.StatesExportFolder;
    }

    /// <summary>Loads settings, falling back to defaults if the file is missing or unreadable.</summary>
    public static Settings Load(string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (File.Exists(path))
            {
                var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions);
                if (settings is not null)
                {
                    settings.Normalize();
                    return settings;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Ignoring unreadable settings file '{path}': {ex.Message}");
        }
        return new Settings();
    }

    public void Save(string? path = null)
    {
        path ??= FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
            // The file may hold the online sign-in token; on Windows it is DPAPI-encrypted instead.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not save settings to '{path}': {ex.Message}");
        }
    }

    /// <summary>Clamps values and fills in bindings missing from older or hand-edited files.</summary>
    private void Normalize()
    {
        WindowScale = Math.Clamp(WindowScale, 1, 10);
        Volume = Math.Clamp(Volume, 0, 100);
        FastForwardSpeed = Math.Clamp(FastForwardSpeed, 2, 10);
        EffectStrength = Math.Clamp(EffectStrength, 0, 100);
        if (!Enum.IsDefined(Filter)) Filter = VideoFilter.None;
        if (!HardwareModels.IsValid(Model)) Model = HardwareModels.Auto;
        if (string.IsNullOrWhiteSpace(GbaBiosPath)) GbaBiosPath = null;
        KeyBindings ??= [];
        foreach (var (action, keys) in DefaultKeyBindings())
            KeyBindings.TryAdd(action, keys);
        PadBindings ??= [];
        foreach (var (action, inputs) in DefaultPadBindings())
            PadBindings.TryAdd(action, inputs);
        StickThreshold = Math.Clamp(StickThreshold, 20, 90);
        if (LinkPort is < 1 or > 65535) LinkPort = NetworkLink.DefaultPort;
        LinkAddress ??= "";
        NormalizeServers();
        ControllerPlayers ??= [];
        RecentRoms ??= [];
        StateSlot = Math.Clamp(StateSlot, 1, 9);
        StatesFolder = StatesFolder?.Trim() ?? "";
        StatesExportFolder = StatesExportFolder?.Trim() ?? "";
    }

    private void NormalizeServers()
    {
        OnlineServers ??= [];
        // One server and its sign-in from before the list: keep it unless it is the old default
        // nobody signed in to.
        if (ParseServerUrl(OnlineServerUrl) is { } legacy
            && (legacy.AbsoluteUri != OldDefaultOnlineServer || !string.IsNullOrWhiteSpace(OnlineRefreshToken))
            && FindServer(legacy) is null)
        {
            OnlineServers.Insert(0, new SavedServer { Url = legacy.AbsoluteUri, RefreshToken = OnlineRefreshToken });
            OnlineCurrentServer ??= legacy.AbsoluteUri;
        }
        OnlineServerUrl = null;
        OnlineRefreshToken = null;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        OnlineServers = OnlineServers
            .Where(s => s is not null && ParseServerUrl(s.Url) is not null)
            .Select(s =>
            {
                s.Url = ParseServerUrl(s.Url)!.AbsoluteUri;
                if (string.IsNullOrWhiteSpace(s.RefreshToken)) s.RefreshToken = null;
                if (string.IsNullOrWhiteSpace(s.Name)) s.Name = null;
                return s;
            })
            .Where(s => seen.Add(s.Url))
            .ToList();
        OnlineCurrentServer = ParseServerUrl(OnlineCurrentServer) is { } current && FindServer(current) is { } entry
            ? entry.Url
            : OnlineServers.FirstOrDefault()?.Url;
    }

    /// <summary>The saved server with this address, if any.</summary>
    public SavedServer? FindServer(Uri server) =>
        OnlineServers.FirstOrDefault(s => string.Equals(s.Url, server.AbsoluteUri, StringComparison.OrdinalIgnoreCase));

    /// <summary>The server in use, if one was added.</summary>
    public SavedServer? CurrentServer =>
        ParseServerUrl(OnlineCurrentServer) is { } current ? FindServer(current) : null;

    /// <summary>Adds a server (or updates its name) and makes it the current one.</summary>
    public SavedServer AddServer(Uri server, string? name)
    {
        var entry = FindServer(server);
        if (entry is null)
        {
            entry = new SavedServer { Url = server.AbsoluteUri };
            OnlineServers.Add(entry);
        }
        if (!string.IsNullOrWhiteSpace(name)) entry.Name = name;
        OnlineCurrentServer = entry.Url;
        return entry;
    }

    /// <summary>Forgets a server and its sign-in; another one becomes current if it was.</summary>
    public void RemoveServer(Uri server)
    {
        OnlineServers.RemoveAll(s => string.Equals(s.Url, server.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        if (CurrentServer is null) OnlineCurrentServer = OnlineServers.FirstOrDefault()?.Url;
    }

    /// <inheritdoc cref="OnlineClient.ParseServerUrl"/>
    public static Uri? ParseServerUrl(string? text) => OnlineClient.ParseServerUrl(text);

    private static string ConfigDirectory()
    {
        string root = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); // %APPDATA% or ~/.config
        return Path.Combine(root, "AcidBoy");
    }
}

/// <summary>An AcidBoy Online server in the player's list.</summary>
internal sealed class SavedServer
{
    /// <summary>Canonical base URL (see <see cref="Settings.ParseServerUrl"/>).</summary>
    public string Url { get; set; } = "";

    /// <summary>The server's own name from its <c>/info</c>, for the list.</summary>
    public string? Name { get; set; }

    /// <summary>Keeps the player signed in to this server; see <see cref="Online.SecretProtector"/>.</summary>
    public string? RefreshToken { get; set; }
}
