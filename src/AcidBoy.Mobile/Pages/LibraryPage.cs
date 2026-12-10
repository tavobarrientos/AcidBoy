using AcidBoy.Client;
using AcidBoy.Mobile.Game;
using GamePlatform = AcidBoy.Core.GamePlatform;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The games added to the app, with their box art (or the last picture of the game), name, console and play time.
/// Tap one to play; add more with the file picker.
/// </summary>
public sealed class LibraryPage : ContentPage
{
    /// <summary>Game Boy ROMs are up to 8 MiB, Game Boy Advance ROMs up to 32 MiB.</summary>
    private const int MaxRomSize = 32 * 1024 * 1024;

    private static readonly FilePickerFileType RomFiles = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        // .gb/.gbc/.gba files have no registered type; the library checks the header instead.
        [DevicePlatform.Android] = ["*/*"],
        [DevicePlatform.iOS] = ["public.data"],
    });

    private readonly CollectionView _list;
    private readonly View _empty;
    private bool _busy;

    private sealed record Row(GameEntry Game, string Title, string Console, string Stats, ImageSource? Cover, string Placeholder)
    {
        public bool HasCover => Cover is not null;
        public bool NoCover => Cover is null;
    }

    public LibraryPage()
    {
        Title = "AcidBoy";
        Theme.Background(this);
        ToolbarItems.Add(new ToolbarItem("Settings", null, async () => await Navigation.PushAsync(new SettingsPage())));

        _list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemTemplate = new DataTemplate(BuildRow),
            Footer = new ContentView { HeightRequest = 96 },
        };

        _empty = new VerticalStackLayout
        {
            Spacing = 14, Padding = new Thickness(32), VerticalOptions = LayoutOptions.Center,
            Children =
            {
                // The logo is black; a cream tile keeps it visible on the dark theme.
                new Border
                {
                    BackgroundColor = Color.FromArgb("#F6F1E2"), StrokeThickness = 0, Padding = 14, HorizontalOptions = LayoutOptions.Center,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 28 },
                    Content = new Image { Source = "logo.png", HeightRequest = 88, WidthRequest = 88 },
                },
                Theme.Text("No games yet", 22, bold: true).Centered(),
                Theme.Text("Add a Game Boy, Game Boy Color or Game Boy Advance ROM (.gb, .gbc, .gba) from your files. "
                    + "AcidBoy keeps its own copy, and battery saves stay on this device.", 15, soft: true).Centered(),
            },
        };

        var add = Theme.PrimaryButton("Add game", async () => await AddGameAsync());
        add.HorizontalOptions = LayoutOptions.Center;
        add.VerticalOptions = LayoutOptions.End;
        add.Margin = new Thickness(0, 0, 0, 24);
        add.Shadow = new Shadow { Brush = Brush.Black, Opacity = 0.25f, Radius = 12, Offset = new Point(0, 4) };

        Content = new Grid { Children = { _list, _empty, add } };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        GameInfoUpdater.Changed += Refresh;
        Refresh();
        _ = GameInfoUpdater.RunAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        GameInfoUpdater.Changed -= Refresh;
    }

    private void Refresh()
    {
        var games = App.Library.Games;
        _list.ItemsSource = games.Select(ToRow).ToList();
        _empty.IsVisible = games.Count == 0;
        _list.IsVisible = games.Count > 0;
    }

    private static Row ToRow(GameEntry game)
    {
        var (console, placeholder) = game.Platform switch
        {
            GamePlatform.GameBoyColor => ("GAME BOY COLOR", "GBC"),
            GamePlatform.GameBoyAdvance => ("GAME BOY ADVANCE", "GBA"),
            _ => ("GAME BOY", "GB"),
        };
        return new Row(game, game.DisplayName, console, Stats(game), Picture(game), placeholder);
    }

    /// <summary>The box art, else the picture of the game when you last left it.</summary>
    private static ImageSource? Picture(GameEntry game)
    {
        foreach (string path in new[] { App.Library.CoverPath(game), App.Library.ScreenshotPath(game) })
        {
            // A stream, not the file name: the platform's image cache would keep showing an older picture.
            if (File.Exists(path)) return ImageSource.FromStream(() => File.OpenRead(path));
        }
        return null;
    }

    private static string Stats(GameEntry game)
    {
        if (game.LastPlayed is not { } played) return "Not played yet";
        return game.PlayTime < TimeSpan.FromMinutes(1)
            ? $"Played {When(played)}"
            : $"{Duration(game.PlayTime)} played · last {When(played)}";
    }

    private static string Duration(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours} h {time.Minutes} min"
        : $"{Math.Max(1, time.Minutes)} min";

    private static string When(DateTimeOffset time)
    {
        var day = time.ToLocalTime().Date;
        var today = DateTime.Today;
        if (day == today) return "today";
        if (day == today.AddDays(-1)) return "yesterday";
        return day.Year == today.Year ? day.ToString("MMM d") : day.ToString("MMM d, yyyy");
    }

    private View BuildRow()
    {
        var title = Theme.Text("", 17, bold: true);
        title.SetBinding(Label.TextProperty, nameof(Row.Title));
        title.LineBreakMode = LineBreakMode.TailTruncation;
        title.MaxLines = 2;
        var console = Theme.Text("", 11, bold: true);
        console.SetBinding(Label.TextProperty, nameof(Row.Console));
        console.SetAppThemeColor(Label.TextColorProperty, Theme.Light.Accent, Theme.Dark.Accent);
        var stats = Theme.Text("", 13, soft: true);
        stats.SetBinding(Label.TextProperty, nameof(Row.Stats));
        stats.LineBreakMode = LineBreakMode.TailTruncation;

        var picture = new Image { Aspect = Aspect.AspectFill };
        picture.SetBinding(Image.SourceProperty, nameof(Row.Cover));
        picture.SetBinding(IsVisibleProperty, nameof(Row.HasCover));
        var placeholder = Theme.Text("", 15, bold: true, soft: true);
        placeholder.HorizontalOptions = LayoutOptions.Center;
        placeholder.VerticalOptions = LayoutOptions.Center;
        placeholder.SetBinding(Label.TextProperty, nameof(Row.Placeholder));
        placeholder.SetBinding(IsVisibleProperty, nameof(Row.NoCover));
        var cover = new Border
        {
            WidthRequest = 72, HeightRequest = 72, StrokeThickness = 1, VerticalOptions = LayoutOptions.Center,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Content = new Grid { Children = { placeholder, picture } },
        };
        cover.SetAppThemeColor(VisualElement.BackgroundColorProperty, Theme.Light.Panel, Theme.Dark.Panel);
        cover.SetAppThemeColor(Border.StrokeProperty, Theme.Light.Line, Theme.Dark.Line);

        var more = new Button
        {
            Text = "•••", FontSize = 14, BackgroundColor = Colors.Transparent, Padding = new Thickness(12, 0),
            VerticalOptions = LayoutOptions.Center, WidthRequest = 56, HeightRequest = 44,
        };
        more.SetAppThemeColor(Button.TextColorProperty, Theme.Light.Soft, Theme.Dark.Soft);
        more.Clicked += async (s, _) => { if (((BindableObject)s!).BindingContext is Row row) await ShowOptionsAsync(row.Game); };
        SemanticProperties.SetDescription(more, "Game options");

        var grid = new Grid
        {
            Padding = new Thickness(20, 12, 8, 12), ColumnSpacing = 14,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        grid.Add(cover);
        grid.Add(new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children = { title, console, stats } }, 1);
        grid.Add(more, 2);

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (s, _) => { if (((BindableObject)s!).BindingContext is Row row) await PlayAsync(row.Game); };
        grid.GestureRecognizers.Add(tap);

        var line = new BoxView { HeightRequest = 1, VerticalOptions = LayoutOptions.End, Margin = new Thickness(106, 0, 0, 0) };
        line.SetAppThemeColor(BoxView.ColorProperty, Theme.Light.Line, Theme.Dark.Line);
        return new Grid { Children = { grid, line } };
    }

    private async Task AddGameAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a game", FileTypes = RomFiles });
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > MaxRomSize) throw new InvalidDataException("This file is larger than any supported ROM.");
            }

            var game = App.Library.Add(memory.ToArray(), file.FileName);
            Refresh();
            await PlayAsync(game);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            await DisplayAlertAsync("Can't add this file", ex.Message, "OK");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PermissionException)
        {
            await DisplayAlertAsync("Can't read this file", ex.Message, "OK");
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task PlayAsync(GameEntry game)
    {
        if (Navigation.NavigationStack.LastOrDefault() is PlayPage) return;
        try
        {
            var session = App.Library.Open(game, MobileSettings.EmulatorOptions(Game.AudioSinks.SampleRate));
            if (session.Emulator.Family == AcidBoy.Core.ConsoleFamily.GameBoyAdvance && MobileSettings.TakeGbaBiosMessage() is { } bios)
                await DisplayAlertAsync("GBA BIOS", bios, "OK");
            bool resume = MobileSettings.AutoResume && session.Emulator is AcidBoy.Core.ISaveStates
                && PlayPage.StatesFor(game, session).Exists(AcidBoy.Client.SaveStates.SaveStateStore.AutoSlot)
                && await DisplayAlertAsync("Resume where you left off?", "Carry on from the moment you left the game, "
                    + "or start it up as usual, from its own save.", "Resume", "Start fresh");
            App.Library.MarkPlayed(game);
            await Navigation.PushAsync(new PlayPage(game, session, resume));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
        {
            await DisplayAlertAsync("Can't open this game", ex.Message, "OK");
        }
    }

    private async Task ShowOptionsAsync(GameEntry game)
    {
        const string LookUp = "Look up name and cover again", Remove = "Remove game", RemoveWithSave = "Remove game and its save";
        game = App.Library.Find(game.Sha1) ?? game;
        var platform = game.Platform ?? GamePlatform.GameBoy;
        string skin = $"Skin: {Game.Skins.SkinManager.NameOf(Game.Skins.SkinManager.Resolve(game, platform))}…";
        var options = new List<string> { skin };
        if (MobileSettings.FindGameInfo) options.Add(LookUp);
        options.Add(Remove);
        if (App.Library.HasSave(game)) options.Add(RemoveWithSave);
        string choice = await DisplayActionSheetAsync(game.DisplayName, "Cancel", null, options.ToArray());
        if (choice == skin)
        {
            await SkinChooser.ChooseForGameAsync(this, game, platform);
            return;
        }
        if (choice == LookUp)
        {
            App.Library.ClearInfo(game);
            Refresh();
            await GameInfoUpdater.RunAsync();
            return;
        }
        if (choice == Remove)
        {
            App.Library.Remove(game, deleteSave: false);
        }
        else if (choice == RemoveWithSave)
        {
            if (!await DisplayAlertAsync("Delete the save too?", $"{game.DisplayName}'s battery save is deleted for good.", "Delete", "Cancel"))
                return;
            App.Library.Remove(game, deleteSave: true);
        }
        Refresh();
    }
}

internal static class LabelExtensions
{
    public static Label Centered(this Label label)
    {
        label.HorizontalTextAlignment = TextAlignment.Center;
        return label;
    }
}
