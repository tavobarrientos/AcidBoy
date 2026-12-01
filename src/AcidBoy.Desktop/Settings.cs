using System.Text.Json;
using System.Text.Json.Serialization;
using AcidBoy.Core;
using AcidBoy.Core.Hardware;
using AcidBoy.Desktop.Input;
using AcidBoy.Desktop.Video;
using Raylib_cs;

namespace AcidBoy.Desktop;

/// <summary>Actions that can be bound to keyboard keys and gamepad controls.</summary>
public enum InputAction
{
    Right, Left, Up, Down, A, B, Select, Start,
    FastForward, Pause, Reset, ToggleBorder, Fullscreen, SwitchLinkSide, Chat,
}

/// <summary>Named DMG color schemes offered in the settings screen.</summary>
internal static class DmgPalettes
{
    public static readonly (string Name, uint[] Colors)[] All =
    [
        ("Green", Ppu.GreenPalette),
        ("Gray", Ppu.GrayPalette),
        ("Pocket", [Ppu.Rgb(0xC4, 0xCF, 0xA1), Ppu.Rgb(0x8B, 0x95, 0x6D), Ppu.Rgb(0x4D, 0x53, 0x3C), Ppu.Rgb(0x1F, 0x1F, 0x1F)]),
        ("Light", [Ppu.Rgb(0xD8, 0xF8, 0xF0), Ppu.Rgb(0x6C, 0xC8, 0xB8), Ppu.Rgb(0x2C, 0x80, 0x78), Ppu.Rgb(0x0C, 0x30, 0x30)]),
    ];

    public static uint[] Get(string name) =>
        All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Colors ?? Ppu.GreenPalette;
}

/// <summary>
/// User preferences persisted as JSON in the per-user configuration folder:
/// Windows <c>%APPDATA%\AcidBoy</c>, macOS <c>~/Library/Application Support/AcidBoy</c>,
/// Linux <c>~/.config/AcidBoy</c>.
/// </summary>
internal sealed class Settings
{
    public const int MaxRecentRoms = 10;
    public const string DefaultOnlineServer = "http://localhost:5280/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>"auto" or a hardware model short name (dmg, mgb, cgb, agb, sgb, sgb2).</summary>
    public string Model { get; set; } = "auto";
    public string DmgPalette { get; set; } = "Green";
    public bool SgbBorder { get; set; } = true;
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
    public int LinkPort { get; set; } = Link.NetworkLink.DefaultPort;
    /// <summary>The last address joined ("host" or "host:port").</summary>
    public string LinkAddress { get; set; } = "";
    /// <summary>Let linked consoles drift further apart, for high-latency (internet) connections.</summary>
    public bool LinkInternetSync { get; set; }
    /// <summary>The AcidBoy Online server (lobby, accounts and link relay).</summary>
    public string OnlineServerUrl { get; set; } = DefaultOnlineServer;
    /// <summary>Keeps the player signed in to <see cref="OnlineServerUrl"/>; see <see cref="Online.SecretProtector"/>.</summary>
    public string? OnlineRefreshToken { get; set; }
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
        [InputAction.FastForward] = [KeyboardKey.Tab],
        [InputAction.Pause] = [KeyboardKey.P],
        [InputAction.Reset] = [KeyboardKey.R],
        [InputAction.ToggleBorder] = [KeyboardKey.B],
        [InputAction.Fullscreen] = [KeyboardKey.F11],
        [InputAction.SwitchLinkSide] = [KeyboardKey.F2],
        [InputAction.Chat] = [KeyboardKey.T],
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
        [InputAction.FastForward] = [PadInput.RightShoulder, PadInput.RightTrigger],
        [InputAction.Pause] = [],
        [InputAction.Reset] = [],
        [InputAction.ToggleBorder] = [],
        [InputAction.Fullscreen] = [],
        [InputAction.SwitchLinkSide] = [],
        [InputAction.Chat] = [],
    };

    public PadInput[] PadInputsFor(InputAction action) =>
        PadBindings.TryGetValue(action, out var inputs) ? inputs : [];

    public HardwareModel? GetModel() =>
        Model.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : HardwareModel.FromName(Model);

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
        if (GetModel() is null) Model = "auto";
        KeyBindings ??= [];
        foreach (var (action, keys) in DefaultKeyBindings())
            KeyBindings.TryAdd(action, keys);
        PadBindings ??= [];
        foreach (var (action, inputs) in DefaultPadBindings())
            PadBindings.TryAdd(action, inputs);
        StickThreshold = Math.Clamp(StickThreshold, 20, 90);
        if (LinkPort is < 1 or > 65535) LinkPort = Link.NetworkLink.DefaultPort;
        LinkAddress ??= "";
        if (ParseServerUrl(OnlineServerUrl) is not { } server) OnlineServerUrl = DefaultOnlineServer;
        else OnlineServerUrl = server.AbsoluteUri;
        if (string.IsNullOrWhiteSpace(OnlineRefreshToken)) OnlineRefreshToken = null;
        ControllerPlayers ??= [];
        RecentRoms ??= [];
    }

    /// <summary>An http(s) server address ("host", "host:port" or a full URL), or null if invalid.</summary>
    public static Uri? ParseServerUrl(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.Host.Length == 0)
            return null;
        // A trailing slash makes relative paths ("auth/dev") resolve under the server's base path.
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }

    private static string ConfigDirectory()
    {
        string root = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); // %APPDATA% or ~/.config
        return Path.Combine(root, "AcidBoy");
    }
}
