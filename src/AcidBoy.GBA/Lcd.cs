using AcidBoy.Core;
using AcidBoy.GBA.Video;

namespace AcidBoy.GBA;

/// <summary>
/// The LCD's timing (DISPCNT 0x000, green swap 0x002, DISPSTAT 0x004, VCOUNT 0x006); the drawing is the
/// <see cref="Video.Ppu"/>'s. GBATEK "LCD Dimensions and Timings" and "LCD I/O Display Control/Status".
/// <para>
/// A line is 1232 cycles: the H-Blank flag is 0 for the first 1006 (960 drawing cycles plus a delay), then 1 until
/// the line ends. 228 lines a frame; VBlank is lines 160-226 (the flag is clear on 227). Each visible line is drawn
/// at its HBlank start.
/// </para>
/// </summary>
public sealed class Lcd
{
    public const uint DispCntOffset = 0x000, GreenSwapOffset = 0x002, DispStatOffset = 0x004, VCountOffset = 0x006;

    public const int Width = 240, Height = 160;
    public const int CyclesPerLine = 1232, HBlankStart = 1006, Lines = 228;
    public const int VBlankFirstLine = 160, VBlankLastLine = 226;

    private const ushort VBlankFlag = 1, HBlankFlag = 2, VCountFlag = 4;
    private const ushort VBlankIrq = 0x08, HBlankIrq = 0x10, VCountIrq = 0x20;
    private const ushort DispStatWritable = 0xFF38;
    private const ushort CgbMode = 0x0008;

    private readonly Scheduler _scheduler;
    private readonly InterruptController _interrupts;
    private readonly Dma _dma;

    private ushort _dispCnt;
    private ushort _dispStat;

    public Lcd(Scheduler scheduler, IoRegisters io, InterruptController interrupts, Dma dma, byte[] palette, byte[] vram, byte[] oam)
    {
        _scheduler = scheduler;
        _interrupts = interrupts;
        _dma = dma;
        Ppu = new Ppu(io, palette, vram, oam);
        Array.Fill(FrameBuffer, 0xFF00_0000);

        io.Register(DispCntOffset, () => _dispCnt, (v, m) =>
            _dispCnt = (ushort)((IoRegisters.Merge(_dispCnt, v, m) & ~CgbMode) | (_dispCnt & CgbMode)));
        io.Register(GreenSwapOffset, () => GreenSwap, (v, m) => GreenSwap = IoRegisters.Merge(GreenSwap, v, m));
        io.Register(DispStatOffset, () => _dispStat, (v, m) =>
        {
            _dispStat = (ushort)((IoRegisters.Merge(_dispStat, v, m) & DispStatWritable) | (_dispStat & ~DispStatWritable));
            UpdateVCountFlag();
        });
        io.Register(VCountOffset, () => (ushort)VCount, null);

        scheduler.Register(EventId.LcdHBlank, OnHBlank);
        scheduler.Register(EventId.LcdLineEnd, OnLineEnd);
        long lineStart = scheduler.Now;
        scheduler.Schedule(EventId.LcdHBlank, lineStart + HBlankStart);
        scheduler.Schedule(EventId.LcdLineEnd, lineStart + CyclesPerLine);
    }

    /// <summary>The renderer: video registers 0x008-0x054, backgrounds, sprites and the compositor.</summary>
    public Ppu Ppu { get; }

    /// <summary>The 240x160 frame, RGBA as 0xAABBGGRR.</summary>
    public uint[] FrameBuffer { get; } = new uint[Width * Height];

    /// <summary>Set when VBlank starts (line 160); the console clears it.</summary>
    public bool FrameCompleted { get; set; }

    /// <summary>The current line, 0-227.</summary>
    public int VCount { get; private set; }

    public ushort DispCnt => _dispCnt;
    public ushort DispStat => _dispStat;

    /// <summary>The undocumented green swap register, stored only.</summary>
    public ushort GreenSwap { get; private set; }

    private void OnHBlank(long late)
    {
        // The line end is scheduled independently, so nothing to reschedule here.
        _dispStat |= HBlankFlag;
        int line = VCount;
        if (line < Height) RenderLine(line);
        // GBATEK's DISPSTAT entry: the H-Blank conditions happen on every line, the hidden ones included; only the
        // HBlank DMA is limited to the visible lines.
        if ((_dispStat & HBlankIrq) != 0) _interrupts.Request(GbaInterrupt.HBlank);
        if (line < Height) _dma.OnHBlank();
    }

    private void OnLineEnd(long late)
    {
        long lineStart = _scheduler.Now - late;
        _scheduler.Schedule(EventId.LcdLineEnd, lineStart + CyclesPerLine);
        _scheduler.Schedule(EventId.LcdHBlank, lineStart + HBlankStart);

        int line = VCount + 1;
        if (line == Lines) line = 0;
        VCount = line;
        _dispStat &= unchecked((ushort)~HBlankFlag);

        bool vblankStart = line == VBlankFirstLine;
        if (vblankStart) _dispStat |= VBlankFlag;
        else if (line == VBlankLastLine + 1) _dispStat &= unchecked((ushort)~VBlankFlag);

        if (UpdateVCountFlag() && (_dispStat & VCountIrq) != 0) _interrupts.Request(GbaInterrupt.VCount);

        if (vblankStart)
        {
            FrameCompleted = true;
            Ppu.OnVBlank();
            if ((_dispStat & VBlankIrq) != 0) _interrupts.Request(GbaInterrupt.VBlank);
            _dma.OnVBlank();
        }

        // DMA3 video capture starts at lines 2-161 and stops at 162 (GBATEK "GBA DMA Transfers").
        if ((uint)(line - Dma.CaptureFirstLine) <= Dma.CaptureStopLine - Dma.CaptureFirstLine) _dma.OnVideoLine(line);
    }

    /// <summary>The LCD registers, the line and the picture drawn so far; the video registers save their own chunk.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("LCD ", 1);
        writer.Write(_dispCnt);
        writer.Write(_dispStat);
        writer.Write(GreenSwap);
        writer.Write(VCount);
        writer.Write(FrameBuffer);
        writer.EndChunk();
        Ppu.Registers.SaveState(writer);
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("LCD ", 1);
        _dispCnt = reader.ReadUInt16();
        _dispStat = reader.ReadUInt16();
        GreenSwap = reader.ReadUInt16();
        int line = reader.ReadInt32();
        VCount = (uint)line < Lines ? line : throw new StateException("The state is damaged or incomplete.");
        reader.ReadInto<uint>(FrameBuffer);
        reader.EndChunk();
        FrameCompleted = false;
        Ppu.Registers.LoadState(reader);
    }

    /// <summary>Compares VCOUNT with the LYC setting (DISPSTAT bits 8-15); true on a match.</summary>
    private bool UpdateVCountFlag()
    {
        bool match = VCount == _dispStat >> 8;
        if (match) _dispStat |= VCountFlag;
        else _dispStat &= unchecked((ushort)~VCountFlag);
        return match;
    }

    private void RenderLine(int line) => Ppu.RenderLine(line, _dispCnt, FrameBuffer.AsSpan(line * Width, Width));

    /// <summary><see cref="Color"/> of every BGR555 value (bit 15 clear), built once: index it with <c>color &amp; 0x7FFF</c>.</summary>
    internal static readonly uint[] ColorTable = BuildColorTable();

    private static uint[] BuildColorTable()
    {
        var table = new uint[0x8000];
        for (int i = 0; i < table.Length; i++) table[i] = Color((ushort)i);
        return table;
    }

    /// <summary>BGR555 to 0xAABBGGRR, expanding each 5-bit channel to 8 bits.</summary>
    public static uint Color(ushort bgr555)
    {
        uint r = (uint)bgr555 & 31, g = ((uint)bgr555 >> 5) & 31, b = ((uint)bgr555 >> 10) & 31;
        r = (r << 3) | (r >> 2);
        g = (g << 3) | (g >> 2);
        b = (b << 3) | (b >> 2);
        return 0xFF00_0000 | (b << 16) | (g << 8) | r;
    }
}
