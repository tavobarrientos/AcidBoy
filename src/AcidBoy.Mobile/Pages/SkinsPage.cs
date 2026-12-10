using AcidBoy.Client;
using AcidBoy.Client.Skins;
using AcidBoy.Mobile.Game.Skins;
using GamePlatform = AcidBoy.Core.GamePlatform;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// Settings > Skins: the skin for every game and for each console's games, and the imported skins (import from a zip,
/// delete). A game's own skin is chosen from its library options or the pause menu (<see cref="SkinChooser"/>).
/// </summary>
public sealed class SkinsPage : ContentPage
{
    /// <summary>A zipped skin is unpacked into memory; this bounds the zip itself (the unpacked limit is <see cref="SkinPack.MaxBytes"/>).</summary>
    private const int MaxZipSize = 24 * 1024 * 1024;

    private static readonly FilePickerFileType SkinFiles = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        [DevicePlatform.Android] = ["application/zip", "application/octet-stream", "application/x-zip-compressed"],
        [DevicePlatform.iOS] = ["public.zip-archive", "public.data"],
    });

    private bool _busy;

    public SkinsPage()
    {
        Title = "Skins";
        Theme.Background(this);
        Build();
    }

    /// <summary>The page's rows, rebuilt after an import or a delete changes the list.</summary>
    private void Build()
    {
        var skins = SkinManager.All();
        var labels = SkinChooser.Labels(skins);
        const string SameAsAll = "Same as all games";

        var all = SettingsPage.MakePicker(labels, SkinChooser.LabelOf(skins, labels, MobileSettings.Skin),
            index => MobileSettings.Skin = skins[index].Id);
        View ConsolePicker(Func<string> get, Action<string> set)
        {
            var items = new List<string> { SameAsAll };
            items.AddRange(labels);
            string current = get();
            string selected = string.IsNullOrEmpty(current) || !SkinManager.Exists(current) ? SameAsAll : SkinChooser.LabelOf(skins, labels, current);
            return SettingsPage.MakePicker(items, selected, index => set(index == 0 ? "" : skins[index - 1].Id));
        }

        var stack = new VerticalStackLayout { Padding = new Thickness(20, 8, 20, 32), Spacing = 6 };
        stack.Children.Add(SettingsPage.Row("All games", "How the play screen looks: the picture's frame, the buttons and where they are, "
            + "for portrait and landscape.", all));
        stack.Children.Add(SettingsPage.Row("Game Boy games", "Overrides the skin above for original Game Boy games.",
            ConsolePicker(() => MobileSettings.SkinGameBoy, id => MobileSettings.SkinGameBoy = id)));
        stack.Children.Add(SettingsPage.Row("Game Boy Color games", "Overrides the skin above for Game Boy Color games.",
            ConsolePicker(() => MobileSettings.SkinGameBoyColor, id => MobileSettings.SkinGameBoyColor = id)));
        stack.Children.Add(SettingsPage.Row("Game Boy Advance games", "Overrides the skin above for Game Boy Advance games. "
            + "Only a skin made for them has L and R buttons.",
            ConsolePicker(() => MobileSettings.SkinGameBoyAdvance, id => MobileSettings.SkinGameBoyAdvance = id)));
        var note = Theme.Text("A game can have its own skin too: tap ••• next to it in the library, or Skin in the pause menu.", 13, soft: true);
        note.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(note);

        stack.Children.Add(SettingsPage.Section("Imported skins"));
        var imported = skins.Where(s => !s.BuiltIn).ToList();
        if (imported.Count == 0) stack.Children.Add(Theme.Text("None yet. A skin is a .zip with a skin.json and its pictures; see Help and docs.", 13, soft: true));
        foreach (var skin in imported)
        {
            var delete = Theme.SecondaryButton("Delete", async () => await DeleteAsync(skin));
            string detail = skin.Author is null ? skin.Id : $"by {skin.Author}";
            stack.Children.Add(SettingsPage.Row(skin.Name, detail, delete));
        }
        var import = Theme.PrimaryButton("Import skin…", async () => await ImportAsync());
        import.HorizontalOptions = LayoutOptions.Start;
        import.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(import);

        Content = new ScrollView { Content = stack };
    }

    private async Task ImportAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a skin (.zip)", FileTypes = SkinFiles });
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > MaxZipSize) throw new SkinException($"The file is larger than {MaxZipSize / (1024 * 1024)} MB.");
            }
            memory.Position = 0;

            var definition = await Task.Run(() => SkinManager.Store.Import(memory));
            Build();
            if (await DisplayAlertAsync("Skin imported", $"{definition.Name} is ready. Use it for all games now?", "Use it", "Not now"))
            {
                MobileSettings.Skin = definition.Id;
                Build();
            }
        }
        catch (SkinException ex)
        {
            await DisplayAlertAsync("Can't use this skin", ex.Message, "OK");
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

    private async Task DeleteAsync(SkinInfo skin)
    {
        if (!await DisplayAlertAsync($"Delete {skin.Name}?", "Games that use it go back to the next skin in line, or AcidBoy's own.", "Delete", "Cancel"))
            return;
        try
        {
            SkinManager.Store.Delete(skin.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await DisplayAlertAsync("Can't delete the skin", ex.Message, "OK");
        }
        Build();
    }
}

/// <summary>Skin names for pickers and action sheets, and choosing one game's skin.</summary>
public static class SkinChooser
{
    /// <summary>A label per skin, in order; a name two skins share gets the id after it.</summary>
    public static List<string> Labels(IReadOnlyList<SkinInfo> skins) =>
        skins.Select(s => skins.Count(other => other.Name == s.Name) > 1 ? $"{s.Name} ({s.Id})" : s.Name).ToList();

    public static string LabelOf(IReadOnlyList<SkinInfo> skins, List<string> labels, string id)
    {
        int index = skins.ToList().FindIndex(s => s.Id == id);
        return index >= 0 ? labels[index] : labels[0];
    }

    /// <summary>
    /// Asks which skin a game uses: its own choice, or the console's and the global one ("Follow settings"). Returns
    /// true when the choice changed.
    /// </summary>
    public static async Task<bool> ChooseForGameAsync(Page page, GameEntry game, GamePlatform platform)
    {
        game = App.Library.Find(game.Sha1) ?? game;
        var skins = SkinManager.All();
        var labels = Labels(skins);
        string follow = $"Follow settings ({SkinManager.NameOf(SkinChoice.Resolve(null,
            MobileSettings.SkinFor(game.Platform ?? platform), MobileSettings.Skin, SkinManager.Exists))})";
        var options = new List<string> { follow };
        for (int i = 0; i < skins.Count; i++) options.Add(game.Skin == skins[i].Id ? $"✓ {labels[i]}" : labels[i]);

        string? choice = await page.DisplayActionSheetAsync($"Skin for {game.DisplayName}", "Cancel", null, options.ToArray());
        if (choice is null || choice == "Cancel") return false;
        string? id = choice == follow ? null : skins[options.IndexOf(choice) - 1].Id;
        if (id == game.Skin) return false;
        App.Library.SetSkin(game, id);
        return true;
    }
}
