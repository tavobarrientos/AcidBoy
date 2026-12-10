using AcidBoy.Core;

namespace AcidBoy.GB.Sgb;

/// <summary>
/// Builds the Super Game Boy picture: colorizes the monochrome LCD shades with the palette chosen
/// for each 8x8 cell, applies MASK_EN, and optionally composes the 256x224 SNES border with the
/// Game Boy screen placed at (48, 40).
/// </summary>
internal sealed class SgbVideo
{
    public const int BorderWidth = 256;
    public const int BorderHeight = 224;
    public const int ScreenX = 48;
    public const int ScreenY = 40;

    private readonly SuperGameBoy _sgb;
    private readonly Ppu _ppu;
    private readonly uint[] _screen = new uint[Ppu.Width * Ppu.Height];
    private readonly uint[] _output = new uint[BorderWidth * BorderHeight];
    private readonly uint[] _colors = new uint[16];
    private readonly uint[] _borderColors = new uint[64];

    public SgbVideo(SuperGameBoy sgb, Ppu ppu)
    {
        _sgb = sgb;
        _ppu = ppu;
    }

    public bool BorderEnabled { get; set; } = true;
    public int Width => BorderEnabled ? BorderWidth : Ppu.Width;
    public int Height => BorderEnabled ? BorderHeight : Ppu.Height;
    public ReadOnlySpan<uint> FrameBuffer => _output.AsSpan(0, Width * Height);

    /// <summary>The colorized screen is state: MASK_EN's freeze keeps showing it.</summary>
    public void Save(StateWriter w)
    {
        w.BeginChunk("SGBV", 1);
        w.Write(_screen);
        w.EndChunk();
    }

    /// <summary>Restores the screen; the caller renders the output once the rest of the console is loaded.</summary>
    public void Load(StateReader r)
    {
        r.OpenChunk("SGBV", 1);
        r.ReadInto<uint>(_screen);
        r.EndChunk();
    }

    public void Render()
    {
        for (int i = 0; i < _colors.Length; i++)
            _colors[i] = ColorConversion.Rgb555ToRgba(_sgb.Palettes[i]);

        RenderScreen();

        if (BorderEnabled)
        {
            RenderBorder();
            for (int y = 0; y < Ppu.Height; y++)
                _screen.AsSpan(y * Ppu.Width, Ppu.Width).CopyTo(_output.AsSpan((ScreenY + y) * BorderWidth + ScreenX));
        }
        else
        {
            _screen.CopyTo(_output, 0);
        }
    }

    private void RenderScreen()
    {
        switch (_sgb.Mask)
        {
            case SgbMask.Freeze:
                return; // keep the previous picture
            case SgbMask.Black:
                Array.Fill(_screen, ColorConversion.Rgb(0, 0, 0));
                return;
            case SgbMask.Color0:
                Array.Fill(_screen, _colors[0]);
                return;
        }

        ReadOnlySpan<byte> shades = _ppu.ShadeFrame;
        byte[] attributes = _sgb.AttributeMap;
        for (int y = 0; y < Ppu.Height; y++)
        {
            int attributeRow = (y >> 3) * SuperGameBoy.AttributeColumns;
            int line = y * Ppu.Width;
            for (int x = 0; x < Ppu.Width; x++)
            {
                int palette = attributes[attributeRow + (x >> 3)];
                _screen[line + x] = _colors[palette * 4 + shades[line + x]];
            }
        }
    }

    /// <summary>Draws the 32x28 visible border tiles; color 0 of a tile shows the backdrop (SGB color 0).</summary>
    private void RenderBorder()
    {
        for (int i = 0; i < _borderColors.Length; i++)
            _borderColors[i] = ColorConversion.Rgb555ToRgba(_sgb.BorderPalettes[i]);

        uint backdrop = _colors[0];
        byte[] map = _sgb.BorderMap;
        byte[] tiles = _sgb.BorderTiles;

        for (int ty = 0; ty < BorderHeight / 8; ty++)
        {
            for (int tx = 0; tx < BorderWidth / 8; tx++)
            {
                int entry = (ty * 32 + tx) * 2;
                int tile = map[entry];
                int attributes = map[entry + 1];
                int palette = (attributes >> 2) & 0x03; // SNES palettes 4-7
                bool flipX = (attributes & 0x40) != 0;
                bool flipY = (attributes & 0x80) != 0;
                int tileBase = tile * 32;

                for (int py = 0; py < 8; py++)
                {
                    int row = flipY ? 7 - py : py;
                    int p0 = tiles[tileBase + row * 2];
                    int p1 = tiles[tileBase + row * 2 + 1];
                    int p2 = tiles[tileBase + 16 + row * 2];
                    int p3 = tiles[tileBase + 16 + row * 2 + 1];
                    int outRow = (ty * 8 + py) * BorderWidth + tx * 8;

                    for (int px = 0; px < 8; px++)
                    {
                        int bit = flipX ? px : 7 - px;
                        int color = ((p0 >> bit) & 1) | (((p1 >> bit) & 1) << 1)
                                  | (((p2 >> bit) & 1) << 2) | (((p3 >> bit) & 1) << 3);
                        _output[outRow + px] = color == 0 ? backdrop : _borderColors[palette * 16 + color];
                    }
                }
            }
        }
    }
}
