using AcidBoy.Client;
using GameBoyOptions = AcidBoy.Core.GameBoyOptions;

namespace AcidBoy.Mobile.Pages;

/// <summary>The games added to the app. Tap one to play; add more with the file picker.</summary>
public sealed class LibraryPage : ContentPage
{
    /// <summary>Game Boy ROMs are up to 8 MiB.</summary>
    private const int MaxRomSize = 8 * 1024 * 1024;

    private static readonly FilePickerFileType RomFiles = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        // .gb/.gbc files have no registered type; the library checks the header instead.
        [DevicePlatform.Android] = ["*/*"],
        [DevicePlatform.iOS] = ["public.data"],
    });

    private readonly CollectionView _list;
    private readonly View _empty;
    private bool _busy;

    private sealed record Row(GameEntry Game, string Title, string Detail);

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
                Theme.Text("Add a Game Boy or Game Boy Color ROM (.gb, .gbc) from your files. "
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
        Refresh();
    }

    private void Refresh()
    {
        var games = App.Library.Games;
        _list.ItemsSource = games.Select(g => new Row(g, g.Title, Describe(g))).ToList();
        _empty.IsVisible = games.Count == 0;
        _list.IsVisible = games.Count > 0;
    }

    private static string Describe(GameEntry game) =>
        game.LastPlayed is { } played ? $"{game.FileName} · played {played.ToLocalTime():MMM d}" : game.FileName;

    private View BuildRow()
    {
        var title = Theme.Text("", 17, bold: true);
        title.SetBinding(Label.TextProperty, nameof(Row.Title));
        title.LineBreakMode = LineBreakMode.TailTruncation;
        var detail = Theme.Text("", 13, soft: true);
        detail.SetBinding(Label.TextProperty, nameof(Row.Detail));
        detail.LineBreakMode = LineBreakMode.TailTruncation;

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
            Padding = new Thickness(20, 12, 8, 12), ColumnSpacing = 8,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        grid.Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { title, detail } });
        grid.Add(more, 1);

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (s, _) => { if (((BindableObject)s!).BindingContext is Row row) await PlayAsync(row.Game); };
        grid.GestureRecognizers.Add(tap);

        var line = new BoxView { HeightRequest = 1, VerticalOptions = LayoutOptions.End, Margin = new Thickness(20, 0, 0, 0) };
        line.SetAppThemeColor(BoxView.ColorProperty, Theme.Light.Line, Theme.Dark.Line);
        return new Grid { Children = { grid, line } };
    }

    private async Task AddGameAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a Game Boy ROM", FileTypes = RomFiles });
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > MaxRomSize) throw new InvalidDataException("This file is larger than any Game Boy ROM.");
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
            var session = App.Library.Open(game, new GameBoyOptions { AudioSampleRate = Game.AudioSinks.SampleRate });
            App.Library.MarkPlayed(game);
            await Navigation.PushAsync(new PlayPage(game, session));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
        {
            await DisplayAlertAsync("Can't open this game", ex.Message, "OK");
        }
    }

    private async Task ShowOptionsAsync(GameEntry game)
    {
        const string Remove = "Remove game", RemoveWithSave = "Remove game and its save";
        string[] options = App.Library.HasSave(game) ? [Remove, RemoveWithSave] : [Remove];
        string choice = await DisplayActionSheetAsync(game.Title, "Cancel", null, options);
        if (choice == Remove)
        {
            App.Library.Remove(game, deleteSave: false);
        }
        else if (choice == RemoveWithSave)
        {
            if (!await DisplayAlertAsync("Delete the save too?", $"{game.Title}'s battery save is deleted for good.", "Delete", "Cancel"))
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
