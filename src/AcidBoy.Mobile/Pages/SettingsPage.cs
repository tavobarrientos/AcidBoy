using AcidBoy.Client;
using AcidBoy.Mobile.Game;
using AcidBoy.Mobile.Game.Skins;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// Settings, by category: each row shows the current values and opens a page with that category's settings (the
/// desktop's settings that apply to a phone, plus the touch controls). Changes apply at once (the hardware model when a
/// game starts or is reset) and are kept between runs.
/// </summary>
public sealed class SettingsPage : ContentPage
{
    private const string DocsUrl = "https://barrientos.io/AcidBoy/docs/emulator/mobile-app/";

    private readonly List<(Label Summary, Func<string> Describe)> _summaries = [];

    public SettingsPage()
    {
        Title = "Settings";
        Theme.Background(this);

        var version = Theme.Text($"AcidBoy {AppInfo.Current.VersionString}", 13, soft: true);
        version.Margin = new Thickness(0, 24, 0, 8);
        var help = Theme.SecondaryButton("Help and docs", async () => await Launcher.Default.OpenAsync(DocsUrl));
        help.HorizontalOptions = LayoutOptions.Start;
        var restore = Theme.SecondaryButton("Restore defaults", async () =>
        {
            if (!await DisplayAlertAsync("Restore defaults?", "Every setting goes back to how it started. Your games and saves stay.",
                    "Restore", "Cancel"))
                return;
            MobileSettings.RestoreDefaults();
            RefreshSummaries();
        });
        restore.HorizontalOptions = LayoutOptions.Start;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 8, 20, 32), Spacing = 10,
                Children =
                {
                    Category("Emulation", "Console, colors, SGB border, GBA BIOS, fast-forward, resume", EmulationSummary, BuildEmulation),
                    Category("Picture", "Filters and color", PictureSummary, BuildPicture),
                    Category("Sound", "Sound and volume", SoundSummary, BuildSound),
                    Category("Controls", "Touch buttons and controllers", ControlsSummary, BuildControls),
                    Category("Skins", "How the play screen looks", SkinsSummary, () => new SkinsPage()),
                    Category("Library", "Game names and covers", LibrarySummary, BuildLibrary),
                    Category("Link cable", "Wi-Fi port, fast or classic links", LinkSummary, BuildLink),
                    Category("Online", "AcidBoy Online servers", OnlineSummary, () => new OnlineServersPage()),
                    version,
                    help,
                    restore,
                },
            },
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RefreshSummaries(); // back from a category page
    }

    private void RefreshSummaries()
    {
        foreach (var (summary, describe) in _summaries) summary.Text = describe();
    }

    // ------------------------------------------------------------------ summaries

    private static string EmulationSummary() =>
        $"{ModelName(MobileSettings.Model)} · {PaletteName(MobileSettings.Palette)} · "
        + $"Border {(MobileSettings.SgbBorder ? "on" : "off")} · {MobileSettings.FastForwardSpeed}x"
        + (MobileSettings.HasGbaBios ? " · GBA BIOS file" : "");

    private static string PictureSummary()
    {
        var parts = new List<string> { $"Filter: {MobileSettings.Filter.Describe()}" };
        if (MobileSettings.Blending) parts.Add("Blending");
        if (MobileSettings.ColorCorrection) parts.Add("Color correction");
        return string.Join(" · ", parts);
    }

    private static string SoundSummary() =>
        MobileSettings.Sound ? $"On · {Math.Round(MobileSettings.Volume * 100)}%" : "Off";

    private static string ControlsSummary() =>
        $"{MobileSettings.Directions.Describe()} · Buttons {Math.Round(MobileSettings.ControlsOpacity * 100)}% · Vibrate {(MobileSettings.Haptics ? "on" : "off")} · "
        + $"Rumble {(MobileSettings.Rumble ? "on" : "off")}";

    private static string SkinsSummary()
    {
        var parts = new List<string> { SkinManager.NameOf(MobileSettings.Skin) };
        if (MobileSettings.SkinGameBoy is { Length: > 0 } gb && SkinManager.Exists(gb)) parts.Add($"GB: {SkinManager.NameOf(gb)}");
        if (MobileSettings.SkinGameBoyColor is { Length: > 0 } gbc && SkinManager.Exists(gbc)) parts.Add($"GBC: {SkinManager.NameOf(gbc)}");
        if (MobileSettings.SkinGameBoyAdvance is { Length: > 0 } gba && SkinManager.Exists(gba)) parts.Add($"GBA: {SkinManager.NameOf(gba)}");
        return string.Join(" · ", parts);
    }

    private static string LibrarySummary() =>
        MobileSettings.FindGameInfo ? "Names and covers from the internet" : "Offline";

    private static string LinkSummary() =>
        $"Port {MobileSettings.LinkPort}, " + (MobileSettings.FastNetworkLink ? "fast when possible" : "classic only");

    private static string OnlineSummary()
    {
        var servers = MobileSettings.OnlineServers;
        if (servers.Count == 0) return "No servers";
        var current = Game.Online.OnlineService.CurrentServer;
        string name = current?.Name is { Length: > 0 } n ? n : current is null ? "" : new Uri(current.Url).Authority;
        return servers.Count == 1 ? name : $"{name} · {servers.Count} servers";
    }

    private static string ModelName(string model) =>
        HardwareModels.Parse(model) is { } parsed ? parsed.ShortName : "Auto";

    // ------------------------------------------------------------------ category pages

    private static View[] BuildEmulation()
    {
        var model = MakePicker(HardwareModels.Choices.Select(HardwareModels.Describe).ToList(),
            HardwareModels.Describe(MobileSettings.Model),
            index => MobileSettings.Model = HardwareModels.Choices[index]);
        var palette = MakePicker(DmgPalettes.All.Select(p => p.Name).ToList(), PaletteName(MobileSettings.Palette),
            index => MobileSettings.Palette = DmgPalettes.All[index].Name);
        int[] speeds = Enumerable.Range(2, 9).ToArray();
        var fastForward = MakePicker(speeds.Select(s => $"{s}x").ToList(), $"{MobileSettings.FastForwardSpeed}x",
            index => MobileSettings.FastForwardSpeed = speeds[index]);

        return
        [
                    Row("Hardware model", "For Game Boy games; applies when a game starts or is reset. Auto: Game Boy Color for color games, "
                        + "Super Game Boy for SGB games, else the original Game Boy.", model),
                    Row("Game Boy colors", "For original Game Boy games; color games keep their own.", palette),
                    Row("SGB border", "The Super Game Boy frame around the screen, for SGB games.",
                        MakeSwitch(MobileSettings.SgbBorder, on => MobileSettings.SgbBorder = on)),
                    Row("Fast-forward speed", "While you hold the fast-forward button, or a controller's (Controls > Controller buttons).",
                        fastForward),
                    Row("Resume where you left off", "Leaving a game saves its state; opening it again offers to continue from there.",
                        MakeSwitch(MobileSettings.AutoResume, on => MobileSettings.AutoResume = on)),
                    BuildGbaBios(),
        ];
    }

    private static readonly FilePickerFileType AnyFile = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        [DevicePlatform.Android] = ["*/*"],
        [DevicePlatform.iOS] = ["public.data"],
    });

    /// <summary>
    /// "GBA BIOS (optional)": the file in use or "Built-in", Choose (any 16 KB file, copied into the app's storage) and
    /// Clear. Applies when a Game Boy Advance game starts or is reset.
    /// </summary>
    private static View BuildGbaBios()
    {
        var current = Theme.Text("", 13, soft: true);
        Button clear = null!;
        void Show()
        {
            bool chosen = MobileSettings.HasGbaBios;
            current.Text = chosen ? $"In use: {(MobileSettings.GbaBiosName is { Length: > 0 } name ? name : "a BIOS file")}" : "In use: built-in";
            clear.IsEnabled = chosen;
        }

        var choose = ListRows.SmallButton("Choose", async () =>
        {
            var page = Application.Current?.Windows.FirstOrDefault()?.Page;
            try
            {
                var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a GBA BIOS (16 KB)", FileTypes = AnyFile });
                if (file is null) return;
                await using var stream = await file.OpenReadAsync();
                if (await GbaBiosFile.InstallAsync(stream, file.FileName, MobileSettings.GbaBiosCopyPath) is { } error)
                {
                    if (page is not null) await page.DisplayAlertAsync("Can't use this file", error + ". The BIOS in use stays.", "OK");
                    return;
                }
                MobileSettings.HasGbaBios = true;
                MobileSettings.GbaBiosName = file.FileName;
                Show();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PermissionException)
            {
                if (page is not null) await page.DisplayAlertAsync("Can't read this file", ex.Message, "OK");
            }
        });
        clear = ListRows.SmallButton("Clear", () =>
        {
            MobileSettings.ClearGbaBios();
            Show();
        });
        Show();

        var text = new VerticalStackLayout
        {
            Spacing = 2, VerticalOptions = LayoutOptions.Center,
            Children =
            {
                Theme.Text("GBA BIOS (optional)", 16),
                Theme.Text("A 16 KB Game Boy Advance BIOS file shows its intro when a GBA game starts or is reset. "
                    + "Without one, AcidBoy's built-in BIOS runs.", 13, soft: true),
                current,
            },
        };
        var buttons = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center, Children = { choose, clear } };
        var grid = new Grid
        {
            Padding = new Thickness(0, 8), ColumnSpacing = 12, MinimumHeightRequest = 48,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        grid.Add(text);
        grid.Add(buttons, 1);
        return grid;
    }

    private static View[] BuildPicture()
    {
        var filters = Enum.GetValues<VideoFilter>();
        var strength = MakeSlider(MobileSettings.EffectStrength, 0.1, 1, v => MobileSettings.EffectStrength = v);
        strength.IsEnabled = MobileSettings.Filter.HasStrength();
        var filter = MakePicker(filters.Select(f => f.Describe()).ToList(), MobileSettings.Filter.Describe(), index =>
        {
            MobileSettings.Filter = filters[index];
            strength.IsEnabled = filters[index].HasStrength();
        });

        return
        [
            Row("Filter", "None, Scanlines, LCD grid, CRT or Smooth.", filter),
            Row("Effect strength", "How strong scanlines, the LCD grid and the CRT look are.", strength),
            Row("Frame blending", "Blends each frame with the last, like the original LCD. Some games flicker without it.",
                MakeSwitch(MobileSettings.Blending, on => MobileSettings.Blending = on)),
            Row("Color correction", "Softer colors like the Game Boy Color / Advance screen (color games only).",
                MakeSwitch(MobileSettings.ColorCorrection, on => MobileSettings.ColorCorrection = on)),
        ];
    }

    private static View[] BuildSound()
    {
        var volume = MakeSlider(MobileSettings.Volume, 0, 1, v => MobileSettings.Volume = v);
        volume.IsEnabled = MobileSettings.Sound;
        var sound = MakeSwitch(MobileSettings.Sound, on => { MobileSettings.Sound = on; volume.IsEnabled = on; });

        return [Row("Sound", null, sound), Row("Volume", null, volume)];
    }

    private View[] BuildControls()
    {
        var buttons = ListRows.SmallButton("Change", async () =>
        {
            if (Navigation.NavigationStack.LastOrDefault() is ControllerButtonsPage) return; // a double tap
            await Navigation.PushAsync(new ControllerButtonsPage());
        });
        SemanticProperties.SetDescription(buttons, "Change controller buttons");
        var directions = Enum.GetValues<DirectionControl>();
        var directionPicker = MakePicker(directions.Select(d => d.Describe()).ToList(), MobileSettings.Directions.Describe(),
            index => MobileSettings.Directions = directions[index]);
        return
        [
        Section("Touch buttons"),
        Row("Directions", "The D-pad cross, or a joystick that follows your thumb. Also in the pause menu.", directionPicker),
        Row("Button visibility", null, MakeSlider(MobileSettings.ControlsOpacity, 0.2, 1, v => MobileSettings.ControlsOpacity = v)),
        Row("Vibrate on press", "A short tick when a touch button goes down.",
            MakeSwitch(MobileSettings.Haptics, on => MobileSettings.Haptics = on)),
        Row("Hide with a controller", "Hides the touch buttons while a controller is connected.",
            MakeSwitch(MobileSettings.HideControlsWithGamepad, on => MobileSettings.HideControlsWithGamepad = on)),

        Section("Controllers"),
        Row("Controller buttons", "Choose what each button of a controller does.", buttons),
        Row("Rumble", "Rumble cartridges vibrate the phone.",
            MakeSwitch(MobileSettings.Rumble, on => MobileSettings.Rumble = on)),
        Row("Stick sensitivity", "How far a controller's stick or trigger must move to count as pressed.",
            MakeSlider(MobileSettings.StickThreshold, 0.2, 0.9, v => MobileSettings.StickThreshold = v)),
        ];
    }

    private static View[] BuildLibrary() =>
    [
        Row("Find names and covers", "Recognizes each game by its ROM and shows its full name and box art, from the No-Intro "
            + "list and libretro's thumbnails on GitHub. Only box art requests name a game; turn this off to stay offline.",
            MakeSwitch(MobileSettings.FindGameInfo, on => MobileSettings.FindGameInfo = on)),
    ];

    private static View[] BuildLink()
    {
        string port = MobileSettings.LinkPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<string> networkLink = ["Fast when possible", "Classic only"];
        return
        [
            Row("Host port", $"The TCP port to wait on when you host over Wi-Fi (default {AcidBoy.Client.Link.NetworkLink.DefaultPort}).",
                MakeEntry(port, Keyboard.Numeric, 5, text =>
                {
                    if (!int.TryParse(text, out int value) || value is < 1 or > 65535) return false;
                    MobileSettings.LinkPort = value;
                    return true;
                })),
            Row("Network link", "Fast when possible: when both players run the same game, each device runs both games and only "
                + "buttons travel, so network delays cost a little input delay instead of speed. Classic only sends every "
                + "link transfer over the network, except Game Boy Advance links online and over Bluetooth, which are always "
                + "fast. Applies to the next link.",
                MakePicker(networkLink, networkLink[MobileSettings.FastNetworkLink ? 0 : 1], i => MobileSettings.FastNetworkLink = i == 0)),
        ];
    }

    /// <summary>One category's settings on their own page.</summary>
    private sealed class CategoryPage : ContentPage
    {
        public CategoryPage(string title, View[] rows)
        {
            Title = title;
            Theme.Background(this);
            var stack = new VerticalStackLayout { Padding = new Thickness(20, 8, 20, 32), Spacing = 6 };
            foreach (var row in rows) stack.Children.Add(row);
            Content = new ScrollView { Content = stack };
        }
    }

    // ------------------------------------------------------------------ building blocks

    /// <summary>A tappable card: the category, what's in it, its current values and a chevron.</summary>
    private View Category(string title, string contents, Func<string> describe, Func<View[]> build) =>
        Category(title, contents, describe, () => new CategoryPage(title, build()));

    /// <summary>A category with a page of its own (<paramref name="open"/>).</summary>
    private View Category(string title, string contents, Func<string> describe, Func<ContentPage> open)
    {
        var summary = Theme.Text(describe(), 13, soft: true);
        summary.LineBreakMode = LineBreakMode.TailTruncation;
        _summaries.Add((summary, describe));

        var accent = Theme.Text(contents.ToUpperInvariant(), 11, bold: true);
        accent.SetAppThemeColor(Label.TextColorProperty, Theme.Light.Accent, Theme.Dark.Accent);

        var text = new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children = { Theme.Text(title, 18, bold: true), accent, summary } };
        var chevron = Theme.Text("›", 28, soft: true);
        chevron.VerticalOptions = LayoutOptions.Center;

        var grid = new Grid
        {
            Padding = new Thickness(18, 14), ColumnSpacing = 12,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        grid.Add(text);
        grid.Add(chevron, 1);

        var card = new Border
        {
            Content = grid, StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
        };
        card.SetAppThemeColor(VisualElement.BackgroundColorProperty, Theme.Light.Panel, Theme.Dark.Panel);
        card.SetAppThemeColor(Border.StrokeProperty, Theme.Light.Line, Theme.Dark.Line);
        SemanticProperties.SetDescription(card, $"{title} settings: {contents}");

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (Navigation.NavigationStack.LastOrDefault() is CategoryPage or SkinsPage or OnlineServersPage) return; // a double tap
            await Navigation.PushAsync(open());
        };
        card.GestureRecognizers.Add(tap);
        return card;
    }

    private static string PaletteName(string name) =>
        DmgPalettes.All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Name ?? "Green";

    internal static Label Section(string text)
    {
        var label = Theme.Text(text.ToUpperInvariant(), 13, bold: true);
        label.Margin = new Thickness(0, 18, 0, 2);
        label.SetAppThemeColor(Label.TextColorProperty, Theme.Light.Accent, Theme.Dark.Accent);
        return label;
    }

    internal static Grid Row(string title, string? hint, View control)
    {
        var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { Theme.Text(title, 16) } };
        if (hint is not null) text.Children.Add(Theme.Text(hint, 13, soft: true));
        bool wide = control is Slider or Picker or Entry;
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

    internal static Picker MakePicker(List<string> items, string selected, Action<int> changed)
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

    /// <summary>A text box that saves when editing ends, if <paramref name="save"/> accepts the text; otherwise it turns red.</summary>
    private static Entry MakeEntry(string value, Keyboard keyboard, int maxLength, Func<string, bool> save)
    {
        var entry = new Entry { Text = value, Keyboard = keyboard, MaxLength = maxLength, HorizontalTextAlignment = TextAlignment.End };
        entry.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        void Commit()
        {
            bool ok = save(entry.Text?.Trim() ?? "");
            if (ok) entry.SetAppThemeColor(Entry.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
            else entry.TextColor = Colors.IndianRed;
        }
        entry.Completed += (_, _) => Commit();
        entry.Unfocused += (_, _) => Commit();
        return entry;
    }

    private static Slider MakeSlider(double value, double min, double max, Action<double> changed)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, MinimumTrackColor = Theme.Lime };
        slider.ValueChanged += (_, e) => changed(e.NewValue);
        return slider;
    }
}
