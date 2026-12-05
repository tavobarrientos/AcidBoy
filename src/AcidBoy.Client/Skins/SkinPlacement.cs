namespace AcidBoy.Client.Skins;

/// <summary>
/// Where a <see cref="SkinLayout"/> lands in a region of the screen: scaled uniformly to fit, centered across, and
/// placed top, middle or bottom (<see cref="SkinLayout.Align"/>) when the region is taller. Phones come in many shapes; the layout
/// keeps its own and the rest of the region shows the skin's background color.
/// </summary>
public readonly record struct SkinPlacement(float Scale, float OffsetX, float OffsetY, float Width, float Height)
{
    /// <summary>Places <paramref name="layout"/> in a region <paramref name="regionWidth"/> by <paramref name="regionHeight"/> (region coordinates).</summary>
    public static SkinPlacement Fit(SkinLayout layout, float regionWidth, float regionHeight)
    {
        float scale = Math.Max(Math.Min(regionWidth / layout.Width, regionHeight / layout.Height), 0.0001f);
        float width = layout.Width * scale, height = layout.Height * scale;
        float spareX = regionWidth - width, spareY = regionHeight - height;
        // Across it is always centered; down it sits where Align says (portrait skins default to the bottom, near the thumbs).
        float y = layout.Align switch
        {
            SkinAlign.Top => 0,
            SkinAlign.Bottom => spareY,
            _ => spareY / 2,
        };
        return new SkinPlacement(scale, spareX / 2, y, width, height);
    }

    /// <summary>The layout's own area, in region coordinates.</summary>
    public SkinRect Bounds => new(OffsetX, OffsetY, Width, Height);

    public SkinRect Map(SkinRect rect) => new(OffsetX + rect.X * Scale, OffsetY + rect.Y * Scale, rect.Width * Scale, rect.Height * Scale);

    /// <summary>A rectangle grown by touch slack given in reference units.</summary>
    public SkinRect Map(SkinRect rect, SkinInsets extend) =>
        Map(new SkinRect(rect.X - extend.Left, rect.Y - extend.Top, rect.Width + extend.Left + extend.Right, rect.Height + extend.Top + extend.Bottom));

    /// <summary>
    /// The picture's place inside a screen area: as large as fits with its own aspect, centered, and in whole-number
    /// steps when <paramref name="integerScale"/> and that still fills at least 2x (like the app's own layout).
    /// </summary>
    public static SkinRect FitPicture(SkinRect area, int frameWidth, int frameHeight, bool integerScale)
    {
        float scale = Math.Min(area.Width / frameWidth, area.Height / frameHeight);
        if (integerScale && MathF.Floor(scale) >= 2) scale = MathF.Floor(scale);
        scale = Math.Max(scale, 0.1f);
        float width = frameWidth * scale, height = frameHeight * scale;
        return new SkinRect(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }
}
