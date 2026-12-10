using AcidBoy.Core;

namespace AcidBoy.GBA.Video;

/// <summary>
/// The BG, window, mosaic and blend registers (0x008-0x054), parsed for the renderers. GBATEK "LCD I/O BG Control",
/// "LCD I/O BG Scrolling", "LCD I/O BG Rotation/Scaling", "LCD I/O Window Feature", "LCD I/O Mosaic Function" and
/// "LCD I/O Color Special Effects". CONTRACT (phase 4, T0).
/// <para>
/// BGxCNT, WININ, WINOUT, BLDCNT and BLDALPHA read back; the others are write-only and read 0 here (open bus on
/// hardware). The affine reference points have internal copies: a write to BGxX/BGxY reloads them at once,
/// <see cref="LatchReferences"/> reloads them at VBlank, and <see cref="StepReferences"/> adds PB and PD after each
/// drawn line.
/// </para>
/// </summary>
public sealed class VideoRegisters
{
    public const uint BgCntOffset = 0x008, BgHofsOffset = 0x010, AffineOffset = 0x020;
    public const uint Win0HOffset = 0x040, Win1HOffset = 0x042, Win0VOffset = 0x044, Win1VOffset = 0x046;
    public const uint WinInOffset = 0x048, WinOutOffset = 0x04A, MosaicOffset = 0x04C;
    public const uint BldCntOffset = 0x050, BldAlphaOffset = 0x052, BldYOffset = 0x054;

    /// <summary>BG0CNT-BG3CNT (bit 13 is unused on BG0 and BG1).</summary>
    public readonly ushort[] BgCnt = new ushort[4];

    /// <summary>BGxHOFS and BGxVOFS, 9 bits each.</summary>
    public readonly ushort[] BgHofs = new ushort[4], BgVofs = new ushort[4];

    /// <summary>
    /// BG2 (index 0) and BG3 (index 1) PA-PD: signed 8.8 fixed point. PA and PD start at 1.0, the identity
    /// transform the BIOS leaves after boot, so the bitmap modes show the bitmap unscaled until a game writes them.
    /// </summary>
    public readonly short[] Pa = [0x100, 0x100], Pb = new short[2], Pc = new short[2], Pd = [0x100, 0x100];

    /// <summary>BG2/BG3 X and Y as written: signed 20.8 fixed point (28 bits, sign extended).</summary>
    public readonly int[] RefX = new int[2], RefY = new int[2];

    /// <summary>The internal reference points the affine renderer samples for the current line.</summary>
    public readonly int[] InternalX = new int[2], InternalY = new int[2];

    public ushort Win0H, Win1H, Win0V, Win1V, WinIn, WinOut, Mosaic, BldCnt, BldAlpha, BldY;

    public VideoRegisters(IoRegisters io)
    {
        for (int i = 0; i < 4; i++)
        {
            int bg = i;
            io.Register(BgCntOffset + (uint)(2 * i), () => BgCnt[bg],
                (v, m) => BgCnt[bg] = (ushort)(IoRegisters.Merge(BgCnt[bg], v, m) & (bg < 2 ? 0xDFFF : 0xFFFF)));
            io.Register(BgHofsOffset + (uint)(4 * i), null, (v, m) => BgHofs[bg] = (ushort)(IoRegisters.Merge(BgHofs[bg], v, m) & 0x1FF));
            io.Register(BgHofsOffset + (uint)(4 * i) + 2, null, (v, m) => BgVofs[bg] = (ushort)(IoRegisters.Merge(BgVofs[bg], v, m) & 0x1FF));
        }

        for (int i = 0; i < 2; i++)
        {
            int a = i;
            uint at = AffineOffset + (uint)(16 * i);
            io.Register(at, null, (v, m) => Pa[a] = (short)IoRegisters.Merge((ushort)Pa[a], v, m));
            io.Register(at + 2, null, (v, m) => Pb[a] = (short)IoRegisters.Merge((ushort)Pb[a], v, m));
            io.Register(at + 4, null, (v, m) => Pc[a] = (short)IoRegisters.Merge((ushort)Pc[a], v, m));
            io.Register(at + 6, null, (v, m) => Pd[a] = (short)IoRegisters.Merge((ushort)Pd[a], v, m));
            io.Register(at + 8, null, (v, m) => InternalX[a] = RefX[a] = MergeReference(RefX[a], v, m, high: false));
            io.Register(at + 10, null, (v, m) => InternalX[a] = RefX[a] = MergeReference(RefX[a], v, m, high: true));
            io.Register(at + 12, null, (v, m) => InternalY[a] = RefY[a] = MergeReference(RefY[a], v, m, high: false));
            io.Register(at + 14, null, (v, m) => InternalY[a] = RefY[a] = MergeReference(RefY[a], v, m, high: true));
        }

        io.Register(Win0HOffset, null, (v, m) => Win0H = IoRegisters.Merge(Win0H, v, m));
        io.Register(Win1HOffset, null, (v, m) => Win1H = IoRegisters.Merge(Win1H, v, m));
        io.Register(Win0VOffset, null, (v, m) => Win0V = IoRegisters.Merge(Win0V, v, m));
        io.Register(Win1VOffset, null, (v, m) => Win1V = IoRegisters.Merge(Win1V, v, m));
        io.Register(WinInOffset, () => WinIn, (v, m) => WinIn = (ushort)(IoRegisters.Merge(WinIn, v, m) & 0x3F3F));
        io.Register(WinOutOffset, () => WinOut, (v, m) => WinOut = (ushort)(IoRegisters.Merge(WinOut, v, m) & 0x3F3F));
        io.Register(MosaicOffset, null, (v, m) => Mosaic = IoRegisters.Merge(Mosaic, v, m));
        io.Register(MosaicOffset + 2, null, (_, _) => { });
        io.Register(BldCntOffset, () => BldCnt, (v, m) => BldCnt = (ushort)(IoRegisters.Merge(BldCnt, v, m) & 0x3FFF));
        io.Register(BldAlphaOffset, () => BldAlpha, (v, m) => BldAlpha = (ushort)(IoRegisters.Merge(BldAlpha, v, m) & 0x1F1F));
        io.Register(BldYOffset, null, (v, m) => BldY = (ushort)(IoRegisters.Merge(BldY, v, m) & 0x1F));
    }

    /// <summary>VBlank: the internal reference points reload from BGxX/BGxY.</summary>
    public void LatchReferences()
    {
        for (int i = 0; i < 2; i++)
        {
            InternalX[i] = RefX[i];
            InternalY[i] = RefY[i];
        }
    }

    /// <summary>After a drawn line: the internal reference points move by PB and PD.</summary>
    public void StepReferences()
    {
        for (int i = 0; i < 2; i++)
        {
            InternalX[i] += Pb[i];
            InternalY[i] += Pd[i];
        }
    }

    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("VREG", 1);
        writer.Write(BgCnt);
        writer.Write(BgHofs);
        writer.Write(BgVofs);
        writer.Write(Pa);
        writer.Write(Pb);
        writer.Write(Pc);
        writer.Write(Pd);
        writer.Write(RefX);
        writer.Write(RefY);
        writer.Write(InternalX);
        writer.Write(InternalY);
        foreach (ushort value in (ReadOnlySpan<ushort>)[Win0H, Win1H, Win0V, Win1V, WinIn, WinOut, Mosaic, BldCnt, BldAlpha, BldY])
            writer.Write(value);
        writer.EndChunk();
    }

    /// <summary>Loads the registers with the masks their writes apply, so a damaged state can't index past the renderers' tables.</summary>
    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("VREG", 1);
        reader.ReadInto<ushort>(BgCnt);
        reader.ReadInto<ushort>(BgHofs);
        reader.ReadInto<ushort>(BgVofs);
        reader.ReadInto<short>(Pa);
        reader.ReadInto<short>(Pb);
        reader.ReadInto<short>(Pc);
        reader.ReadInto<short>(Pd);
        reader.ReadInto<int>(RefX);
        reader.ReadInto<int>(RefY);
        reader.ReadInto<int>(InternalX);
        reader.ReadInto<int>(InternalY);
        Win0H = reader.ReadUInt16();
        Win1H = reader.ReadUInt16();
        Win0V = reader.ReadUInt16();
        Win1V = reader.ReadUInt16();
        WinIn = (ushort)(reader.ReadUInt16() & 0x3F3F);
        WinOut = (ushort)(reader.ReadUInt16() & 0x3F3F);
        Mosaic = reader.ReadUInt16();
        BldCnt = (ushort)(reader.ReadUInt16() & 0x3FFF);
        BldAlpha = (ushort)(reader.ReadUInt16() & 0x1F1F);
        BldY = (ushort)(reader.ReadUInt16() & 0x1F);
        reader.EndChunk();
        for (int bg = 0; bg < 4; bg++)
        {
            BgCnt[bg] &= bg < 2 ? (ushort)0xDFFF : (ushort)0xFFFF;
            BgHofs[bg] &= 0x1FF;
            BgVofs[bg] &= 0x1FF;
        }
    }

    private static int MergeReference(int current, ushort value, ushort mask, bool high)
    {
        uint raw = (uint)current & 0x0FFF_FFFF;
        if (high)
            raw = (raw & 0x0000_FFFF) | ((uint)IoRegisters.Merge((ushort)(raw >> 16), value, mask) << 16);
        else
            raw = (raw & 0xFFFF_0000) | IoRegisters.Merge((ushort)raw, value, mask);
        return (int)(raw << 4) >> 4; // 28 bits, sign extended
    }
}
