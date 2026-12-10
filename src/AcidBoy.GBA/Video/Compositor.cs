using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AcidBoy.GBA.Video;

/// <summary>
/// Picks each pixel's layer and applies windows and color effects. GBATEK "LCD I/O Window Feature" and "LCD I/O
/// Color Special Effects".
/// <para>
/// Per pixel the top two visible layers are found: the lowest priority value wins, a lower BG number breaks ties
/// between backgrounds, and a sprite beats backgrounds of its own priority. The backdrop (palette entry 0) is below
/// everything. Windows decide which layers and whether the color effect show at each pixel; the effect then alpha
/// blends the top layer with the one right below it, or brightens or darkens it.
/// </para>
/// <para>
/// A line whose color effect changes no pixel only needs each pixel's top layer: it is painted back to front, one
/// layer pass at a time, then converted through <see cref="Lcd.ColorTable"/>. Semi-transparent sprite pixels, which
/// blend whatever BLDCNT says, are then worked out again one by one.
/// </para>
/// </summary>
public sealed class Compositor
{
    private const ushort ObjEnable = 0x1000, Win0Enable = 0x2000, Win1Enable = 0x4000, ObjWindowEnable = 0x8000;
    private const ushort AnyWindow = Win0Enable | Win1Enable | ObjWindowEnable;

    /// <summary>Layer numbers, which are also the bits of the window controls and of BLDCNT's targets.</summary>
    private const int Obj = 4, Backdrop = 5;

    private const int EffectBit = 0x20, AllLayers = 0x3F;
    private const int EffectNone = 0, EffectAlpha = 1, EffectBrighten = 2, EffectDarken = 3;

    private readonly VideoRegisters _regs;
    private readonly byte[] _palette;

    /// <summary>Per-line window control (WININ/WINOUT bits 0-5) for each pixel; filled only when a window is on.</summary>
    private readonly byte[] _window = new byte[Lcd.Width];

    /// <summary>The fast path's line of BGR555 colors, painted back to front.</summary>
    private readonly ushort[] _line = new ushort[Lcd.Width];

    /// <summary>This line's enabled backgrounds, front to back, and their priorities.</summary>
    private readonly int[] _order = new int[4], _orderPriority = new int[4];

    public Compositor(VideoRegisters regs, byte[] palette)
    {
        _regs = regs;
        _palette = palette;
    }

    /// <summary>
    /// The layers (bits 0-4: BG0-3, OBJ) that some window region of <paramref name="line"/> may show: all of them
    /// when no window is on. Conservative (the outside counts even if the windows cover the whole line); the
    /// <see cref="Ppu"/> skips rendering the backgrounds it leaves out.
    /// </summary>
    internal int VisibleLayers(int line, ushort dispCnt)
    {
        if ((dispCnt & AnyWindow) == 0) return 0x1F;
        int layers = _regs.WinOut; // outside
        if ((dispCnt & ObjWindowEnable) != 0) layers |= _regs.WinOut >> 8;
        if ((dispCnt & Win0Enable) != 0 && InsideVertically(_regs.Win0V, line)) layers |= _regs.WinIn;
        if ((dispCnt & Win1Enable) != 0 && InsideVertically(_regs.Win1V, line)) layers |= _regs.WinIn >> 8;
        return layers & 0x1F;
    }

    /// <summary>
    /// Writes one line of RGBA into <paramref name="row"/>. <paramref name="bgEnabled"/> has bit n set for each
    /// background drawn this line (the mode's backgrounds that DISPCNT enables), whose pixels are in
    /// <paramref name="bgs"/>[n]; <paramref name="objEnabled"/> says whether <paramref name="obj"/> holds sprites.
    /// </summary>
    public void Compose(int line, ushort dispCnt, int bgEnabled, BgLine[] bgs, bool objEnabled, ObjLine obj, Span<uint> row)
    {
        // Backgrounds front to back: priority, then BG number (insertion sort of at most four).
        int count = 0;
        for (int bg = 0; bg < 4; bg++)
        {
            if ((bgEnabled & (1 << bg)) == 0) continue;
            int priority = _regs.BgCnt[bg] & 3;
            int at = count++;
            while (at > 0 && _orderPriority[at - 1] > priority)
            {
                _order[at] = _order[at - 1];
                _orderPriority[at] = _orderPriority[at - 1];
                at--;
            }
            _order[at] = bg;
            _orderPriority[at] = priority;
        }

        bool showObj = objEnabled && (dispCnt & ObjEnable) != 0;
        bool windows = (dispCnt & AnyWindow) != 0;
        if (windows) FillWindows(line, dispCnt, objEnabled, obj);

        ushort backdrop = (ushort)(BackgroundRenderer.ReadHalf(_palette, 0) & 0x7FFF);
        int bldCnt = _regs.BldCnt;
        int effect = (bldCnt >> 6) & 3;
        int firstTargets = bldCnt & AllLayers, secondTargets = (bldCnt >> 8) & AllLayers;
        int eva = Math.Min(_regs.BldAlpha & 0x1F, 16), evb = Math.Min((_regs.BldAlpha >> 8) & 0x1F, 16);
        int evy = Math.Min(_regs.BldY & 0x1F, 16);

        var state = new LineState(count, windows, showObj, backdrop, effect, firstTargets, secondTargets, eva, evb, evy);
        ref uint colors = ref MemoryMarshal.GetArrayDataReference(Lcd.ColorTable);

        // Only the top layer matters when the effect changes no pixel (none, no first targets, alpha blending with
        // no second targets, or a brightness change of 0), except where a semi-transparent sprite is on top: those
        // blend whatever BLDCNT and the windows say, so their pixels are worked out again in full.
        bool noEffect = firstTargets == 0 || effect switch
        {
            EffectNone => true,
            EffectAlpha => secondTargets == 0,
            _ => evy == 0,
        };
        if (noEffect)
        {
            ComposeTop(count, bgs, windows, showObj, obj, backdrop, row);
            if (!showObj || !obj.Flags.AsSpan().ContainsAnyExcept((byte)0)) return;
            ushort[] semiColor = obj.Color;
            byte[] semiFlags = obj.Flags;
            for (int x = 0; x < row.Length && x < semiColor.Length && x < semiFlags.Length; x++)
            {
                if ((semiFlags[x] & ObjLine.SemiTransparent) != 0 && (semiColor[x] & BgLine.Transparent) == 0)
                    row[x] = Unsafe.Add(ref colors, PixelColor(x, in state, bgs, obj) & 0x7FFF);
            }
            return;
        }

        // Every pixel may change: the same work as PixelColor, inline with the line's state in locals.
        int[] order = _order, orderPriority = _orderPriority;
        ushort[] objColor = obj.Color;
        byte[] objPriority = obj.Priority, objFlags = obj.Flags;

        for (int x = 0; x < row.Length; x++)
        {
            int control = windows ? _window[x] : AllLayers;

            ushort top = backdrop, below = backdrop;
            int topLayer = Backdrop, belowLayer = Backdrop, found = 0;

            bool objHere = showObj && (control & (1 << Obj)) != 0 && (objColor[x] & BgLine.Transparent) == 0;
            int objPri = objHere ? objPriority[x] : 0;

            for (int i = 0; i < count && found < 2; i++)
            {
                int bg = order[i];
                if ((control & (1 << bg)) == 0) continue;
                ushort c = bgs[bg].Color[x];
                if ((c & BgLine.Transparent) != 0) continue;
                if (objHere && objPri <= orderPriority[i])
                {
                    objHere = false;
                    if (found++ == 0) { top = objColor[x]; topLayer = Obj; }
                    else { below = objColor[x]; belowLayer = Obj; break; }
                }
                if (found++ == 0) { top = c; topLayer = bg; }
                else { below = c; belowLayer = bg; }
            }
            if (objHere && found < 2)
            {
                if (found == 0) { below = top; belowLayer = topLayer; top = objColor[x]; topLayer = Obj; }
                else { below = objColor[x]; belowLayer = Obj; }
            }

            ushort color = top;
            bool secondBelow = (secondTargets & (1 << belowLayer)) != 0 && topLayer != Backdrop;
            // A semi-transparent sprite is a first target whatever BLDCNT and the window say (as mGBA does), and
            // then gets no brightness effect.
            if (topLayer == Obj && (objFlags[x] & ObjLine.SemiTransparent) != 0 && secondBelow)
            {
                color = Blend(top, below, eva, evb);
            }
            else if (effect != EffectNone && (control & EffectBit) != 0 && (firstTargets & (1 << topLayer)) != 0)
            {
                color = effect switch
                {
                    EffectAlpha => secondBelow ? Blend(top, below, eva, evb) : top,
                    EffectBrighten => Brighten(top, evy),
                    _ => Darken(top, evy),
                };
            }
            row[x] = Unsafe.Add(ref colors, color & 0x7FFF);
        }
    }

    /// <summary>What <see cref="PixelColor"/> needs of the line.</summary>
    private readonly record struct LineState(int Count, bool Windows, bool ShowObj, ushort Backdrop, int Effect,
        int FirstTargets, int SecondTargets, int Eva, int Evb, int Evy);

    /// <summary>
    /// Pixel <paramref name="x"/>'s BGR555 color: its top two visible layers, front to back, then the window's and
    /// BLDCNT's effect. The full-effect loop in <see cref="Compose"/> does the same inline; keep them in step.
    /// </summary>
    private ushort PixelColor(int x, in LineState s, BgLine[] bgs, ObjLine obj)
    {
        int control = s.Windows ? _window[x] : AllLayers;

        ushort top = s.Backdrop, below = s.Backdrop;
        int topLayer = Backdrop, belowLayer = Backdrop, found = 0;

        ushort objColor = obj.Color[x];
        bool objHere = s.ShowObj && (control & (1 << Obj)) != 0 && (objColor & BgLine.Transparent) == 0;
        int objPri = objHere ? obj.Priority[x] : 0;

        int[] order = _order, orderPriority = _orderPriority;
        for (int i = 0; i < s.Count && found < 2; i++)
        {
            int bg = order[i];
            if ((control & (1 << bg)) == 0) continue;
            ushort c = bgs[bg].Color[x];
            if ((c & BgLine.Transparent) != 0) continue;
            if (objHere && objPri <= orderPriority[i])
            {
                objHere = false;
                if (found++ == 0) { top = objColor; topLayer = Obj; }
                else { below = objColor; belowLayer = Obj; break; }
            }
            if (found++ == 0) { top = c; topLayer = bg; }
            else { below = c; belowLayer = bg; }
        }
        if (objHere && found < 2)
        {
            if (found == 0) { below = top; belowLayer = topLayer; top = objColor; topLayer = Obj; }
            else { below = objColor; belowLayer = Obj; }
        }

        bool secondBelow = (s.SecondTargets & (1 << belowLayer)) != 0 && topLayer != Backdrop;
        // A semi-transparent sprite is a first target whatever BLDCNT and the window say (as mGBA does), and then
        // gets no brightness effect.
        if (topLayer == Obj && (obj.Flags[x] & ObjLine.SemiTransparent) != 0 && secondBelow)
            return Blend(top, below, s.Eva, s.Evb);
        if (s.Effect != EffectNone && (control & EffectBit) != 0 && (s.FirstTargets & (1 << topLayer)) != 0)
        {
            return s.Effect switch
            {
                EffectAlpha => secondBelow ? Blend(top, below, s.Eva, s.Evb) : top,
                EffectBrighten => Brighten(top, s.Evy),
                _ => Darken(top, s.Evy),
            };
        }
        return top;
    }

    /// <summary>
    /// The top layer of each pixel, painted back to front: per priority from 3 to 0, that priority's backgrounds
    /// (higher BG numbers first, so lower ones win ties), then the sprite pixels of that priority (a sprite beats
    /// backgrounds of its own priority). With <paramref name="windows"/>, a layer paints only the pixels whose
    /// <see cref="_window"/> control shows it.
    /// </summary>
    private void ComposeTop(int count, BgLine[] bgs, bool windows, bool showObj, ObjLine obj, ushort backdrop, Span<uint> row)
    {
        ushort[] line = _line;
        Array.Fill(line, backdrop);

        // The priorities some sprite pixel has: the other sprite passes are skipped.
        int objPriorities = 0;
        if (showObj)
        {
            byte[] objPriority = obj.Priority;
            for (int x = 0; x < objPriority.Length; x++) objPriorities |= 1 << objPriority[x]; // 4 = no sprite
            objPriorities &= 0xF;
        }

        ref ulong dst = ref Unsafe.As<ushort, ulong>(ref MemoryMarshal.GetArrayDataReference(line));
        ref uint window = ref Unsafe.As<byte, uint>(ref MemoryMarshal.GetArrayDataReference(_window));
        int next = count - 1; // _order index of the backmost background not painted yet
        for (int priority = 3; priority >= 0; priority--)
        {
            for (; next >= 0 && _orderPriority[next] == priority; next--)
            {
                // Four pixels at a time: a lane whose bit 15 is set (transparent) keeps what is below.
                int bg = _order[next];
                ref ulong src = ref Unsafe.As<ushort, ulong>(ref MemoryMarshal.GetArrayDataReference(bgs[bg].Color));
                if (!windows)
                {
                    for (int i = 0; i < Lcd.Width / 4; i++)
                    {
                        ulong c = Unsafe.Add(ref src, i);
                        ulong keep = ((c >> 15) & 0x0001_0001_0001_0001UL) * 0xFFFF;
                        ref ulong d = ref Unsafe.Add(ref dst, i);
                        d = (d & keep) | (c & ~keep);
                    }
                    continue;
                }
                for (int i = 0; i < Lcd.Width / 4; i++)
                {
                    // The window bytes of the four pixels: bit bg of each, spread to a 16-bit lane.
                    ulong shown = (Unsafe.Add(ref window, i) >> bg) & 0x0101_0101u;
                    shown = (shown | (shown << 16)) & 0x0000_FFFF_0000_FFFFUL;
                    shown = (shown | (shown << 8)) & 0x00FF_00FF_00FF_00FFUL;
                    ulong c = Unsafe.Add(ref src, i);
                    ulong keep = ((((c >> 15) & 0x0001_0001_0001_0001UL) | (shown ^ 0x0001_0001_0001_0001UL))) * 0xFFFF;
                    ref ulong d = ref Unsafe.Add(ref dst, i);
                    d = (d & keep) | (c & ~keep);
                }
            }
            if ((objPriorities & (1 << priority)) == 0) continue;
            ushort[] objColor = obj.Color;
            byte[] objPriority = obj.Priority, control = _window;
            int objShown = windows ? 1 << Obj : 0; // without windows every _window byte passes the test below
            for (int x = 0; x < line.Length && x < objColor.Length && x < objPriority.Length && x < control.Length; x++)
            {
                ushort c = objColor[x];
                if (objPriority[x] == priority && (c & BgLine.Transparent) == 0 && (control[x] & objShown) == objShown)
                    line[x] = c;
            }
        }

        ref uint colors = ref MemoryMarshal.GetArrayDataReference(Lcd.ColorTable);
        for (int x = 0; x < row.Length && x < line.Length; x++)
            row[x] = Unsafe.Add(ref colors, line[x] & 0x7FFF);
    }

    /// <summary>
    /// Fills <see cref="_window"/>: outside, then the OBJ window, WIN1 and WIN0 painted over it in rising
    /// precedence. Each window's range is worked out once for the line.
    /// </summary>
    private void FillWindows(int line, ushort dispCnt, bool objEnabled, ObjLine obj)
    {
        Array.Fill(_window, (byte)(_regs.WinOut & AllLayers));
        if ((dispCnt & ObjWindowEnable) != 0 && objEnabled)
        {
            byte inside = (byte)((_regs.WinOut >> 8) & AllLayers);
            bool[] mask = obj.Window;
            for (int x = 0; x < Lcd.Width; x++)
                if (mask[x]) _window[x] = inside;
        }
        if ((dispCnt & Win1Enable) != 0 && InsideVertically(_regs.Win1V, line))
            PaintHorizontal(_regs.Win1H, (byte)((_regs.WinIn >> 8) & AllLayers));
        if ((dispCnt & Win0Enable) != 0 && InsideVertically(_regs.Win0V, line))
            PaintHorizontal(_regs.Win0H, (byte)(_regs.WinIn & AllLayers));
    }

    /// <summary>
    /// WINxH: left is the high byte, right (exclusive) the low byte. Left above right wraps around the line; both ends
    /// stop at 240.
    /// </summary>
    private void PaintHorizontal(ushort winH, byte control)
    {
        int left = winH >> 8, right = winH & 0xFF;
        bool wraps = left > right;
        left = Math.Min(left, Lcd.Width);
        right = Math.Min(right, Lcd.Width);
        var window = _window.AsSpan();
        if (!wraps)
        {
            window[left..right].Fill(control);
        }
        else
        {
            window[..right].Fill(control);
            window[left..].Fill(control);
        }
    }

    /// <summary>WINxV: top is the high byte, bottom (exclusive) the low byte, with the same wraparound and a 160 limit.</summary>
    private static bool InsideVertically(ushort winV, int line)
    {
        int top = winV >> 8, bottom = winV & 0xFF;
        bool wraps = top > bottom;
        top = Math.Min(top, Lcd.Height);
        bottom = Math.Min(bottom, Lcd.Height);
        return wraps ? line >= top || line < bottom : line >= top && line < bottom;
    }

    /// <summary>Alpha blending per 5-bit channel: (first * EVA + second * EVB) / 16, at most 31.</summary>
    private static ushort Blend(ushort first, ushort second, int eva, int evb)
    {
        int r = Math.Min(((first & 31) * eva + (second & 31) * evb) >> 4, 31);
        int g = Math.Min((((first >> 5) & 31) * eva + ((second >> 5) & 31) * evb) >> 4, 31);
        int b = Math.Min((((first >> 10) & 31) * eva + ((second >> 10) & 31) * evb) >> 4, 31);
        return (ushort)(r | (g << 5) | (b << 10));
    }

    /// <summary>Brightness increase: each channel moves toward 31 by EVY/16 of the distance.</summary>
    private static ushort Brighten(ushort color, int evy)
    {
        int r = color & 31, g = (color >> 5) & 31, b = (color >> 10) & 31;
        r += ((31 - r) * evy) >> 4;
        g += ((31 - g) * evy) >> 4;
        b += ((31 - b) * evy) >> 4;
        return (ushort)(r | (g << 5) | (b << 10));
    }

    /// <summary>Brightness decrease: each channel moves toward 0 by EVY/16 of itself.</summary>
    private static ushort Darken(ushort color, int evy)
    {
        int r = color & 31, g = (color >> 5) & 31, b = (color >> 10) & 31;
        r -= (r * evy) >> 4;
        g -= (g * evy) >> 4;
        b -= (b * evy) >> 4;
        return (ushort)(r | (g << 5) | (b << 10));
    }
}
