using AcidBoy.Client.SaveStates;
using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// A menu whose rows stand for save states, with the selected row's picture (the state's thumbnail) and date beside
/// the list. The pictures are decoded once, when first shown, and freed when the screen closes.
/// </summary>
internal sealed class StateSlotsScreen(string title, Func<int, SaveStateHeader?> headerAt, Func<DateTimeOffset, string> describe)
    : MenuScreen(title)
{
    private readonly Dictionary<SaveStateHeader, Texture2D?> _pictures = new(ReferenceEqualityComparer.Instance);

    protected override float SideWidth(float panelWidth) => MathF.Round(panelWidth * 0.42f);

    protected override int MinRows => 6; // room for the picture

    protected override void DrawSide(Rectangle area)
    {
        if (Items.Count == 0 || headerAt(Math.Clamp(Selected, 0, Items.Count - 1)) is not { } header)
        {
            UiText.Draw("Empty", (int)area.X, (int)area.Y + 8, 18, UiStyle.Dim);
            return;
        }

        float captionHeight = 26;
        if (Picture(header) is { } texture)
        {
            float scale = Math.Min(area.Width / texture.Width, (area.Height - captionHeight) / texture.Height);
            if (scale >= 1f) scale = MathF.Floor(scale);
            float w = texture.Width * scale, h = texture.Height * scale;
            var destination = new Rectangle(area.X + (area.Width - w) / 2f, area.Y, w, h);
            Raylib.DrawTexturePro(texture, new Rectangle(0, 0, texture.Width, texture.Height), destination,
                System.Numerics.Vector2.Zero, 0f, Color.White);
            Raylib.DrawRectangleLinesEx(destination, 1, UiStyle.PanelEdge);
            area = new Rectangle(area.X, area.Y + h, area.Width, area.Height - h);
        }
        string caption = UiStyle.Fit(describe(header.SavedAt), 16, (int)area.Width);
        UiText.Draw(caption, (int)(area.X + (area.Width - UiText.Measure(caption, 16)) / 2f), (int)area.Y + 6, 16, UiStyle.Dim);
    }

    private Texture2D? Picture(SaveStateHeader header)
    {
        if (_pictures.TryGetValue(header, out var cached)) return cached;
        Texture2D? texture = null;
        if (header.Thumbnail.Length > 0)
        {
            Image image = Raylib.LoadImageFromMemory(".png", header.Thumbnail);
            if (Raylib.IsImageValid(image))
            {
                var loaded = Raylib.LoadTextureFromImage(image);
                Raylib.SetTextureFilter(loaded, TextureFilter.Point);
                texture = loaded;
            }
            Raylib.UnloadImage(image);
        }
        _pictures[header] = texture;
        return texture;
    }

    public override void OnHide()
    {
        foreach (var texture in _pictures.Values)
            if (texture is { } loaded) Raylib.UnloadTexture(loaded);
        _pictures.Clear();
        base.OnHide();
    }
}
