using System.Text.Json;
using System.Text.Json.Serialization;
using AcidBoy.Client;
using AcidBoy.Client.Input;
using AcidBoy.Core;

namespace AcidBoy.Mobile;

/// <summary>The app's preferences, stored with MAUI <see cref="Preferences"/>. Defaults match the desktop app.</summary>
public static class MobileSettings
{
    public static string Palette
    {
        get => Preferences.Default.Get(nameof(Palette), "Green");
        set => Preferences.Default.Set(nameof(Palette), value);
    }

    public static bool Sound
    {
        get => Preferences.Default.Get(nameof(Sound), true);
        set => Preferences.Default.Set(nameof(Sound), value);
    }

    /// <summary>0 to 1.</summary>
    public static double Volume
    {
        get => Math.Clamp(Preferences.Default.Get(nameof(Volume), 1.0), 0, 1);
        set => Preferences.Default.Set(nameof(Volume), Math.Clamp(value, 0, 1));
    }

    /// <summary>Interframe blending (see <see cref="FrameBlender"/>).</summary>
    public static bool Blending
    {
        get => Preferences.Default.Get(nameof(Blending), false);
        set => Preferences.Default.Set(nameof(Blending), value);
    }

    /// <summary>Look up names and box art online (see <see cref="GameDatabase"/>).</summary>
    public static bool FindGameInfo
    {
        get => Preferences.Default.Get(nameof(FindGameInfo), true);
        set => Preferences.Default.Set(nameof(FindGameInfo), value);
    }

    /// <summary>A short tick when a touch button goes down.</summary>
    public static bool Haptics
    {
        get => Preferences.Default.Get(nameof(Haptics), true);
        set => Preferences.Default.Set(nameof(Haptics), value);
    }

    /// <summary>How visible the touch controls are, 0.2 to 1.</summary>
    public static double ControlsOpacity
    {
        get => Math.Clamp(Preferences.Default.Get(nameof(ControlsOpacity), 0.85), 0.2, 1);
        set => Preferences.Default.Set(nameof(ControlsOpacity), Math.Clamp(value, 0.2, 1));
    }

    /// <summary>The touch control for directions: the D-pad cross or a joystick.</summary>
    public static Game.DirectionControl Directions
    {
        get => Enum.TryParse(Preferences.Default.Get(nameof(Directions), nameof(Game.DirectionControl.DPad)), out Game.DirectionControl value)
               && Enum.IsDefined(value) ? value : Game.DirectionControl.DPad;
        set => Preferences.Default.Set(nameof(Directions), value.ToString());
    }

    /// <summary>The skin every game uses unless its console or the game itself has one (see <see cref="Client.Skins.SkinChoice"/>).</summary>
    public static string Skin
    {
        get => Preferences.Default.Get(nameof(Skin), Client.Skins.SkinChoice.Default) is { Length: > 0 } skin ? skin : Client.Skins.SkinChoice.Default;
        set
        {
            // GBA games keep the skin they have now: choosing a skin for all games later doesn't take their L and R away.
            if (!Preferences.Default.ContainsKey(nameof(SkinGameBoyAdvance))) SkinGameBoyAdvance = SkinGameBoyAdvance;
            Preferences.Default.Set(nameof(Skin), string.IsNullOrWhiteSpace(value) ? Client.Skins.SkinChoice.Default : value);
        }
    }

    /// <summary>The skin for Game Boy games; empty uses <see cref="Skin"/>.</summary>
    public static string SkinGameBoy
    {
        get => Preferences.Default.Get(nameof(SkinGameBoy), "");
        set => Preferences.Default.Set(nameof(SkinGameBoy), value ?? "");
    }

    /// <summary>The skin for Game Boy Color games; empty uses <see cref="Skin"/>.</summary>
    public static string SkinGameBoyColor
    {
        get => Preferences.Default.Get(nameof(SkinGameBoyColor), "");
        set => Preferences.Default.Set(nameof(SkinGameBoyColor), value ?? "");
    }

    /// <summary>The built-in skin Game Boy Advance games use until the player picks another.</summary>
    public const string DefaultGameBoyAdvanceSkin = "advance";

    /// <summary>
    /// The skin for Game Boy Advance games; empty uses <see cref="Skin"/>. Until it is set, GBA games get the built-in
    /// <see cref="DefaultGameBoyAdvanceSkin"/>, unless the player had already chosen a skin for all games (before this
    /// setting existed), which then applies to them too. Setting <see cref="Skin"/> fixes this choice first.
    /// </summary>
    public static string SkinGameBoyAdvance
    {
        get => Preferences.Default.ContainsKey(nameof(SkinGameBoyAdvance))
            ? Preferences.Default.Get(nameof(SkinGameBoyAdvance), "")
            : Preferences.Default.ContainsKey(nameof(Skin)) && Skin != Client.Skins.SkinChoice.Default ? "" : DefaultGameBoyAdvanceSkin;
        set => Preferences.Default.Set(nameof(SkinGameBoyAdvance), value ?? "");
    }

    /// <summary>The console's own skin choice, or empty.</summary>
    public static string SkinFor(GamePlatform platform) => platform switch
    {
        GamePlatform.GameBoyColor => SkinGameBoyColor,
        GamePlatform.GameBoyAdvance => SkinGameBoyAdvance,
        _ => SkinGameBoy,
    };

    /// <summary>Hide the touch controls while a controller is connected.</summary>
    public static bool HideControlsWithGamepad
    {
        get => Preferences.Default.Get(nameof(HideControlsWithGamepad), true);
        set => Preferences.Default.Set(nameof(HideControlsWithGamepad), value);
    }

    /// <summary>"auto" or a model's short name (see <see cref="HardwareModels"/>); applies when a game starts or resets.</summary>
    public static string Model
    {
        get
        {
            string model = Preferences.Default.Get(nameof(Model), HardwareModels.Auto);
            return HardwareModels.IsValid(model) ? model : HardwareModels.Auto;
        }
        set => Preferences.Default.Set(nameof(Model), HardwareModels.IsValid(value) ? value.ToLowerInvariant() : HardwareModels.Auto);
    }

    /// <summary>The Super Game Boy frame around the screen, on SGB models.</summary>
    public static bool SgbBorder
    {
        get => Preferences.Default.Get(nameof(SgbBorder), true);
        set => Preferences.Default.Set(nameof(SgbBorder), value);
    }

    public static VideoFilter Filter
    {
        get => Enum.TryParse(Preferences.Default.Get(nameof(Filter), nameof(VideoFilter.None)), out VideoFilter filter)
               && Enum.IsDefined(filter) ? filter : VideoFilter.None;
        set => Preferences.Default.Set(nameof(Filter), value.ToString());
    }

    /// <summary>How strong scanlines, the LCD grid and the CRT look are, 0.1 to 1.</summary>
    public static double EffectStrength
    {
        get => Math.Clamp(Preferences.Default.Get(nameof(EffectStrength), 0.6), 0.1, 1);
        set => Preferences.Default.Set(nameof(EffectStrength), Math.Clamp(value, 0.1, 1));
    }

    /// <summary>Softer colors like the Game Boy Color or Game Boy Advance screen, for color games.</summary>
    public static bool ColorCorrection
    {
        get => Preferences.Default.Get(nameof(ColorCorrection), false);
        set => Preferences.Default.Set(nameof(ColorCorrection), value);
    }

    /// <summary>Frames run per normal frame while fast-forward is held, 2 to 10.</summary>
    public static int FastForwardSpeed
    {
        get => Math.Clamp(Preferences.Default.Get(nameof(FastForwardSpeed), 5), 2, 10);
        set => Preferences.Default.Set(nameof(FastForwardSpeed), Math.Clamp(value, 2, 10));
    }

    /// <summary>
    /// Leaving a game saves a state in its auto slot, and opening it again offers to resume from there (see
    /// <c>SaveStateStore.AutoSlot</c>).
    /// </summary>
    public static bool AutoResume
    {
        get => Preferences.Default.Get(nameof(AutoResume), true);
        set => Preferences.Default.Set(nameof(AutoResume), value);
    }

    /// <summary>Rumble cartridges vibrate the phone.</summary>
    public static bool Rumble
    {
        get => Preferences.Default.Get(nameof(Rumble), true);
        set => Preferences.Default.Set(nameof(Rumble), value);
    }

    /// <summary>How far a controller's stick must move to count as a press, 0.2 to 0.9.</summary>
    public static double StickThreshold
    {
        get => Math.Clamp(Preferences.Default.Get(nameof(StickThreshold), 0.5), 0.2, 0.9);
        set => Preferences.Default.Set(nameof(StickThreshold), Math.Clamp(value, 0.2, 0.9));
    }

    /// <summary>What each controller input does; anything unreadable falls back to its default (see <see cref="Client.Input.PadBindings.Parse"/>).</summary>
    public static PadBindings PadBindings
    {
        get => PadBindings.Parse(Preferences.Default.Get(nameof(PadBindings), ""));
        set
        {
            // The defaults aren't stored, so they can change in a later version.
            if (value.Equals(PadBindings.Default)) Preferences.Default.Remove(nameof(PadBindings));
            else Preferences.Default.Set(nameof(PadBindings), value.Serialize());
        }
    }

    /// <summary>The TCP port to host a Wi-Fi link on, 1 to 65535 (the desktop's default).</summary>
    public static int LinkPort
    {
        get
        {
            int port = Preferences.Default.Get(nameof(LinkPort), AcidBoy.Client.Link.NetworkLink.DefaultPort);
            return port is >= 1 and <= 65535 ? port : AcidBoy.Client.Link.NetworkLink.DefaultPort;
        }
        set => Preferences.Default.Set(nameof(LinkPort), value is >= 1 and <= 65535 ? value : AcidBoy.Client.Link.NetworkLink.DefaultPort);
    }

    /// <summary>
    /// Offer a fast (mirrored) network link, used when both players run the same game (Game Boy or Game Boy Advance);
    /// off means classic links, except GBA links online and over Bluetooth (the desktop's "Network link" setting).
    /// </summary>
    public static bool FastNetworkLink
    {
        get => Preferences.Default.Get(nameof(FastNetworkLink), true);
        set => Preferences.Default.Set(nameof(FastNetworkLink), value);
    }

    /// <summary>The last address joined over Wi-Fi.</summary>
    public static string LinkAddress
    {
        get => Preferences.Default.Get(nameof(LinkAddress), "");
        set => Preferences.Default.Set(nameof(LinkAddress), value ?? "");
    }

    public static uint[] PaletteColors => DmgPalettes.Get(Palette);

    /// <summary>The player chose a Game Boy Advance BIOS, copied to <see cref="GbaBiosCopyPath"/>.</summary>
    public static bool HasGbaBios
    {
        get => Preferences.Default.Get(nameof(HasGbaBios), false);
        set
        {
            Preferences.Default.Set(nameof(HasGbaBios), value);
            s_gbaBiosWarnedFor = null; // a new choice is reported again if it can't be used
        }
    }

    /// <summary>
    /// The chosen BIOS's path, or empty for the built-in one. Only a flag is stored: the app's folder can move (iOS
    /// updates), so the path is built each time.
    /// </summary>
    public static string GbaBiosPath => HasGbaBios ? GbaBiosCopyPath : "";

    /// <summary>The name of the file the BIOS was copied from, to show in the settings.</summary>
    public static string GbaBiosName
    {
        get => Preferences.Default.Get(nameof(GbaBiosName), "");
        set => Preferences.Default.Set(nameof(GbaBiosName), value ?? "");
    }

    /// <summary>Where a chosen BIOS is copied: the picked file may not stay readable.</summary>
    public static string GbaBiosCopyPath => Path.Combine(FileSystem.AppDataDirectory, "bios", "gba_bios.bin");

    private static string? s_gbaBiosMessage;
    private static string? s_gbaBiosWarnedFor;

    /// <summary>The options a game starts with: the hardware model, the SGB border and the GBA BIOS.</summary>
    public static EmulatorOptions EmulatorOptions(int sampleRate)
    {
        var bios = GbaBiosFile.Resolve(GbaBiosPath);
        s_gbaBiosMessage = bios.Message;
        return new EmulatorOptions
        {
            Model = Model,
            SgbBorder = SgbBorder,
            AudioSampleRate = sampleRate,
            GbaBiosPath = bios.Path,
        };
    }

    /// <summary>
    /// After a GBA game opens: why the chosen BIOS couldn't be used (the built-in one runs instead), once per BIOS
    /// setting; otherwise null.
    /// </summary>
    public static string? TakeGbaBiosMessage()
    {
        string? message = s_gbaBiosMessage;
        s_gbaBiosMessage = null;
        if (message is null || s_gbaBiosWarnedFor == GbaBiosPath) return null;
        s_gbaBiosWarnedFor = GbaBiosPath;
        return message;
    }

    /// <summary>Back to the built-in BIOS, deleting the copy.</summary>
    public static void ClearGbaBios()
    {
        HasGbaBios = false;
        GbaBiosName = "";
        try
        {
            File.Delete(GbaBiosCopyPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unused file left behind; the setting is what counts.
        }
    }

    /// <summary>
    /// The AcidBoy Online servers added, in order. Their sign-ins are kept apart, in <see cref="SecureStorage"/>
    /// (see <see cref="Game.Online.OnlineService"/>).
    /// </summary>
    public static List<SavedOnlineServer> OnlineServers
    {
        get
        {
            try
            {
                return JsonSerializer.Deserialize(Preferences.Default.Get(nameof(OnlineServers), "[]"), SettingsJson.Default.ListSavedOnlineServer) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
        set => Preferences.Default.Set(nameof(OnlineServers), JsonSerializer.Serialize(value, SettingsJson.Default.ListSavedOnlineServer));
    }

    /// <summary>The address of the server in use (one of <see cref="OnlineServers"/>), or empty.</summary>
    public static string OnlineCurrentServer
    {
        get => Preferences.Default.Get(nameof(OnlineCurrentServer), "");
        set => Preferences.Default.Set(nameof(OnlineCurrentServer), value ?? "");
    }

    /// <summary>
    /// Every setting back to its default. The library is not a setting and stays, and so do the online servers, as on
    /// the desktop: they are an address book, not a preference.
    /// </summary>
    public static void RestoreDefaults()
    {
        string servers = Preferences.Default.Get(nameof(OnlineServers), "[]");
        string current = OnlineCurrentServer;
        ClearGbaBios();
        Preferences.Default.Clear();
        Preferences.Default.Set(nameof(OnlineServers), servers);
        OnlineCurrentServer = current;
    }
}

/// <summary>An AcidBoy Online server in the list: its address (with a trailing slash) and the name it gave.</summary>
public sealed record SavedOnlineServer(string Url, string? Name);

[JsonSerializable(typeof(List<SavedOnlineServer>))]
internal sealed partial class SettingsJson : JsonSerializerContext;
