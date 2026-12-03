using AcidBoy.Client;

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

    /// <summary>Hide the touch controls while a controller is connected.</summary>
    public static bool HideControlsWithGamepad
    {
        get => Preferences.Default.Get(nameof(HideControlsWithGamepad), true);
        set => Preferences.Default.Set(nameof(HideControlsWithGamepad), value);
    }

    public static uint[] PaletteColors => DmgPalettes.Get(Palette);
}
