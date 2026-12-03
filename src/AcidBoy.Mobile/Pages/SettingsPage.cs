using AcidBoy.Client;

namespace AcidBoy.Mobile.Pages;

/// <summary>Picture, sound and control preferences. Changes apply at once and are kept between runs.</summary>
public sealed class SettingsPage : ContentPage
{
    private const string DocsUrl = "https://barrientos.io/AcidBoy/docs/emulator/mobile-app/";

    public SettingsPage()
    {
        Title = "Settings";
        Theme.Background(this);

        var palette = new Picker { ItemsSource = DmgPalettes.All.Select(p => p.Name).ToList(), SelectedItem = Capitalized(MobileSettings.Palette) };
        palette.SetAppThemeColor(Picker.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        palette.SelectedIndexChanged += (_, _) => { if (palette.SelectedItem is string name) MobileSettings.Palette = name; };

        var volume = MakeSlider(MobileSettings.Volume, 0, 1, v => MobileSettings.Volume = v);
        var sound = MakeSwitch(MobileSettings.Sound, on => { MobileSettings.Sound = on; volume.IsEnabled = on; });
        volume.IsEnabled = MobileSettings.Sound;

        var version = Theme.Text($"AcidBoy {AppInfo.Current.VersionString}", 13, soft: true);
        var help = Theme.SecondaryButton("Help and docs", async () => await Launcher.Default.OpenAsync(DocsUrl));
        help.HorizontalOptions = LayoutOptions.Start;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 12, 20, 32), Spacing = 6,
                Children =
                {
                    Section("Picture"),
                    Row("Game Boy colors", "For original Game Boy games; color games keep their own.", palette),
                    Row("Frame blending", "Blends each frame with the last, like the original LCD. Some games flicker without it.",
                        MakeSwitch(MobileSettings.Blending, on => MobileSettings.Blending = on)),

                    Section("Sound"),
                    Row("Sound", null, sound),
                    Row("Volume", null, volume),

                    Section("Controls"),
                    Row("Vibrate on press", "A short tick when a touch button goes down.",
                        MakeSwitch(MobileSettings.Haptics, on => MobileSettings.Haptics = on)),
                    Row("Button visibility", null, MakeSlider(MobileSettings.ControlsOpacity, 0.2, 1, v => MobileSettings.ControlsOpacity = v)),
                    Row("Hide with a controller", "Hides the touch buttons while a controller is connected.",
                        MakeSwitch(MobileSettings.HideControlsWithGamepad, on => MobileSettings.HideControlsWithGamepad = on)),

                    Section("About"),
                    version,
                    help,
                },
            },
        };
    }

    private static string Capitalized(string name) =>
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
