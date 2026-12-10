using System.Numerics;
using System.Runtime.InteropServices;
using AcidBoy.Core;
using Raylib_cs;

namespace AcidBoy.Desktop.Video;

/// <summary>
/// GPU post-processing for the game picture: one GLSL 3.30 fragment shader (OpenGL 3.3, as used by
/// Raylib on Windows, macOS and Linux) implementing every <see cref="VideoFilter"/> plus the Game Boy
/// Color and Game Boy Advance color corrections. If the shader cannot be compiled the picture is drawn unfiltered.
/// </summary>
internal sealed unsafe class VideoEffects : IDisposable
{
    private const string FragmentShader = """
        #version 330

        in vec2 fragTexCoord;
        in vec4 fragColor;
        uniform sampler2D texture0;
        uniform vec4 colDiffuse;

        uniform vec2 sourceSize;      // emulator frame size in pixels
        uniform vec2 outputSize;      // size the frame is drawn at, in screen pixels
        uniform int mode;             // 0 none, 1 scanlines, 2 LCD grid, 3 CRT, 4 smooth
        uniform float strength;       // 0..1
        uniform int colorCorrection;  // 0 none, 1 Game Boy Color LCD, 2 Game Boy Advance LCD

        out vec4 finalColor;

        // The GBC screen mixes channels and is less saturated than a modern display.
        vec3 correctGbc(vec3 c)
        {
            vec3 lin = pow(c, vec3(2.2));
            vec3 mixed = vec3(dot(lin, vec3(26.0, 4.0, 2.0)),
                              dot(lin, vec3(0.0, 24.0, 8.0)),
                              dot(lin, vec3(6.0, 4.0, 22.0))) / 32.0;
            return pow(mixed, vec3(1.0 / 2.2));
        }

        // The GBA screen, from libretro's gba-color shader (Pokefan531 and hunterk, public domain), sRGB profile
        // with no extra darkening: https://github.com/libretro/slang-shaders/blob/master/handheld/shaders/color/gba-color.slang
        // Columns are the red, green and blue inputs' contributions, as in the original.
        vec3 correctGba(vec3 c)
        {
            const mat3 gba = mat3(0.905, 0.10, 0.1575,
                                  0.195, 0.65, 0.1425,
                                  -0.10, 0.25, 0.70);
            const float lum = 0.91;
            vec3 lin = pow(c, vec3(2.2));
            return pow(clamp(gba * lin * lum, 0.0, 1.0), vec3(1.0 / 2.2));
        }

        void main()
        {
            vec2 uv = fragTexCoord;

            if (mode == 3)
            {
                // Barrel distortion; anything pushed off the tube is black.
                vec2 cc = uv * 2.0 - 1.0;
                cc += cc * (cc.yx * cc.yx) * vec2(0.06, 0.08) * (0.5 + strength);
                uv = cc * 0.5 + 0.5;
                if (uv.x < 0.0 || uv.y < 0.0 || uv.x > 1.0 || uv.y > 1.0)
                {
                    finalColor = vec4(0.0, 0.0, 0.0, 1.0);
                    return;
                }
            }

            vec3 color = texture(texture0, uv).rgb;
            if (colorCorrection == 1) color = correctGbc(color);
            else if (colorCorrection == 2) color = correctGba(color);

            vec2 cell = fract(uv * sourceSize);               // position inside the source pixel
            float scale = outputSize.y / sourceSize.y;        // screen pixels per source pixel
            // Fade line effects out at small scales, where they would only alias.
            float amount = strength * clamp((scale - 1.5) / 1.5, 0.0, 1.0);

            if (mode == 1 || mode == 3)
            {
                float d = abs(cell.y - 0.5) * 2.0;            // 0 at the row centre, 1 at its edge
                color *= 1.0 - amount * 0.8 * smoothstep(0.3, 1.0, d);
                color *= 1.0 + amount * 0.15;                 // keep overall brightness
            }

            if (mode == 2)
            {
                vec2 d = abs(cell - 0.5) * 2.0;
                float edge = max(d.x, d.y);
                float gap = smoothstep(1.0 - 2.0 / max(scale, 2.0), 1.0, edge);
                color *= 1.0 - amount * 0.7 * gap;
            }

            if (mode == 3)
            {
                vec3 mask = vec3(1.0 - 0.3 * strength);
                mask[int(mod(gl_FragCoord.x, 3.0))] = 1.0;    // aperture grille
                color *= mask * (1.0 + 0.2 * strength);
                vec2 v = uv * (1.0 - uv.yx);
                color *= clamp(pow(v.x * v.y * 20.0, 0.2), 0.0, 1.0);  // vignette
            }

            finalColor = vec4(clamp(color, 0.0, 1.0), 1.0) * colDiffuse * fragColor;
        }
        """;

    private Shader _shader;
    private int _sourceSize, _outputSize, _mode, _strength, _colorCorrection;
    private bool _active;

    /// <summary>True when the shader compiled; otherwise every filter falls back to plain drawing.</summary>
    public bool Available { get; private set; }

    /// <summary>Compiles the shader. Requires an OpenGL context (call after InitWindow).</summary>
    public void Load()
    {
        IntPtr fs = Marshal.StringToHGlobalAnsi(FragmentShader);
        try
        {
            // A null vertex shader selects Raylib's default one.
            _shader = Raylib.LoadShaderFromMemory((sbyte*)null, (sbyte*)fs);
        }
        finally
        {
            Marshal.FreeHGlobal(fs);
        }

        Available = Raylib.IsShaderValid(_shader) && _shader.Id != Rlgl.GetShaderIdDefault();
        if (!Available)
        {
            Console.Error.WriteLine("Video effects shader unavailable; drawing without filters.");
            return;
        }

        _sourceSize = Raylib.GetShaderLocation(_shader, "sourceSize");
        _outputSize = Raylib.GetShaderLocation(_shader, "outputSize");
        _mode = Raylib.GetShaderLocation(_shader, "mode");
        _strength = Raylib.GetShaderLocation(_shader, "strength");
        _colorCorrection = Raylib.GetShaderLocation(_shader, "colorCorrection");
    }

    /// <summary>The texture sampling a filter needs (only <see cref="VideoFilter.Smooth"/> interpolates).</summary>
    public static TextureFilter TextureFilterFor(VideoFilter filter) =>
        filter == VideoFilter.Smooth ? TextureFilter.Bilinear : TextureFilter.Point;

    /// <summary>
    /// The correction to draw a console's picture with: the one its screen needs (none for monochrome and Super Game
    /// Boy pictures) when the setting is on.
    /// </summary>
    public static ColorCorrection CorrectionFor(bool setting, ColorCorrection console) =>
        setting ? console : ColorCorrection.None;

    /// <summary>Starts drawing with the effect; does nothing when no shader work is needed.</summary>
    public void Begin(VideoFilter filter, float strength, ColorCorrection colorCorrection, Vector2 sourceSize, Vector2 outputSize)
    {
        _active = Available && (colorCorrection != ColorCorrection.None || filter is VideoFilter.Scanlines or VideoFilter.LcdGrid or VideoFilter.Crt);
        if (!_active) return;

        Raylib.BeginShaderMode(_shader);
        Raylib.SetShaderValue(_shader, _sourceSize, sourceSize, ShaderUniformDataType.Vec2);
        Raylib.SetShaderValue(_shader, _outputSize, outputSize, ShaderUniformDataType.Vec2);
        Raylib.SetShaderValue(_shader, _mode, (int)filter, ShaderUniformDataType.Int);
        Raylib.SetShaderValue(_shader, _strength, Math.Clamp(strength, 0f, 1f), ShaderUniformDataType.Float);
        Raylib.SetShaderValue(_shader, _colorCorrection, ShaderMode(colorCorrection), ShaderUniformDataType.Int);
    }

    /// <summary>The shader's <c>colorCorrection</c> value.</summary>
    internal static int ShaderMode(ColorCorrection correction) => correction switch
    {
        ColorCorrection.Gbc => 1,
        ColorCorrection.Gba => 2,
        _ => 0,
    };

    public void End()
    {
        if (_active) Raylib.EndShaderMode();
        _active = false;
    }

    public void Dispose()
    {
        if (Available) Raylib.UnloadShader(_shader);
        Available = false;
    }
}
