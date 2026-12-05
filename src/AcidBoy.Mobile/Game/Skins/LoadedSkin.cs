using AcidBoy.Client.Skins;
using SkiaSharp;

namespace AcidBoy.Mobile.Game.Skins;

/// <summary>A skin ready to draw: its definition and its images, decoded once.</summary>
public sealed class LoadedSkin : IDisposable
{
    /// <summary>The largest image side a skin may use.</summary>
    public const int MaxImageSide = 4096;

    private readonly Dictionary<string, SKImage> _images;

    private LoadedSkin(SkinDefinition definition, Dictionary<string, SKImage> images)
    {
        Definition = definition;
        _images = images;
    }

    public SkinDefinition Definition { get; }
    public string Id => Definition.Id;

    /// <summary>A decoded image the skin names, or null (no name, or it didn't decode).</summary>
    public SKImage? Image(string? name) => name is not null && _images.TryGetValue(name, out var image) ? image : null;

    /// <summary>Decodes every image of a pack. Images that don't decode or are too large are left out (the element falls back to vector drawing).</summary>
    public static LoadedSkin Create(SkinPack pack)
    {
        var images = new Dictionary<string, SKImage>(StringComparer.Ordinal);
        foreach (string name in pack.Definition.ImageNames())
        {
            if (pack.Read(name) is not { } bytes) continue;
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null) continue;
            if (codec.Info.Width > MaxImageSide || codec.Info.Height > MaxImageSide)
            {
                System.Diagnostics.Debug.WriteLine($"AcidBoy: skin image {name} is larger than {MaxImageSide} px; left out.");
                continue;
            }
            // Decoded now, not on the first frame that draws it.
            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap is not null && SKImage.FromBitmap(bitmap) is { } image) images[name] = image;
        }
        return new LoadedSkin(pack.Definition, images);
    }

    public void Dispose()
    {
        foreach (var image in _images.Values) image.Dispose();
        _images.Clear();
    }
}
