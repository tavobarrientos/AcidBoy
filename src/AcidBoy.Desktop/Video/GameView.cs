using System.Numerics;
using AcidBoy.Core;
using Raylib_cs;

namespace AcidBoy.Desktop.Video;

/// <summary>
/// One emulated screen on the window: its texture (resized with the frame, e.g. for the SGB
/// border), optional frame blending, and drawing with the video effects.
/// </summary>
internal sealed class GameView : IDisposable
{
    private readonly FrameBlender _blender = new();
    private Texture2D _texture;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Makes sure the texture matches the frame size.</summary>
    public void Ensure(int width, int height, TextureFilter filter)
    {
        if (width == Width && height == Height) return;
        if (Width != 0) Raylib.UnloadTexture(_texture);

        Image blank = Raylib.GenImageColor(width, height, Color.Black);
        _texture = Raylib.LoadTextureFromImage(blank);
        Raylib.UnloadImage(blank);
        Raylib.SetTextureFilter(_texture, filter);
        Width = width;
        Height = height;
    }

    public void SetFilter(TextureFilter filter)
    {
        if (Width != 0) Raylib.SetTextureFilter(_texture, filter);
    }

    /// <summary>Feeds a finished frame to the frame blender.</summary>
    public void PushFrame(IEmulator emulator, bool blending)
    {
        if (blending) _blender.Push(emulator.FrameBuffer);
    }

    /// <summary>Copies the current picture (frame-blended if enabled) into the texture.</summary>
    public void Upload(IEmulator emulator, bool blending, TextureFilter filter)
    {
        Ensure(emulator.FrameWidth, emulator.FrameHeight, filter);
        ReadOnlySpan<uint> frame = emulator.FrameBuffer;
        if (blending && _blender.Output.Length == frame.Length) frame = _blender.Output;
        Raylib.UpdateTexture(_texture, frame);
    }

    /// <summary>Starts over (new game, reset, size change): forgets blending and shows the raw frame.</summary>
    public void Show(IEmulator emulator, TextureFilter filter)
    {
        _blender.Reset();
        Ensure(emulator.FrameWidth, emulator.FrameHeight, filter);
        Raylib.UpdateTexture(_texture, emulator.FrameBuffer);
    }

    public void ResetBlending() => _blender.Reset();

    /// <summary>
    /// Draws the picture centered in <paramref name="area"/>: integer scaling when it fits,
    /// fractional otherwise, always keeping the aspect ratio. Returns where it was drawn.
    /// </summary>
    public Rectangle Draw(Rectangle area, VideoEffects effects, VideoFilter filter, float strength, ColorCorrection colorCorrection)
    {
        float scale = Math.Min(area.Width / Width, area.Height / Height);
        if (scale >= 1f) scale = MathF.Floor(scale);
        float w = Width * scale;
        float h = Height * scale;
        var destination = new Rectangle(area.X + (area.Width - w) / 2f, area.Y + (area.Height - h) / 2f, w, h);
        var source = new Rectangle(0, 0, Width, Height);
        effects.Begin(filter, strength, colorCorrection, new Vector2(Width, Height), new Vector2(w, h));
        Raylib.DrawTexturePro(_texture, source, destination, Vector2.Zero, 0f, Color.White);
        effects.End();
        return destination;
    }

    public void Dispose()
    {
        if (Width != 0) Raylib.UnloadTexture(_texture);
        Width = Height = 0;
    }
}
