using AcidBoy.Client;
using AcidBoy.Core;
using SkiaSharp;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// Draws the game picture with a <see cref="VideoFilter"/> and the color correction of the console's screen (Game Boy
/// Color or Game Boy Advance): the desktop's GLSL
/// shader (<c>AcidBoy.Desktop/Video/VideoEffects.cs</c>) ported to SkSL, so both apps look the same. If the shader
/// doesn't compile, the picture is drawn plain.
/// </summary>
internal sealed class ScreenEffects : IDisposable
{
    // Coordinates arrive in source pixels: the shader's local matrix maps the frame onto the screen rectangle.
    private const string Sksl = """
        uniform shader image;
        uniform float2 sourceSize;    // emulator frame size in pixels
        uniform float2 outputSize;    // size the frame is drawn at, in device pixels
        uniform float outputLeft;     // left edge of the picture, in device pixels
        uniform float mode;           // 0 none, 1 scanlines, 2 LCD grid, 3 CRT, 4 smooth
        uniform float strength;       // 0..1
        uniform float colorCorrection; // 0 none, 1 Game Boy Color LCD, 2 Game Boy Advance LCD

        // The GBC screen mixes channels and is less saturated than a modern display.
        float3 correctGbc(float3 c) {
            float3 lin = pow(c, float3(2.2));
            float3 mixed = float3(dot(lin, float3(26.0, 4.0, 2.0)),
                                  dot(lin, float3(0.0, 24.0, 8.0)),
                                  dot(lin, float3(6.0, 4.0, 22.0))) / 32.0;
            return pow(mixed, float3(1.0 / 2.2));
        }

        // The GBA screen, from libretro's gba-color shader (Pokefan531 and hunterk, public domain), sRGB profile
        // with no extra darkening: https://github.com/libretro/slang-shaders/blob/master/handheld/shaders/color/gba-color.slang
        // Columns are the red, green and blue inputs' contributions, as in the original (and the desktop's shader).
        float3 correctGba(float3 c) {
            const float3x3 gba = float3x3(0.905, 0.10, 0.1575,
                                          0.195, 0.65, 0.1425,
                                          -0.10, 0.25, 0.70);
            const float lum = 0.91;
            float3 lin = pow(c, float3(2.2));
            return pow(clamp(gba * lin * lum, 0.0, 1.0), float3(1.0 / 2.2));
        }

        half4 main(float2 p) {
            float2 uv = p / sourceSize;

            if (mode > 2.5) {
                // Barrel distortion; anything pushed off the tube is black.
                float2 cc = uv * 2.0 - 1.0;
                cc += cc * (cc.yx * cc.yx) * float2(0.06, 0.08) * (0.5 + strength);
                uv = cc * 0.5 + 0.5;
                if (uv.x < 0.0 || uv.y < 0.0 || uv.x > 1.0 || uv.y > 1.0) return half4(0.0, 0.0, 0.0, 1.0);
            }

            float3 color = float3(image.eval(uv * sourceSize).rgb);
            if (colorCorrection > 1.5) color = correctGba(color);
            else if (colorCorrection > 0.5) color = correctGbc(color);

            float2 cell = fract(uv * sourceSize);           // position inside the source pixel
            float scale = outputSize.y / sourceSize.y;      // device pixels per source pixel
            // Fade line effects out at small scales, where they would only alias.
            float amount = strength * clamp((scale - 1.5) / 1.5, 0.0, 1.0);

            if (mode > 0.5 && mode < 1.5 || mode > 2.5) {
                float d = abs(cell.y - 0.5) * 2.0;          // 0 at the row centre, 1 at its edge
                color *= 1.0 - amount * 0.8 * smoothstep(0.3, 1.0, d);
                color *= 1.0 + amount * 0.15;               // keep overall brightness
            }

            if (mode > 1.5 && mode < 2.5) {
                float2 d = abs(cell - 0.5) * 2.0;
                float edge = max(d.x, d.y);
                float gap = smoothstep(1.0 - 2.0 / max(scale, 2.0), 1.0, edge);
                color *= 1.0 - amount * 0.7 * gap;
            }

            if (mode > 2.5) {
                float k = 1.0 - 0.3 * strength;
                float column = mod(floor(outputLeft + uv.x * outputSize.x), 3.0);  // aperture grille
                float3 mask = float3(column < 0.5 ? 1.0 : k, column > 0.5 && column < 1.5 ? 1.0 : k, column > 1.5 ? 1.0 : k);
                color *= mask * (1.0 + 0.2 * strength);
                float2 v = uv * (1.0 - uv.yx);
                color *= clamp(pow(v.x * v.y * 20.0, 0.2), 0.0, 1.0);  // vignette
            }

            return half4(half3(clamp(color, 0.0, 1.0)), 1.0);
        }
        """;

    private readonly SKRuntimeEffect? _effect;
    // The GL thread draws while the UI thread disposes (Quit pops the page, and the view paints until it is gone):
    // a draw after Dispose would hand Skia a released effect and crash natively, so both hold this lock.
    private readonly Lock _gate = new();
    private bool _disposed;
    // Made once and refilled every frame (drawing thread, under _gate).
    private readonly SKRuntimeEffectUniforms? _uniforms;
    private readonly SKRuntimeEffectChildren? _children;
    private readonly SKPaint _paint = new();

    public ScreenEffects()
    {
        _effect = SKRuntimeEffect.CreateShader(Sksl, out string? errors);
        if (_effect is null) System.Diagnostics.Debug.WriteLine($"AcidBoy: video effects unavailable: {errors}");
        else
        {
            _uniforms = new SKRuntimeEffectUniforms(_effect);
            _children = new SKRuntimeEffectChildren(_effect);
        }
    }

    /// <summary>False when the shader didn't compile; only Smooth works then.</summary>
    public bool Available => _effect is not null;

    /// <summary>
    /// Draws <paramref name="image"/> into <paramref name="screen"/> (device pixels), corrected for
    /// <paramref name="colorCorrection"/>'s screen (<see cref="ColorCorrection.None"/> when the setting is off).
    /// </summary>
    public void Draw(SKCanvas canvas, SKImage image, SKRect screen, VideoFilter filter, float strength, ColorCorrection colorCorrection)
    {
        lock (_gate) DrawLocked(canvas, image, screen, filter, strength, colorCorrection);
    }

    private void DrawLocked(SKCanvas canvas, SKImage image, SKRect screen, VideoFilter filter, float strength, ColorCorrection colorCorrection)
    {
        var sampling = filter == VideoFilter.Smooth
            ? new SKSamplingOptions(SKFilterMode.Linear)
            : new SKSamplingOptions(SKFilterMode.Nearest);

        if (_effect is null || _uniforms is null || _children is null || _disposed
            || !(colorCorrection != ColorCorrection.None || filter.HasStrength()))
        {
            canvas.DrawImage(image, screen, sampling, null);
            return;
        }

        using var source = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
        var uniforms = _uniforms;
        uniforms["sourceSize"] = new SKSize(image.Width, image.Height);
        uniforms["outputSize"] = new SKSize(screen.Width, screen.Height);
        uniforms["outputLeft"] = screen.Left;
        uniforms["mode"] = (float)filter;
        uniforms["strength"] = Math.Clamp(strength, 0f, 1f);
        uniforms["colorCorrection"] = colorCorrection switch
        {
            ColorCorrection.Gbc => 1f,
            ColorCorrection.Gba => 2f,
            _ => 0f,
        };
        _children["image"] = source;
        var toScreen = SKMatrix.CreateScaleTranslation(screen.Width / image.Width, screen.Height / image.Height, screen.Left, screen.Top);
        using var shader = _effect.ToShader(uniforms, _children, toScreen);
        _paint.Shader = shader;
        canvas.DrawRect(screen, _paint);
        _paint.Shader = null;
        _children.Reset(); // the source is disposed when this returns
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _uniforms?.Dispose();
            _children?.Dispose();
            _paint.Dispose();
            _effect?.Dispose();
        }
    }
}
