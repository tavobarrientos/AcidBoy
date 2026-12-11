using AcidBoy.Client;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The pause menu's Save state and Load state: the auto slot (load only, written when the game is left) and slots 1
/// to 9, each with its picture and when it was saved. Saving over a state and loading one ask first. Once done the
/// page calls <c>done</c> and goes back, and the game carries on. Filled slots can be exported (the share sheet), and
/// the Load page imports a state file from another device into a slot.
/// </summary>
public sealed class StatesPage : ContentPage
{
    private static readonly FilePickerFileType AnyFile = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        // .state files have no registered type; the store checks the file instead.
        [DevicePlatform.Android] = ["*/*"],
        [DevicePlatform.iOS] = ["public.data"],
    });

    private readonly EmulatorHost _host;
    private readonly SaveStateStore _store;
    private readonly bool _save;
    private readonly string _gameTitle;
    private readonly Action _done;
    private bool _busy;

    /// <param name="save">Saving into a slot; otherwise loading one.</param>
    /// <param name="gameTitle">The game's name, for exported file names.</param>
    /// <param name="done">Called on the main thread after a state was saved or loaded, before the page goes back.</param>
    public StatesPage(EmulatorHost host, SaveStateStore store, bool save, string gameTitle, Action done)
    {
        _host = host;
        _store = store;
        _save = save;
        _gameTitle = gameTitle;
        _done = done;
        Title = save ? "Save state" : "Load state";
        Theme.Background(this);
        Build();
    }

    private void Build()
    {
        IReadOnlyList<SaveStateSlot> slots;
        try
        {
            slots = _store.List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            slots = [];
            System.Diagnostics.Debug.WriteLine($"AcidBoy: states not listed: {ex.Message}");
        }

        var rows = new List<View>();
        foreach (var slot in slots)
        {
            if (_save && slot.Slot == SaveStateStore.AutoSlot) continue; // written only when the game is left
            rows.Add(SlotRow(slot));
        }

        var stack = new VerticalStackLayout { Padding = new Thickness(20, 8, 20, 32), Spacing = 12 };
        stack.Children.Add(Theme.Text(_save
            ? "Saves everything about the game right now, its battery save included, into a slot."
            : "Goes back to the moment a state was saved. The game's battery save goes back with it.", 13, soft: true));
        stack.Children.Add(ListRows.Group(rows));
        if (!_save)
        {
            stack.Children.Add(ListRows.Group([ListRows.Row("Import state...",
                "A state of this game exported on another device", tap: () => _ = ImportAsync())]));
        }
        Content = new ScrollView { Content = stack };
    }

    private static string SlotName(int slot) => slot == SaveStateStore.AutoSlot ? "Auto" : $"Slot {slot}";

    private static string When(SaveStateHeader header) => header.SavedAt.ToLocalTime().ToString("g");

    /// <summary>The slot's picture, name and date; empty slots can't be loaded.</summary>
    private View SlotRow(SaveStateSlot slot)
    {
        var header = slot.Header;
        bool enabled = _save || header is not null;
        string detail = header is null ? "Empty" : When(header);
        if (slot.Slot == SaveStateStore.AutoSlot) detail += header is null ? "" : " · when you left the game";

        View picture;
        if (header is { Thumbnail.Length: > 0 })
        {
            byte[] png = header.Thumbnail;
            picture = new Image
            {
                Source = ImageSource.FromStream(() => new MemoryStream(png)), Aspect = Aspect.AspectFit,
                WidthRequest = 96, HeightRequest = 72,
            };
        }
        else
        {
            var blank = new BoxView { WidthRequest = 96, HeightRequest = 72, CornerRadius = 6 };
            blank.SetAppThemeColor(BoxView.ColorProperty, Theme.Light.Line, Theme.Dark.Line);
            picture = blank;
        }

        var title = Theme.Text(SlotName(slot.Slot), 16, bold: true);
        var text = new VerticalStackLayout
        {
            Spacing = 2, VerticalOptions = LayoutOptions.Center,
            Children = { title, Theme.Text(detail, 13, soft: true) },
        };
        var grid = new Grid
        {
            Padding = new Thickness(12, 10), ColumnSpacing = 14, MinimumHeightRequest = 72, Opacity = enabled ? 1 : 0.5,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        grid.Add(picture);
        grid.Add(text, 1);
        if (header is not null)
        {
            var export = ListRows.SmallButton("Export", () => _ = ExportAsync(slot.Slot, header));
            export.VerticalOptions = LayoutOptions.Center;
            SemanticProperties.SetDescription(export, $"Export {SlotName(slot.Slot)}");
            SemanticProperties.SetHint(export, "Shares the state file, to load it on another device");
            grid.Add(export, 2);
        }
        SemanticProperties.SetDescription(grid, $"{SlotName(slot.Slot)}, {detail}");
        if (enabled)
        {
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await ChooseAsync(slot);
            grid.GestureRecognizers.Add(tap);
        }
        return grid;
    }

    private async Task ChooseAsync(SaveStateSlot slot)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            string name = SlotName(slot.Slot);
            if (_save)
            {
                if (slot.Header is { } old && !await DisplayAlertAsync($"Save over {name}?",
                        $"The state saved {When(old)} is replaced.", "Save", "Cancel"))
                    return;
                await _host.SaveStateAsync(_store, slot.Slot);
            }
            else
            {
                if (!await DisplayAlertAsync($"Load {name}?", "Progress since that state was saved is lost, unless you saved a state of it.",
                        "Load", "Cancel"))
                    return;
                await _host.LoadStateAsync(_store, slot.Slot);
            }
            _done();
            if (Navigation.NavigationStack.LastOrDefault() == this) await Navigation.PopAsync();
        }
        catch (Exception ex) when (ex is StateException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await DisplayAlertAsync(_save ? "Can't save the state" : "Can't load the state", ex.Message, "OK");
            Build(); // a damaged slot may read differently now
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>A folder of the cache emptied before each use, so shared copies don't pile up.</summary>
    private static string FreshCacheFolder(string name)
    {
        string folder = Path.Combine(FileSystem.CacheDirectory, name);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Copies the slot's file into the cache under its suggested name and opens the share sheet with it.</summary>
    private async Task ExportAsync(int slot, SaveStateHeader header)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            string folder = FreshCacheFolder("exported-states");
            string path = Path.Combine(folder, SaveStateStore.SuggestedName(slot, _gameTitle, header.SavedAt.ToLocalTime()));
            await Task.Run(() =>
            {
                using var stream = File.Create(path);
                _store.Export(slot, stream);
            });
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = $"Export {SlotName(slot)} of {_gameTitle}",
                File = new ShareFile(path, "application/octet-stream"),
            });
        }
        catch (Exception ex) when (ex is StateException or IOException or UnauthorizedAccessException or FeatureNotSupportedException)
        {
            await DisplayAlertAsync("Can't export the state", ex.Message, "OK");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Picks a state file, checks it is a state of this game, asks for a slot (1-9; replacing one asks first) and
    /// copies it there. It isn't loaded: the list shows it, to load like any other.
    /// </summary>
    private async Task ImportAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a save state", FileTypes = AnyFile });
            if (file is null) return;

            // The picked file may not be seekable or stay readable: copy it first, then check the copy.
            string path = Path.Combine(FreshCacheFolder("imported-states"), "import.state");
            await using (var source = await file.OpenReadAsync())
            await using (var copy = File.Create(path))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer)) > 0)
                {
                    await copy.WriteAsync(buffer.AsMemory(0, read));
                    if (copy.Length > SaveStateStore.MaxImportSize)
                        throw new StateException("This file is too large to be an AcidBoy save state.");
                }
            }
            SaveStateHeader imported = _store.Check(path);

            var slots = _store.List().Where(s => s.Slot != SaveStateStore.AutoSlot).ToList();
            string[] choices = slots.Select(s => $"{SlotName(s.Slot)} · {(s.Header is { } h ? When(h) : "empty")}").ToArray();
            string? choice = await DisplayActionSheetAsync($"Import the state saved {When(imported)} into", "Cancel", null, choices);
            int index = Array.IndexOf(choices, choice);
            if (index < 0) return;
            var target = slots[index];
            if (target.Header is { } old && !await DisplayAlertAsync($"Replace {SlotName(target.Slot)}?",
                    $"The state saved {When(old)} is replaced.", "Replace", "Cancel"))
                return;

            await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                _store.Import(stream, target.Slot);
            });
            File.Delete(path);
            Build();
            await DisplayAlertAsync("State imported", $"It is in {SlotName(target.Slot)}: tap it to load it.", "OK");
        }
        catch (Exception ex) when (ex is StateException or IOException or UnauthorizedAccessException or PermissionException)
        {
            await DisplayAlertAsync("Can't import this file", ex.Message, "OK");
        }
        finally
        {
            _busy = false;
        }
    }
}
