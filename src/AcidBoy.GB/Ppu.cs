using AcidBoy.Core;
using AcidBoy.GB.Hardware;

namespace AcidBoy.GB;

public enum PpuMode : byte
{
    HBlank = 0,
    VBlank = 1,
    OamScan = 2,
    Drawing = 3,
}

/// <summary>
/// Picture processing unit. Timing is emulated per dot (456 dots per line, 154 lines per frame)
/// and each visible line is rendered in one go when mode 3 ends. Supports both DMG and CGB
/// features (VRAM banks, tile attributes, color palettes, CGB sprite/BG priority).
///
/// Frame buffers are 160x144 pixels packed as 0xAABBGGRR, i.e. RGBA byte order in memory on
/// little-endian machines.
/// </summary>
public sealed class Ppu
{
    public const int Width = 160;
    public const int Height = 144;
    public const int DotsPerLine = 456;
    public const int LinesPerFrame = 154;
    public const int DotsPerFrame = DotsPerLine * LinesPerFrame; // 70224

    private const int OamScanDots = 80;
    private const int DrawingDots = 172;

    /// <summary>Classic green-tinted DMG palette (lightest to darkest).</summary>
    public static readonly uint[] GreenPalette =
        [Rgb(0xE0, 0xF8, 0xD0), Rgb(0x88, 0xC0, 0x70), Rgb(0x34, 0x68, 0x56), Rgb(0x08, 0x18, 0x20)];

    public static readonly uint[] GrayPalette =
        [Rgb(0xFF, 0xFF, 0xFF), Rgb(0xAA, 0xAA, 0xAA), Rgb(0x55, 0x55, 0x55), Rgb(0x00, 0x00, 0x00)];

    private readonly Interrupts _interrupts;
    private readonly bool _colorPalettes;
    private readonly bool _tileAttributes;
    private readonly bool _cgbPriority;
    private readonly int _vramBankMask;

    internal readonly byte[] Vram; // 8 KiB per bank
    internal readonly byte[] Oam = new byte[0xA0];
    private readonly byte[] _bgPaletteRam = new byte[64];
    private readonly byte[] _objPaletteRam = new byte[64];

    private uint[] _front = new uint[Width * Height];
    private uint[] _back = new uint[Width * Height];
    // Monochrome output shades (0-3, after BGP/OBP0/OBP1). The Super Game Boy colorizes these.
    private byte[] _shadeFront = new byte[Width * Height];
    private byte[] _shadeBack = new byte[Width * Height];
    private readonly byte[] _bgColorIndex = new byte[Width];
    private readonly bool[] _bgPriority = new bool[Width];
    private readonly bool[] _spritePixelTaken = new bool[Width];
    private readonly int[] _lineSprites = new int[10];

    private byte _lcdc, _stat, _scy, _scx, _ly, _lyc, _bgp, _obp0, _obp1, _wy, _wx;
    private int _vramBank;
    private int _bcps, _ocps;
    private int _dot;
    private bool _statLine;
    private int _windowLine;
    private bool _windowYTriggered;

    public Ppu(Interrupts interrupts, HardwareModel model)
    {
        _interrupts = interrupts;
        _colorPalettes = model.Supports(HardwareFeatures.ColorPalettes);
        _tileAttributes = model.Supports(HardwareFeatures.TileAttributes);
        _cgbPriority = model.Supports(HardwareFeatures.CgbPriority);
        _vramBankMask = model.VideoRamBanks - 1;
        Vram = new byte[model.VideoRamBanks * 0x2000];
        // Without a boot ROM, start with all-white CGB palettes.
        Array.Fill(_bgPaletteRam, (byte)0xFF);
        Array.Fill(_objPaletteRam, (byte)0xFF);
        ClearFrame();
    }

    /// <summary>Palette used for DMG (non-color) rendering, lightest shade first.</summary>
    public uint[] DmgPalette { get; set; } = GreenPalette;

    /// <summary>The most recently completed frame.</summary>
    public ReadOnlySpan<uint> FrameBuffer => _front;

    /// <summary>
    /// Shade (0 = lightest, 3 = darkest) of every pixel of the last completed frame, as the
    /// monochrome LCD shows it after palette mapping. Only meaningful without color palettes.
    /// </summary>
    public ReadOnlySpan<byte> ShadeFrame => _shadeFront;

    /// <summary>
    /// Invoked after each completed frame (argument true) and when the LCD is switched off and
    /// the screen blanks (argument false). Used by the Super Game Boy.
    /// </summary>
    internal Action<bool>? FrameFinished { get; set; }

    public PpuMode Mode { get; private set; } = PpuMode.OamScan;
    public bool LcdEnabled => (_lcdc & 0x80) != 0;

    /// <summary>Set when a frame finishes (start of VBlank). Cleared by the consumer.</summary>
    public bool FrameCompleted { get; set; }

    /// <summary>Set on entering HBlank; consumed by the CGB HBlank DMA.</summary>
    internal bool HBlankStarted { get; set; }

    /// <summary>
    /// Saves memory, registers, timing and both frame buffers. The buffers' contents are copied, never their
    /// references, so <see cref="FrameBuffer"/> spans and the Super Game Boy's view stay valid. A hash
    /// (<see cref="StateWriter.ForHash"/>) leaves out the RGBA buffers: on monochrome games they are painted with
    /// <see cref="DmgPalette"/>, a host setting, and the game never reads them back (the shades stay in).
    /// </summary>
    internal void Save(StateWriter w)
    {
        w.BeginChunk("PPU ", 1);
        w.Write(Vram);
        w.Write(Oam);
        w.Write(_bgPaletteRam);
        w.Write(_objPaletteRam);
        if (!w.ForHash)
        {
            w.Write(_front);
            w.Write(_back);
        }
        w.Write(_shadeFront);
        w.Write(_shadeBack);
        w.Write(_lcdc); w.Write(_stat); w.Write(_scy); w.Write(_scx); w.Write(_ly); w.Write(_lyc);
        w.Write(_bgp); w.Write(_obp0); w.Write(_obp1); w.Write(_wy); w.Write(_wx);
        w.Write(_vramBank);
        w.Write(_bcps);
        w.Write(_ocps);
        w.Write(_dot);
        w.Write(_statLine);
        w.Write(_windowLine);
        w.Write(_windowYTriggered);
        w.Write((byte)Mode);
        w.Write(FrameCompleted);
        w.Write(HBlankStarted);
        w.EndChunk();
    }

    internal void Load(StateReader r)
    {
        r.OpenChunk("PPU ", 1);
        r.ReadInto<byte>(Vram);
        r.ReadInto<byte>(Oam);
        r.ReadInto<byte>(_bgPaletteRam);
        r.ReadInto<byte>(_objPaletteRam);
        r.ReadInto<uint>(_front);
        r.ReadInto<uint>(_back);
        r.ReadInto<byte>(_shadeFront);
        r.ReadInto<byte>(_shadeBack);
        _lcdc = r.ReadByte(); _stat = (byte)(r.ReadByte() & 0x78); _scy = r.ReadByte(); _scx = r.ReadByte();
        _ly = (byte)Math.Min((int)r.ReadByte(), LinesPerFrame - 1); _lyc = r.ReadByte();
        _bgp = r.ReadByte(); _obp0 = r.ReadByte(); _obp1 = r.ReadByte(); _wy = r.ReadByte(); _wx = r.ReadByte();
        _vramBank = r.ReadInt32() & _vramBankMask;
        _bcps = r.ReadInt32() & 0xBF;
        _ocps = r.ReadInt32() & 0xBF;
        _dot = Math.Clamp(r.ReadInt32(), 0, DotsPerLine - 1);
        _statLine = r.ReadBool();
        _windowLine = r.ReadInt32() & 0xFF;
        _windowYTriggered = r.ReadBool();
        Mode = (PpuMode)(r.ReadByte() & 0x03);
        FrameCompleted = r.ReadBool();
        HBlankStarted = r.ReadBool();
        r.EndChunk();
    }

    internal void InitializePostBoot()
    {
        _lcdc = 0x91;
        _stat = 0x00;
        _bgp = 0xFC;
        _obp0 = 0xFF;
        _obp1 = 0xFF;
        _ly = 0;
        _dot = 0;
        StartLine();
    }

    /// <summary>Advances the PPU by the given number of dots (always 4 MHz units, even in double speed).</summary>
    public void Tick(int dots)
    {
        if ((_lcdc & 0x80) == 0) return;

        for (int i = 0; i < dots; i++)
        {
            _dot++;
            switch (Mode)
            {
                case PpuMode.OamScan:
                    if (_dot == OamScanDots)
                    {
                        Mode = PpuMode.Drawing;
                        UpdateStatLine();
                    }
                    break;

                case PpuMode.Drawing:
                    if (_dot == OamScanDots + DrawingDots)
                    {
                        RenderLine();
                        Mode = PpuMode.HBlank;
                        HBlankStarted = true;
                        UpdateStatLine();
                    }
                    break;

                case PpuMode.HBlank:
                    if (_dot == DotsPerLine)
                    {
                        _dot = 0;
                        _ly++;
                        if (_ly == Height)
                        {
                            Mode = PpuMode.VBlank;
                            _interrupts.Request(InterruptFlags.VBlank);
                            (_front, _back) = (_back, _front);
                            (_shadeFront, _shadeBack) = (_shadeBack, _shadeFront);
                            FrameCompleted = true;
                            FrameFinished?.Invoke(true);
                            UpdateStatLine();
                        }
                        else
                        {
                            StartLine();
                        }
                    }
                    break;

                case PpuMode.VBlank:
                    if (_dot == DotsPerLine)
                    {
                        _dot = 0;
                        _ly++;
                        if (_ly == LinesPerFrame)
                        {
                            _ly = 0;
                            _windowLine = 0;
                            _windowYTriggered = false;
                            StartLine();
                        }
                        else
                        {
                            UpdateStatLine();
                        }
                    }
                    break;
            }
        }
    }

    private void StartLine()
    {
        if (_ly == _wy) _windowYTriggered = true;
        Mode = PpuMode.OamScan;
        UpdateStatLine();
    }

    /// <summary>STAT interrupts fire on the rising edge of the OR of all enabled sources.</summary>
    private void UpdateStatLine()
    {
        if ((_lcdc & 0x80) == 0)
        {
            _statLine = false;
            return;
        }

        bool line =
            ((_stat & 0x40) != 0 && _ly == _lyc) ||
            ((_stat & 0x08) != 0 && Mode == PpuMode.HBlank) ||
            ((_stat & 0x10) != 0 && Mode == PpuMode.VBlank) ||
            ((_stat & 0x20) != 0 && Mode == PpuMode.OamScan);

        if (line && !_statLine)
            _interrupts.Request(InterruptFlags.LcdStat);
        _statLine = line;
    }

    // ------------------------------------------------------------------ memory access

    public byte ReadVram(ushort address) => Vram[(_vramBank << 13) | (address & 0x1FFF)];

    public void WriteVram(ushort address, byte value) => Vram[(_vramBank << 13) | (address & 0x1FFF)] = value;

    public byte ReadOam(ushort address) => Oam[address - 0xFE00];

    public void WriteOam(ushort address, byte value) => Oam[address - 0xFE00] = value;

    public byte ReadRegister(ushort address)
    {
        switch (address)
        {
            case 0xFF40: return _lcdc;
            case 0xFF41:
            {
                int value = 0x80 | (_stat & 0x78);
                if (LcdEnabled)
                {
                    if (_ly == _lyc) value |= 0x04;
                    value |= (int)Mode;
                }
                return (byte)value;
            }
            case 0xFF42: return _scy;
            case 0xFF43: return _scx;
            case 0xFF44: return LcdEnabled ? _ly : (byte)0;
            case 0xFF45: return _lyc;
            case 0xFF47: return _bgp;
            case 0xFF48: return _obp0;
            case 0xFF49: return _obp1;
            case 0xFF4A: return _wy;
            case 0xFF4B: return _wx;
            case 0xFF4F: return _vramBankMask != 0 ? (byte)(~_vramBankMask | _vramBank) : (byte)0xFF;
            case 0xFF68: return _colorPalettes ? (byte)(_bcps | 0x40) : (byte)0xFF;
            case 0xFF69: return _colorPalettes ? _bgPaletteRam[_bcps & 0x3F] : (byte)0xFF;
            case 0xFF6A: return _colorPalettes ? (byte)(_ocps | 0x40) : (byte)0xFF;
            case 0xFF6B: return _colorPalettes ? _objPaletteRam[_ocps & 0x3F] : (byte)0xFF;
            default: return 0xFF;
        }
    }

    public void WriteRegister(ushort address, byte value)
    {
        switch (address)
        {
            case 0xFF40: WriteLcdc(value); break;
            case 0xFF41: _stat = (byte)(value & 0x78); UpdateStatLine(); break;
            case 0xFF42: _scy = value; break;
            case 0xFF43: _scx = value; break;
            case 0xFF44: break; // LY is read-only
            case 0xFF45: _lyc = value; UpdateStatLine(); break;
            case 0xFF47: _bgp = value; break;
            case 0xFF48: _obp0 = value; break;
            case 0xFF49: _obp1 = value; break;
            case 0xFF4A: _wy = value; break;
            case 0xFF4B: _wx = value; break;
            case 0xFF4F: _vramBank = value & _vramBankMask; break;
            case 0xFF68: if (_colorPalettes) _bcps = value & 0xBF; break;
            case 0xFF69: if (_colorPalettes) WritePaletteData(_bgPaletteRam, ref _bcps, value); break;
            case 0xFF6A: if (_colorPalettes) _ocps = value & 0xBF; break;
            case 0xFF6B: if (_colorPalettes) WritePaletteData(_objPaletteRam, ref _ocps, value); break;
        }
    }

    private static void WritePaletteData(byte[] ram, ref int spec, byte value)
    {
        ram[spec & 0x3F] = value;
        if ((spec & 0x80) != 0)
            spec = 0x80 | ((spec + 1) & 0x3F);
    }

    private void WriteLcdc(byte value)
    {
        bool wasOn = LcdEnabled;
        _lcdc = value;
        bool isOn = LcdEnabled;

        if (wasOn && !isOn)
        {
            _ly = 0;
            _dot = 0;
            Mode = PpuMode.HBlank;
            _statLine = false;
            ClearFrame();
            FrameFinished?.Invoke(false);
        }
        else if (!wasOn && isOn)
        {
            _ly = 0;
            _dot = 0;
            _windowLine = 0;
            _windowYTriggered = false;
            StartLine();
        }
    }

    private void ClearFrame()
    {
        uint white = _colorPalettes ? Rgb(0xFF, 0xFF, 0xFF) : DmgPalette[0];
        Array.Fill(_front, white);
        Array.Fill(_back, white);
        Array.Clear(_shadeFront);
        Array.Clear(_shadeBack);
    }

    // ------------------------------------------------------------------ rendering

    private void RenderLine()
    {
        int rowStart = _ly * Width;
        // With CGB priority rules LCDC bit 0 is a master-priority switch, not a BG enable.
        bool bgEnabled = _cgbPriority || (_lcdc & 0x01) != 0;

        if (bgEnabled)
        {
            RenderBackground(rowStart);
            RenderWindow(rowStart);
        }
        else
        {
            Array.Clear(_bgColorIndex);
            Array.Clear(_bgPriority);
            Array.Fill(_back, DmgPalette[0], rowStart, Width);
            Array.Clear(_shadeBack, rowStart, Width);
        }

        if ((_lcdc & 0x02) != 0)
            RenderSprites(rowStart);
    }

    private void RenderBackground(int rowStart)
    {
        int mapBase = (_lcdc & 0x08) != 0 ? 0x1C00 : 0x1800;
        int y = (_ly + _scy) & 0xFF;
        int mapRow = mapBase + (y >> 3) * 32;

        for (int x = 0; x < Width; x++)
        {
            int sx = (x + _scx) & 0xFF;
            DrawBgPixel(rowStart, x, mapRow + (sx >> 3), sx & 7, y & 7);
        }
    }

    private void RenderWindow(int rowStart)
    {
        if ((_lcdc & 0x20) == 0 || !_windowYTriggered || _wx > 166)
            return;

        int start = _wx - 7;
        int mapBase = (_lcdc & 0x40) != 0 ? 0x1C00 : 0x1800;
        int mapRow = mapBase + (_windowLine >> 3) * 32;
        int firstX = Math.Max(0, start);
        if (firstX >= Width) return;

        for (int x = firstX; x < Width; x++)
        {
            int wx = x - start;
            DrawBgPixel(rowStart, x, mapRow + (wx >> 3), wx & 7, _windowLine & 7);
        }

        _windowLine++;
    }

    private void DrawBgPixel(int rowStart, int x, int mapAddress, int px, int py)
    {
        int tile = Vram[mapAddress];
        int attributes = _tileAttributes ? Vram[0x2000 + mapAddress] : 0;

        if ((attributes & 0x40) != 0) py = 7 - py;
        if ((attributes & 0x20) != 0) px = 7 - px;

        int tileAddress = (_lcdc & 0x10) != 0 ? tile * 16 : 0x1000 + (sbyte)tile * 16;
        tileAddress += py * 2;
        if ((attributes & 0x08) != 0) tileAddress += 0x2000;

        int bit = 7 - px;
        int color = ((Vram[tileAddress] >> bit) & 1) | (((Vram[tileAddress + 1] >> bit) & 1) << 1);

        _bgColorIndex[x] = (byte)color;
        _bgPriority[x] = (attributes & 0x80) != 0;
        if (_colorPalettes)
        {
            _back[rowStart + x] = CgbColor(_bgPaletteRam, attributes & 0x07, color);
        }
        else
        {
            int shade = (_bgp >> (color * 2)) & 0x03;
            _shadeBack[rowStart + x] = (byte)shade;
            _back[rowStart + x] = DmgPalette[shade];
        }
    }

    private void RenderSprites(int rowStart)
    {
        int height = (_lcdc & 0x04) != 0 ? 16 : 8;

        // OAM scan: the first 10 sprites (in OAM order) that overlap this line.
        int count = 0;
        for (int i = 0; i < 40 && count < 10; i++)
        {
            int top = Oam[i * 4] - 16;
            if (_ly >= top && _ly < top + height)
                _lineSprites[count++] = i;
        }

        // DMG: lower X wins, ties broken by OAM index. CGB: OAM index only.
        if (!_cgbPriority)
        {
            for (int i = 1; i < count; i++)
            {
                int current = _lineSprites[i];
                int j = i - 1;
                while (j >= 0 && Oam[_lineSprites[j] * 4 + 1] > Oam[current * 4 + 1])
                {
                    _lineSprites[j + 1] = _lineSprites[j];
                    j--;
                }
                _lineSprites[j + 1] = current;
            }
        }

        Array.Clear(_spritePixelTaken);
        bool bgMasterPriority = (_lcdc & 0x01) != 0;

        for (int s = 0; s < count; s++)
        {
            int baseAddress = _lineSprites[s] * 4;
            int top = Oam[baseAddress] - 16;
            int left = Oam[baseAddress + 1] - 8;
            int tile = Oam[baseAddress + 2];
            int attributes = Oam[baseAddress + 3];

            int row = _ly - top;
            if ((attributes & 0x40) != 0) row = height - 1 - row;
            if (height == 16) tile &= 0xFE;

            int tileAddress = tile * 16 + row * 2;
            if (_tileAttributes && (attributes & 0x08) != 0) tileAddress += 0x2000;
            int lo = Vram[tileAddress];
            int hi = Vram[tileAddress + 1];

            for (int px = 0; px < 8; px++)
            {
                int x = left + px;
                if ((uint)x >= Width || _spritePixelTaken[x]) continue;

                int bit = (attributes & 0x20) != 0 ? px : 7 - px;
                int color = ((lo >> bit) & 1) | (((hi >> bit) & 1) << 1);
                if (color == 0) continue;

                // A higher-priority sprite pixel hides lower ones even if the BG then covers it.
                _spritePixelTaken[x] = true;

                bool bgWins = _cgbPriority
                    ? bgMasterPriority && _bgColorIndex[x] != 0 && ((attributes & 0x80) != 0 || _bgPriority[x])
                    : (attributes & 0x80) != 0 && _bgColorIndex[x] != 0;
                if (bgWins) continue;

                if (_colorPalettes)
                {
                    _back[rowStart + x] = CgbColor(_objPaletteRam, attributes & 0x07, color);
                }
                else
                {
                    int shade = (((attributes & 0x10) != 0 ? _obp1 : _obp0) >> (color * 2)) & 0x03;
                    _shadeBack[rowStart + x] = (byte)shade;
                    _back[rowStart + x] = DmgPalette[shade];
                }
            }
        }
    }

    private static uint CgbColor(byte[] paletteRam, int palette, int color)
    {
        int index = (palette * 4 + color) * 2;
        return ColorConversion.Rgb555ToRgba(paletteRam[index] | (paletteRam[index + 1] << 8));
    }

    public static uint Rgb(int r, int g, int b) => ColorConversion.Rgb(r, g, b);
}
