using AcidBoy.Core;

namespace AcidBoy.GB.Sgb;

/// <summary>
/// The Super Game Boy side of the system: receives command packets through the joypad register,
/// keeps the palettes, attribute map and border data, and produces the colorized (optionally
/// bordered) output frame via <see cref="SgbVideo"/>.
///
/// SNES-side features (SOUND/SOU_TRN, DATA_SND/DATA_TRN/JUMP, OBJ_TRN) are accepted and ignored.
/// </summary>
public sealed class SuperGameBoy
{
    public const int AttributeColumns = 20;
    public const int AttributeRows = 18;
    public const int AttributeFileCount = 45;
    public const int AttributeFileSize = 90;
    public const int SystemPaletteCount = 512;
    public const int TransferSize = 4096;

    /// <summary>The SGB BIOS default palette (light to dark), in BGR555.</summary>
    public static readonly ushort[] DefaultPalette = [0x67BF, 0x265B, 0x10B5, 0x2866];

    private readonly Joypad _joypad;
    private readonly Ppu _ppu;
    private readonly bool _commandsEnabled;
    private readonly SgbVideo _video;
    private SgbCommand? _pendingTransfer;
    private int _pendingTransferParameter;

    // State read by SgbVideo and tests.
    internal readonly ushort[] Palettes = new ushort[16];                       // 4 palettes x 4 colors
    internal readonly ushort[] SystemPalettes = new ushort[SystemPaletteCount * 4];
    internal readonly byte[] AttributeMap = new byte[AttributeColumns * AttributeRows];
    internal readonly byte[] AttributeFiles = new byte[AttributeFileCount * AttributeFileSize];
    internal readonly byte[] BorderTiles = new byte[256 * 32];                  // 4bpp SNES tiles
    internal readonly byte[] BorderMap = new byte[32 * 32 * 2];                 // tile, attributes
    internal readonly ushort[] BorderPalettes = new ushort[4 * 16];             // SNES palettes 4-7

    /// <param name="joypad">Joypad whose P1 writes carry the command packets.</param>
    /// <param name="ppu">Source of the shade frames that get colorized and of VRAM transfers.</param>
    /// <param name="commandsEnabled">
    /// The SGB BIOS only honors commands from cartridges whose header enables SGB functions
    /// (<see cref="Cartridges.CartridgeHeader.SupportsSgb"/>). Other games still get the default colors.
    /// </param>
    public SuperGameBoy(Joypad joypad, Ppu ppu, bool commandsEnabled)
    {
        _joypad = joypad;
        _ppu = ppu;
        _commandsEnabled = commandsEnabled;
        _video = new SgbVideo(this, ppu);

        for (int i = 0; i < 4; i++)
            DefaultPalette.CopyTo(Palettes, i * 4);

        Receiver.CommandReceived += OnCommand;
        joypad.SelectWritten = Receiver.OnSelectWrite;
        ppu.FrameFinished = OnFrameFinished;
        _video.Render();
    }

    public SgbPacketReceiver Receiver { get; } = new();

    public SgbMask Mask { get; private set; }

    /// <summary>True once the game uploaded a border (PCT_TRN).</summary>
    public bool BorderLoaded { get; private set; }

    /// <summary>Draw the 256x224 SNES border around the Game Boy screen.</summary>
    public bool BorderEnabled
    {
        get => _video.BorderEnabled;
        set
        {
            if (_video.BorderEnabled == value) return;
            _video.BorderEnabled = value;
            _video.Render();
        }
    }

    public int FrameWidth => _video.Width;
    public int FrameHeight => _video.Height;
    public ReadOnlySpan<uint> FrameBuffer => _video.FrameBuffer;

    /// <summary>Raised for every command received, including ignored ones (diagnostics).</summary>
    public event Action<SgbCommand>? CommandReceived;

    // ------------------------------------------------------------------ save states

    /// <summary>Saves the palettes, attributes, border, mask, a VRAM transfer waiting for its frame, the packet receiver and the screen.</summary>
    internal void Save(StateWriter w)
    {
        w.BeginChunk("SGB ", 1);
        w.Write(Palettes);
        w.Write(SystemPalettes);
        w.Write(AttributeMap);
        w.Write(AttributeFiles);
        w.Write(BorderTiles);
        w.Write(BorderMap);
        w.Write(BorderPalettes);
        w.Write((byte)Mask);
        w.Write(BorderLoaded);
        w.Write(_pendingTransfer is not null);
        w.Write((byte)(_pendingTransfer ?? 0));
        w.Write(_pendingTransferParameter);
        Receiver.Save(w);
        _video.Save(w);
        w.EndChunk();
    }

    /// <summary>Loads what <see cref="Save"/> wrote and renders the output; the PPU must be loaded first.</summary>
    internal void Load(StateReader r)
    {
        r.OpenChunk("SGB ", 1);
        r.ReadInto<ushort>(Palettes);
        r.ReadInto<ushort>(SystemPalettes);
        r.ReadInto<byte>(AttributeMap);
        r.ReadInto<byte>(AttributeFiles);
        r.ReadInto<byte>(BorderTiles);
        r.ReadInto<byte>(BorderMap);
        r.ReadInto<ushort>(BorderPalettes);
        Mask = (SgbMask)(r.ReadByte() & 0x03);
        BorderLoaded = r.ReadBool();
        bool pending = r.ReadBool();
        var transfer = (SgbCommand)r.ReadByte();
        _pendingTransfer = pending ? transfer : null;
        _pendingTransferParameter = r.ReadInt32();
        Receiver.Load(r);
        _video.Load(r);
        r.EndChunk();
        for (int i = 0; i < AttributeMap.Length; i++) AttributeMap[i] &= 0x03;
        _video.Render();
    }

    // ------------------------------------------------------------------ frames

    private void OnFrameFinished(bool lcdOn)
    {
        // VRAM transfers read the next frame the LCD actually displays.
        if (lcdOn && _pendingTransfer is { } transfer)
        {
            _pendingTransfer = null;
            CompleteTransfer(transfer, CaptureVramTransfer(_ppu.ShadeFrame));
        }
        _video.Render();
    }

    /// <summary>Re-encodes the displayed screen as 4 KiB of 2bpp tiles (20 tiles per row, 256 tiles).</summary>
    internal static byte[] CaptureVramTransfer(ReadOnlySpan<byte> shades)
    {
        var data = new byte[TransferSize];
        for (int tile = 0; tile < 256; tile++)
        {
            int left = (tile % 20) * 8;
            int top = (tile / 20) * 8;
            for (int row = 0; row < 8; row++)
            {
                int lo = 0, hi = 0;
                int line = (top + row) * Ppu.Width + left;
                for (int px = 0; px < 8; px++)
                {
                    int shade = shades[line + px];
                    lo |= (shade & 1) << (7 - px);
                    hi |= (shade >> 1) << (7 - px);
                }
                data[tile * 16 + row * 2] = (byte)lo;
                data[tile * 16 + row * 2 + 1] = (byte)hi;
            }
        }
        return data;
    }

    private void CompleteTransfer(SgbCommand command, byte[] data)
    {
        switch (command)
        {
            case SgbCommand.PalTrn:
                for (int i = 0; i < SystemPalettes.Length; i++)
                    SystemPalettes[i] = Color(data, i * 2);
                break;

            case SgbCommand.AttrTrn:
                data.AsSpan(0, AttributeFiles.Length).CopyTo(AttributeFiles);
                break;

            case SgbCommand.ChrTrn:
                if ((_pendingTransferParameter & 0x02) != 0) break; // OBJ tiles (SNES sprites): unsupported
                data.CopyTo(BorderTiles, (_pendingTransferParameter & 0x01) * TransferSize);
                break;

            case SgbCommand.PctTrn:
                data.AsSpan(0, BorderMap.Length).CopyTo(BorderMap);
                for (int i = 0; i < BorderPalettes.Length; i++)
                    BorderPalettes[i] = Color(data, BorderMap.Length + i * 2);
                BorderLoaded = true;
                break;
        }
    }

    // ------------------------------------------------------------------ commands

    private void OnCommand(SgbCommand command, ReadOnlySpan<byte> data)
    {
        if (!_commandsEnabled) return;
        CommandReceived?.Invoke(command);

        switch (command)
        {
            case SgbCommand.Pal01: SetPalettePair(data, 0, 1); break;
            case SgbCommand.Pal23: SetPalettePair(data, 2, 3); break;
            case SgbCommand.Pal03: SetPalettePair(data, 0, 3); break;
            case SgbCommand.Pal12: SetPalettePair(data, 1, 2); break;
            case SgbCommand.AttrBlk: AttributeBlocks(data); break;
            case SgbCommand.AttrLin: AttributeLines(data); break;
            case SgbCommand.AttrDiv: AttributeDivide(data); break;
            case SgbCommand.AttrChr: AttributeCharacters(data); break;
            case SgbCommand.PalSet: PaletteSet(data); break;
            case SgbCommand.AttrSet:
                ApplyAttributeFile(data[1] & 0x3F);
                if ((data[1] & 0x40) != 0) Mask = SgbMask.None;
                break;
            case SgbCommand.MaskEn:
                Mask = (SgbMask)(data[1] & 0x03);
                break;
            case SgbCommand.MltReq:
                _joypad.SetPlayerCount((data[1] & 0x03) switch { 1 => 2, 3 => 4, _ => 1 });
                break;
            case SgbCommand.PalTrn:
            case SgbCommand.AttrTrn:
            case SgbCommand.ChrTrn:
            case SgbCommand.PctTrn:
                _pendingTransfer = command;
                _pendingTransferParameter = data[1];
                break;
            // SOUND, SOU_TRN, DATA_SND, DATA_TRN, JUMP, ATRC_EN, TEST_EN, ICON_EN, OBJ_TRN, PAL_PRI: ignored.
        }

        _video.Render();
    }

    private static ushort Color(ReadOnlySpan<byte> data, int offset) =>
        (ushort)((data[offset] | (data[offset + 1] << 8)) & 0x7FFF);

    /// <summary>PAL01/PAL23/PAL03/PAL12: color 0 followed by colors 1-3 of two palettes.</summary>
    private void SetPalettePair(ReadOnlySpan<byte> data, int first, int second)
    {
        ushort color0 = Color(data, 1);
        for (int i = 0; i < 3; i++)
        {
            Palettes[first * 4 + 1 + i] = Color(data, 3 + i * 2);
            Palettes[second * 4 + 1 + i] = Color(data, 9 + i * 2);
        }
        SetSharedColor0(color0);
    }

    /// <summary>Color 0 is shared by all four palettes.</summary>
    private void SetSharedColor0(ushort color0)
    {
        for (int p = 0; p < 4; p++) Palettes[p * 4] = color0;
    }

    /// <summary>PAL_SET: pick four of the 512 system palettes, optionally apply an attribute file.</summary>
    private void PaletteSet(ReadOnlySpan<byte> data)
    {
        for (int p = 0; p < 4; p++)
        {
            int index = (data[1 + p * 2] | (data[2 + p * 2] << 8)) & 0x1FF;
            SystemPalettes.AsSpan(index * 4, 4).CopyTo(Palettes.AsSpan(p * 4, 4));
        }
        SetSharedColor0(Palettes[0]);

        int attribute = data[9];
        if ((attribute & 0x80) != 0) ApplyAttributeFile(attribute & 0x3F);
        if ((attribute & 0x40) != 0) Mask = SgbMask.None;
    }

    private void ApplyAttributeFile(int file)
    {
        if (file >= AttributeFileCount) return;
        int baseOffset = file * AttributeFileSize;
        for (int cell = 0; cell < AttributeMap.Length; cell++)
        {
            int b = AttributeFiles[baseOffset + cell / 4];
            AttributeMap[cell] = (byte)((b >> (6 - (cell % 4) * 2)) & 0x03);
        }
    }

    private void SetAttribute(int x, int y, int palette)
    {
        if ((uint)x < AttributeColumns && (uint)y < AttributeRows)
            AttributeMap[y * AttributeColumns + x] = (byte)palette;
    }

    /// <summary>ATTR_BLK: color rectangles. Each data set: control, palettes, X1, Y1, X2, Y2.</summary>
    private void AttributeBlocks(ReadOnlySpan<byte> data)
    {
        int count = data[1];
        for (int set = 0; set < count; set++)
        {
            int offset = 2 + set * 6;
            if (offset + 6 > data.Length) break;

            int control = data[offset];
            int palettes = data[offset + 1];
            int x1 = data[offset + 2] & 0x1F, y1 = data[offset + 3] & 0x1F;
            int x2 = data[offset + 4] & 0x1F, y2 = data[offset + 5] & 0x1F;

            bool inside = (control & 0x01) != 0;
            bool line = (control & 0x02) != 0;
            bool outside = (control & 0x04) != 0;
            int insidePalette = palettes & 0x03;
            int linePalette = (palettes >> 2) & 0x03;
            int outsidePalette = (palettes >> 4) & 0x03;

            // With only "inside" or only "outside" set, the surrounding line takes that palette too.
            if (inside && !line && !outside) { line = true; linePalette = insidePalette; }
            else if (outside && !line && !inside) { line = true; linePalette = outsidePalette; }

            for (int y = 0; y < AttributeRows; y++)
            {
                for (int x = 0; x < AttributeColumns; x++)
                {
                    bool withinX = x >= x1 && x <= x2;
                    bool withinY = y >= y1 && y <= y2;
                    bool interior = x > x1 && x < x2 && y > y1 && y < y2;

                    if (interior)
                    {
                        if (inside) SetAttribute(x, y, insidePalette);
                    }
                    else if (withinX && withinY)
                    {
                        if (line) SetAttribute(x, y, linePalette);
                    }
                    else if (outside)
                    {
                        SetAttribute(x, y, outsidePalette);
                    }
                }
            }
        }
    }

    /// <summary>ATTR_LIN: color whole rows or columns. Each byte: line (0-4), palette (5-6), horizontal (7).</summary>
    private void AttributeLines(ReadOnlySpan<byte> data)
    {
        int count = data[1];
        for (int i = 0; i < count && 2 + i < data.Length; i++)
        {
            int value = data[2 + i];
            int line = value & 0x1F;
            int palette = (value >> 5) & 0x03;
            if ((value & 0x80) != 0)
            {
                for (int x = 0; x < AttributeColumns; x++) SetAttribute(x, line, palette);
            }
            else
            {
                for (int y = 0; y < AttributeRows; y++) SetAttribute(line, y, palette);
            }
        }
    }

    /// <summary>ATTR_DIV: split the screen at one row or column into three palette areas.</summary>
    private void AttributeDivide(ReadOnlySpan<byte> data)
    {
        int value = data[1];
        int afterPalette = value & 0x03;          // right of / below the line
        int beforePalette = (value >> 2) & 0x03;  // left of / above the line
        int linePalette = (value >> 4) & 0x03;
        bool horizontal = (value & 0x40) != 0;
        int position = data[2] & 0x1F;

        for (int y = 0; y < AttributeRows; y++)
        {
            for (int x = 0; x < AttributeColumns; x++)
            {
                int coordinate = horizontal ? y : x;
                int palette = coordinate < position ? beforePalette
                    : coordinate == position ? linePalette
                    : afterPalette;
                SetAttribute(x, y, palette);
            }
        }
    }

    /// <summary>ATTR_CHR: write palette numbers cell by cell, 4 per byte (MSB first).</summary>
    private void AttributeCharacters(ReadOnlySpan<byte> data)
    {
        int x = data[1];
        int y = data[2];
        int count = data[3] | (data[4] << 8);
        bool vertical = data[5] != 0;

        for (int i = 0; i < count && 6 + i / 4 < data.Length; i++)
        {
            if (x >= AttributeColumns || y >= AttributeRows) break;
            int palette = (data[6 + i / 4] >> (6 - (i % 4) * 2)) & 0x03;
            SetAttribute(x, y, palette);

            if (vertical)
            {
                if (++y == AttributeRows) { y = 0; x++; }
            }
            else if (++x == AttributeColumns)
            {
                x = 0;
                y++;
            }
        }
    }
}
