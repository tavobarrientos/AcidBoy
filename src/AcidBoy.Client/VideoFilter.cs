namespace AcidBoy.Client;

/// <summary>Post-processing filter applied when the emulator picture is drawn (the desktop's GLSL shader, the mobile app's SkSL one).</summary>
public enum VideoFilter
{
    /// <summary>Sharp, unfiltered pixels.</summary>
    None,
    /// <summary>Dark gaps between pixel rows, like a CRT TV.</summary>
    Scanlines,
    /// <summary>Thin gaps around every pixel, like the Game Boy's LCD.</summary>
    LcdGrid,
    /// <summary>Curved screen, scanlines, RGB aperture mask and vignette.</summary>
    Crt,
    /// <summary>Bilinear smoothing.</summary>
    Smooth,
}

public static class VideoFilters
{
    /// <summary>The name shown in settings.</summary>
    public static string Describe(this VideoFilter filter) => filter switch
    {
        VideoFilter.LcdGrid => "LCD grid",
        VideoFilter.Crt => "CRT",
        _ => filter.ToString(),
    };

    /// <summary>Whether the filter draws lines or a mask, so <c>EffectStrength</c> applies to it.</summary>
    public static bool HasStrength(this VideoFilter filter) => filter is VideoFilter.Scanlines or VideoFilter.LcdGrid or VideoFilter.Crt;
}
