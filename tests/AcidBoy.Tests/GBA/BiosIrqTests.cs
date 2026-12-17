using AcidBoy.Core;
using AcidBoy.GB.Link;
using AcidBoy.GBA;
using static AcidBoy.Tests.GBA.ArmAsm;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// The real BIOS runs SWIs in System mode with the caller's CPSR I bit (GBATEK "How BIOS Processes SWIs"), so an IRQ
/// is taken in the middle of a long copy or decompression. The HLE BIOS does the same for CpuSet, CpuFastSet and
/// LZ77UnComp. Emerald needs it on a link cable: a child in a 30,000-cycle CpuFastSet must still answer the serial
/// IRQ before the parent's next word, or it reads 0xFFFF and reports a communication error.
/// </summary>
public class BiosIrqTests
{
    private const uint Handler = GbaTestRoms.RomBase + 0x400, Data = GbaTestRoms.RomBase + 0x1000;
    private const uint Results = 0x03000000;
    private const int OutputBytes = 0x4000;

    // r2 for each SWI: CpuSet copies 0x2000 halfwords, CpuFastSet fills 0x1000 words; LZ77 takes no control word.
    [Theory]
    [InlineData(0x0B, 0x0200_0000u, 0x0000_2000u)]
    [InlineData(0x0C, 0x0200_0000u, 0x0100_1000u)]
    [InlineData(0x11, 0x0200_0000u, 0u)]
    [InlineData(0x12, 0x0600_0000u, 0u)]
    public void A_Timer_Irq_Runs_In_The_Middle_Of_A_Long_Swi_Which_Then_Finishes_Its_Work(int swi, uint destination, uint control)
    {
        var interrupted = Run(swi, destination, control, irq: true);
        var plain = Run(swi, destination, control, irq: false);

        Assert.Equal(1u, Word(interrupted, Results + 0x0C)); // the code after the SWI ran
        Assert.Equal(1u, Word(interrupted, Results + 0x14)); // the handler ran once...
        Assert.Equal(0u, Word(interrupted, Results + 0x10)); // ...before the SWI reached the end of its output
        Assert.Equal(Data, Word(interrupted, Results + 0x00)); // and the SWI's registers are the caller's
        Assert.Equal(destination, Word(interrupted, Results + 0x04));
        Assert.Equal(control, Word(interrupted, Results + 0x08));
        Assert.NotEqual(0u, Word(plain, destination + OutputBytes - 4));
        for (uint offset = 0; offset < OutputBytes; offset += 4)
            Assert.Equal(Word(plain, destination + offset), Word(interrupted, destination + offset));
    }

    [Fact]
    public void An_Irq_Masked_By_The_Caller_Waits_For_The_End_Of_The_Swi()
    {
        var gba = Run(0x0C, 0x0200_0000, 0x0100_1000, irq: true, callerMasksIrqs: true);

        Assert.Equal(1u, Word(gba, Results + 0x14));
        Assert.Equal(0x5A5A_5A5Au, Word(gba, Results + 0x10)); // the fill was done when the handler ran
    }

    [Fact]
    public void A_State_Saved_In_The_Irq_Handler_Resumes_The_Swi_Where_It_Stopped()
    {
        byte[] rom = Rom(0x0C, 0x0200_0000, 0x0100_1000, irq: true, callerMasksIrqs: false);
        var original = new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
        while (Word(original, Results + 0x14) == 0) original.RunCycles(8); // stops inside the handler
        var writer = new StateWriter();
        original.SaveState(writer);
        var copy = new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
        copy.LoadState(new StateReader(writer.ToArray()));

        // Both end the SWI on the same cycle: the copy goes on from where the original stopped, not from the start.
        Assert.Equal(CyclesToEnd(original), CyclesToEnd(copy));
        for (uint offset = 0; offset < OutputBytes; offset += 4)
            Assert.Equal(Word(original, 0x0200_0000 + offset), Word(copy, 0x0200_0000 + offset));
    }

    /// <summary>
    /// Emerald's failure on a cable, reduced: the child clears 32 KB with CpuFastSet (~49,000 cycles) while the parent
    /// sends two Multiplayer words ~20,000 cycles apart, the first just before the copy starts. The child's serial IRQ handler logs SIOMULTI0. Held until the
    /// end of the copy, it ran once and read the second word; taken during the copy, it reads each word in turn.
    /// </summary>
    [Fact]
    public void A_Child_In_A_Long_CpuFastSet_Reads_Each_Multiplayer_Word_Before_The_Next_One()
    {
        var child = new GameBoyAdvance(GbaCartridge.Load(ChildRom()), new EmulatorOptions());
        child.Io.Write16(0x134, 0); // RCNT: SIO
        child.Io.Write16(0x128, 0x6003); // Multiplayer, IRQ, 115200 bps
        child.Io.Write16(0x12A, 0xAAAA);
        var parent = new GameBoyAdvance(GbaCartridge.Load(GbaTestRoms.Create([GbaTestRoms.ArmBranchToSelf])), new EmulatorOptions());
        parent.Interrupts.MasterEnable = false;
        parent.Io.Write16(0x134, 0);
        parent.Io.Write16(0x128, 0x2003);
        var link = new LocalLink(parent, child);

        parent.RunCycles(1_000); // the first word comes in the child's wait and ends in its copy
        parent.Io.Write16(0x12A, 0x1234);
        parent.Io.Write16(0x128, 0x2083);
        parent.RunCycles(20_000);
        parent.Io.Write16(0x12A, 0x5678);
        parent.Io.Write16(0x128, 0x2083);
        for (int i = 0; i < 3; i++) link.RunFrame(parent, 8);

        Assert.Equal(1u, Word(child, Results + 0x0C)); // the copy ended
        Assert.Equal(2u, Word(child, Results + 0x14));
        Assert.Equal(0x1234u, Word(child, Results + 0x20));
        Assert.Equal(0x5678u, Word(child, Results + 0x24));
    }

    /// <summary>Enables the serial IRQ, fills 0x2000 words at 0x02000000 with CpuFastSet and marks the end; the handler logs SIOMULTI0.</summary>
    private static byte[] ChildRom()
    {
        var main = new List<uint>();
        main.AddRange(Load(0, Handler));
        main.AddRange(Load(1, 0x0300_7FFC));
        main.Add(Str(0, 1));
        main.AddRange(Load(5, 0x0400_0200));
        main.Add(Mov(3, 0x80)); // IE: serial
        main.Add(HalfTransfer(HalfKind.Strh, 3, 5));
        main.Add(Mov(3, 1));
        main.Add(HalfTransfer(HalfKind.Strh, 3, 5, 8));
        main.Add(Mov(7, 200)); // a wait, so the first word comes before the copy and ends during it
        main.Add(Sub(7, 7, Imm(1), s: true));
        main.Add(B(GbaTestRoms.CodeAddress + (uint)main.Count * 4, GbaTestRoms.CodeAddress + (uint)(main.Count - 1) * 4, cond: Cond.Ne));
        main.AddRange(Load(0, Data));
        main.AddRange(Load(1, 0x0200_0000));
        main.AddRange(Load(2, 0x0100_2000));
        main.Add(Swi(0x0C_0000));
        main.AddRange(Load(6, Results));
        main.Add(Mov(3, 1));
        main.Add(Str(3, 6, 0x0C));
        main.Add(GbaTestRoms.ArmBranchToSelf);

        var handler = new List<uint>();
        handler.AddRange(Load(1, 0x0400_0120));
        handler.Add(HalfTransfer(HalfKind.Ldrh, 2, 1));
        handler.AddRange(Load(3, Results));
        handler.Add(Ldr(4, 3, 0x14));
        handler.Add(Data(Op.Add, 6, 3, Reg(4, Shift.Lsl, 2)));
        handler.Add(Str(2, 6, 0x20));
        handler.Add(Add(4, 4, Imm(1)));
        handler.Add(Str(4, 3, 0x14));
        handler.Add(Add(1, 0, Imm(0x200)));
        handler.Add(Mov(2, 0x80));
        handler.Add(HalfTransfer(HalfKind.Strh, 2, 1, 2));
        handler.Add(Bx(Lr));
        return Assemble(main, handler, 0x0C);
    }

    private static long CyclesToEnd(GameBoyAdvance gba)
    {
        while (Word(gba, Results + 0x0C) == 0) gba.RunCycles(8);
        return gba.Cycles;
    }

    private static GameBoyAdvance Run(int swi, uint destination, uint control, bool irq, bool callerMasksIrqs = false)
    {
        var gba = new GameBoyAdvance(GbaCartridge.Load(Rom(swi, destination, control, irq, callerMasksIrqs)), new EmulatorOptions());
        for (int i = 0; i < 3; i++) gba.RunFrame();
        return gba;
    }

    /// <summary>
    /// Starts timer 0 to overflow 4,000 cycles later (its IRQ enabled if <paramref name="irq"/>), calls the SWI and
    /// stores r0-r2 and a mark after it. The handler stores the last output word and counts itself.
    /// </summary>
    private static byte[] Rom(int swi, uint destination, uint control, bool irq, bool callerMasksIrqs)
    {
        var main = new List<uint>();
        main.AddRange(Load(0, Handler));
        main.AddRange(Load(1, 0x0300_7FFC));
        main.Add(Str(0, 1));
        main.AddRange(Load(5, 0x0400_0100));
        main.AddRange(Load(3, 0x1_0000 - 4000));
        main.Add(HalfTransfer(HalfKind.Strh, 3, 5));
        main.Add(Mov(3, 0xC0)); // TM0CNT_H: enabled, IRQ
        main.Add(HalfTransfer(HalfKind.Strh, 3, 5, 2));
        main.Add(Add(5, 5, Imm(0x100)));
        main.Add(Mov(3, irq ? 8u : 0u)); // IE: timer 0
        main.Add(HalfTransfer(HalfKind.Strh, 3, 5));
        main.Add(Mov(3, 1)); // IME
        main.Add(HalfTransfer(HalfKind.Strh, 3, 5, 8));
        if (callerMasksIrqs) main.Add(MsrImm(0x9F, fields: 1)); // System mode with CPSR I set
        main.AddRange(Load(0, Data));
        main.AddRange(Load(1, destination));
        main.AddRange(Load(2, control));
        main.Add(Swi((uint)swi << 16));
        if (callerMasksIrqs) main.Add(MsrImm(0x1F, fields: 1)); // I clear again: the IRQ is taken here
        main.AddRange(Load(6, Results));
        main.Add(Str(0, 6));
        main.Add(Str(1, 6, 4));
        main.Add(Str(2, 6, 8));
        main.Add(Mov(3, 1));
        main.Add(Str(3, 6, 0x0C));
        main.Add(GbaTestRoms.ArmBranchToSelf);

        // Called by the BIOS's IRQ code with r0 = 0x04000000: stops the timer, acknowledges it, records.
        var handler = new List<uint>();
        handler.AddRange(Load(1, destination + OutputBytes - 4));
        handler.Add(Ldr(2, 1));
        handler.AddRange(Load(3, Results));
        handler.Add(Str(2, 3, 0x10));
        handler.Add(Ldr(2, 3, 0x14));
        handler.Add(Add(2, 2, Imm(1)));
        handler.Add(Str(2, 3, 0x14));
        handler.Add(Add(1, 0, Imm(0x100)));
        handler.Add(Mov(2, 0));
        handler.Add(HalfTransfer(HalfKind.Strh, 2, 1, 2));
        handler.Add(Add(1, 0, Imm(0x200)));
        handler.Add(Mov(2, 8));
        handler.Add(HalfTransfer(HalfKind.Strh, 2, 1, 2));
        handler.Add(Bx(Lr));

        return Assemble(main, handler, swi);
    }

    /// <summary>A ROM with <paramref name="main"/> at 0xC0, <paramref name="handler"/> at <see cref="Handler"/> and <paramref name="swi"/>'s source at <see cref="Data"/>.</summary>
    private static byte[] Assemble(List<uint> main, List<uint> handler, int swi)
    {
        var program = new uint[(Handler - GbaTestRoms.CodeAddress) / 4 + handler.Count];
        main.CopyTo(program);
        handler.CopyTo(program, (int)(Handler - GbaTestRoms.CodeAddress) / 4);
        var rom = GbaTestRoms.Create(program, size: 0x8000);
        WriteData(rom.AsSpan((int)(Data - GbaTestRoms.RomBase)), swi);
        return rom;
    }

    /// <summary>
    /// The source: a 0x5A5A5A5A word for the fill, nonzero halfwords for the copy, or an LZ77 stream of groups of 7
    /// literals and a 4-byte copy, 11 bytes each, so a group can end on an odd address (a VRAM halfword half written).
    /// </summary>
    private static void WriteData(Span<byte> data, int swi)
    {
        if (swi == 0x0C)
        {
            data[..4].Fill(0x5A);
            return;
        }
        if (swi == 0x0B)
        {
            for (int i = 0; i < OutputBytes; i++) data[i] = (byte)(i * 7 + 1 | 1);
            return;
        }
        data[0] = 0x10;
        data[1] = unchecked((byte)OutputBytes);
        data[2] = (byte)(OutputBytes >> 8);
        data[3] = (byte)(OutputBytes >> 16);
        int at = 4;
        for (int group = 0; group * 11 < OutputBytes; group++)
        {
            data[at++] = 0x01; // the 8th token is a copy
            for (int i = 0; i < 7; i++) data[at++] = (byte)((group * 7 + i) * 13 | 1);
            data[at++] = 0x10; // length 1 + 3 = 4, distance ((0 << 8) | 6) + 1 = 7
            data[at++] = 0x06;
        }
    }

    /// <summary>MOV and ADDs that put <paramref name="value"/> in <paramref name="rd"/>.</summary>
    private static IEnumerable<uint> Load(int rd, uint value)
    {
        yield return Mov(rd, value & 0xFF);
        for (int shift = 8; shift < 32; shift += 8)
            if ((value >> shift & 0xFF) != 0) yield return Add(rd, rd, Imm(value & (0xFFu << shift)));
    }

    private static uint Word(GameBoyAdvance gba, uint address) =>
        (uint)(gba.Peek(address) | gba.Peek(address + 1) << 8 | gba.Peek(address + 2) << 16 | gba.Peek(address + 3) << 24);
}
