using AcidBoy.Client;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The desktop's settings that apply to a phone, plus the touch controls. Changes apply at once (the hardware model
/// when a game starts or is reset) and are kept between runs.
/// </summary>
public sealed class SettingsPage : ContentPage
{
    private const string DocsUrl = "https://barrientos.io/AcidBoy/docs/emulator/mobile-app/";

    public SettingsPage()
    {
        Title = "Settings";
        Theme.Background(this);
        Build();
    }

    private void Build()
    {
        var model = MakePicker(HardwareModels.Choices.Select(HardwareModels.Describe).ToList(),
            HardwareModels.Describe(MobileSettings.Model),
            index => MobileSettings.Model = HardwareModels.Choices[index]);
        var palette = MakePicker(DmgPalettes.All.Select(p => p.Name).ToList(), PaletteName(MobileSettings.Palette),
            index => MobileSettings.Palette = DmgPalettes.All[index].Name);

        var filters = Enum.GetValues<VideoFilter>();
        var strength = MakeSlider(MobileSettings.EffectStrength, 0.1, 1, v => MobileSettings.EffectStrength = v);
        strength.IsEnabled = MobileSettings.Filter.HasStrength();
        var filter = MakePicker(filters.Select(f => f.Describe()).ToList(), MobileSettings.Filter.Describe(), index =>
        {
            MobileSettings.Filter = filters[index];
            strength.IsEnabled = filters[index].HasStrength();
        });

        var volume = MakeSlider(MobileSettings.Volume, 0, 1, v => MobileSettings.Volume = v);
        var sound = MakeSwitch(MobileSettings.Sound, on => { MobileSettings.Sound = on; volume.IsEnabled = on; });
        volume.IsEnabled = MobileSettings.Sound;

        int[] speeds = Enumerable.Range(2, 9).ToArray();
        var fastForward = MakePicker(speeds.Select(s => $"{s}x").ToList(), $"{MobileSettings.FastForwardSpeed}x",
            index => MobileSettings.FastForwardSpeed = speeds[index]);

        var version = Theme.Text($"AcidBoy {AppInfo.Current.VersionString}", 13, soft: true);
        var help = Theme.SecondaryButton("Help and docs", async () => await Launcher.Default.OpenAsync(DocsUrl));
        help.HorizontalOptions = LayoutOptions.Start;
        var restore = Theme.SecondaryButton("Restore defaults", async () =>
        {
            if (!await DisplayAlertAsync("Restore defaults?", "Every setting goes back to how it started. Your games and saves stay.",
                    "Restore", "Cancel"))
                return;
            MobileSettings.RestoreDefaults();
            Build();
        });
        restore.HorizontalOptions = LayoutOptions.Start;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 12, 20, 32), Spacing = 6,
                Children =
                {
                    Section("Emulation"),
                    Row("Hardware model", "Applies when a game starts or is reset. Auto: Game Boy Color for color games, "
                        + "Super Game Boy for SGB games, else the original Game Boy.", model),
                    Row("Game Boy colors", "For original Game Boy games; color games keep their own.", palette),
                    Row("SGB border", "The Super Game Boy frame around the screen, for SGB games.",
                        MakeSwitch(MobileSettings.SgbBorder, on => MobileSettings.SgbBorder = on)),

                    Section("Picture"),
                    Row("Filter", "None, Scanlines, LCD grid, CRT or Smooth.", filter),
                    Row("Effect strength", "How strong scanlines, the LCD grid and the CRT look are.", strength),
                    Row("Frame blending", "Blends each frame with the last, like the original LCD. Some games flicker without it.",
                        MakeSwitch(MobileSettings.Blending, on => MobileSettings.Blending = on)),
                    Row("GBC color correction", "Softer colors like the Game Boy Color screen (color games only).",
                        MakeSwitch(MobileSettings.ColorCorrection, on => MobileSettings.ColorCorrection = on)),

                    Section("Sound"),
                    Row("Sound", null, sound),
                    Row("Volume", null, volume),

                    Section("Speed"),
                    Row("Fast-forward speed", "While you hold the fast-forward button, or a controller's right shoulder or trigger.",
                        fastForward),

                    Section("Controls"),
                    Row("Vibrate on press", "A short tick when a touch button goes down.",
                        MakeSwitch(MobileSettings.Haptics, on => MobileSettings.Haptics = on)),
                    Row("Button visibility", null, MakeSlider(MobileSettings.ControlsOpacity, 0.2, 1, v => MobileSettings.ControlsOpacity = v)),
                    Row("Hide with a controller", "Hides the touch buttons while a controller is connected.",
                        MakeSwitch(MobileSettings.HideControlsWithGamepad, on => MobileSettings.HideControlsWithGamepad = on)),
                    Row("Rumble", "Rumble cartridges vibrate the phone.",
                        MakeSwitch(MobileSettings.Rumble, on => MobileSettings.Rumble = on)),
                    Row("Stick sensitivity", "How far a controller's stick or trigger must move to count as pressed.",
                        MakeSlider(MobileSettings.StickThreshold, 0.2, 0.9, v => MobileSettings.StickThreshold = v)),

                    Section("About"),
                    version,
                    help,
                    restore,
                },
            },
        };
    }

    private static string PaletteName(string name) =>
        DmgPalettes.All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Name ?? "Green";

    private static Label Section(string text)
    {
        var label = Theme.Text(text.ToUpperInvariant(), 13, bold: true);
        label.Margin = new Thickness(0, 18, 0, 2);
        label.SetAppThemeColor(Label.TextColorProperty, Theme.Light.Accent, Theme.Dark.Accent);
        return label;
    }

    private static Grid Row(string title, string? hint, View control)
    {
        var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { Theme.Text(title, 16) } };
        if (hint is not null) text.Children.Add(Theme.Text(hint, 13, soft: true));
        bool wide = control is Slider or Picker;
        control.VerticalOptions = LayoutOptions.Center;
        if (wide) control.WidthRequest = 150;

        var grid = new Grid
        {
            Padding = new Thickness(0, 8), ColumnSpacing = 12, MinimumHeightRequest = 48,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        grid.Add(text);
        grid.Add(control, 1);
        return grid;
    }

    private static Picker MakePicker(List<string> items, string selected, Action<int> changed)
    {
        var picker = new Picker { ItemsSource = items, SelectedItem = items.Contains(selected) ? selected : items[0] };
        picker.SetAppThemeColor(Picker.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        picker.SelectedIndexChanged += (_, _) => { if (picker.SelectedIndex >= 0) changed(picker.SelectedIndex); };
        return picker;
    }

    private static Switch MakeSwitch(bool value, Action<bool> changed)
    {
        var toggle = new Switch { IsToggled = value, OnColor = Theme.Lime, ThumbColor = Colors.White };
        toggle.Toggled += (_, e) => changed(e.Value);
        return toggle;
    }

    private static Slider MakeSlider(double value, double min, double max, Action<double> changed)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, MinimumTrackColor = Theme.Lime };
        slider.ValueChanged += (_, e) => changed(e.NewValue);
        return slider;
    }
}
