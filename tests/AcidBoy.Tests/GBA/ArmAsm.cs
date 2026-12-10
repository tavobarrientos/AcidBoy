using System.Numerics;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// A small ARM and Thumb encoder for the CPU tests, so they read as assembly instead of magic words.
/// Encodings follow GBATEK's "ARM Instruction Set" and "THUMB Instruction Set".
/// </summary>
public static class ArmAsm
{
    public enum Cond : uint { Eq, Ne, Cs, Cc, Mi, Pl, Vs, Vc, Hi, Ls, Ge, Lt, Gt, Le, Al, Nv }

    public enum Op : uint { And, Eor, Sub, Rsb, Add, Adc, Sbc, Rsc, Tst, Teq, Cmp, Cmn, Orr, Mov, Bic, Mvn }

    public enum Shift : uint { Lsl, Lsr, Asr, Ror }

    public const int Sp = 13, Lr = 14, Pc = 15;

    /// <summary>The second operand of a data processing instruction (bits 0-11 and the I bit).</summary>
    public readonly record struct Operand(uint Bits, bool Immediate);

    /// <summary>An immediate that fits an 8-bit value rotated right by an even amount.</summary>
    public static Operand Imm(uint value)
    {
        for (int rotate = 0; rotate < 32; rotate += 2)
        {
            uint imm = BitOperations.RotateLeft(value, rotate);
            if (imm <= 0xFF) return new Operand(((uint)rotate / 2 << 8) | imm, true);
        }
        throw new ArgumentException($"0x{value:X} is not an ARM immediate", nameof(value));
    }

    /// <summary>An 8-bit immediate with an explicit rotate field (for carry tests).</summary>
    public static Operand ImmRotated(uint imm8, uint rotateField) => new((rotateField << 8) | imm8, true);

    /// <summary>Rm shifted by an immediate (amount 0 of LSR/ASR means 32, ROR #0 is RRX).</summary>
    public static Operand Reg(int rm, Shift shift = Shift.Lsl, int amount = 0) =>
        new(((uint)amount << 7) | ((uint)shift << 5) | (uint)rm, false);

    /// <summary>Rm shifted by the low byte of Rs.</summary>
    public static Operand RegShift(int rm, Shift shift, int rs) =>
        new(((uint)rs << 8) | ((uint)shift << 5) | 0x10 | (uint)rm, false);

    public static uint Data(Op op, int rd, int rn, Operand operand, bool s = false, Cond cond = Cond.Al) =>
        ((uint)cond << 28) | (operand.Immediate ? 1u << 25 : 0) | ((uint)op << 21) | (s ? 1u << 20 : 0) |
        ((uint)rn << 16) | ((uint)rd << 12) | operand.Bits;

    public static uint Mov(int rd, Operand operand, bool s = false, Cond cond = Cond.Al) => Data(Op.Mov, rd, 0, operand, s, cond);
    public static uint Mov(int rd, uint imm, Cond cond = Cond.Al) => Mov(rd, Imm(imm), false, cond);
    public static uint Add(int rd, int rn, Operand operand, bool s = false) => Data(Op.Add, rd, rn, operand, s);
    public static uint Sub(int rd, int rn, Operand operand, bool s = false) => Data(Op.Sub, rd, rn, operand, s);
    public static uint Cmp(int rn, Operand operand) => Data(Op.Cmp, 0, rn, operand, true);

    /// <summary>MUL/MLA Rd, Rm, Rs (, Rn).</summary>
    public static uint Mul(int rd, int rm, int rs, bool s = false) =>
        0xE0000090 | (s ? 1u << 20 : 0) | ((uint)rd << 16) | ((uint)rs << 8) | (uint)rm;

    public static uint Mla(int rd, int rm, int rs, int rn, bool s = false) =>
        Mul(rd, rm, rs, s) | (1u << 21) | ((uint)rn << 12);

    /// <summary>UMULL/UMLAL/SMULL/SMLAL RdLo, RdHi, Rm, Rs.</summary>
    public static uint MulLong(int rdLo, int rdHi, int rm, int rs, bool signed, bool accumulate, bool s = false) =>
        0xE0800090 | (signed ? 1u << 22 : 0) | (accumulate ? 1u << 21 : 0) | (s ? 1u << 20 : 0) |
        ((uint)rdHi << 16) | ((uint)rdLo << 12) | ((uint)rs << 8) | (uint)rm;

    /// <summary>LDR/STR(B) with an immediate offset (negative subtracts).</summary>
    public static uint Transfer(bool load, int rd, int rn, int offset = 0, bool pre = true, bool writeBack = false, bool byteAccess = false) =>
        0xE4000000 | (pre ? 1u << 24 : 0) | (offset >= 0 ? 1u << 23 : 0) | (byteAccess ? 1u << 22 : 0) |
        (writeBack ? 1u << 21 : 0) | (load ? 1u << 20 : 0) | ((uint)rn << 16) | ((uint)rd << 12) | (uint)Math.Abs(offset);

    public static uint Ldr(int rd, int rn, int offset = 0, bool pre = true, bool writeBack = false) => Transfer(true, rd, rn, offset, pre, writeBack);
    public static uint Str(int rd, int rn, int offset = 0, bool pre = true, bool writeBack = false) => Transfer(false, rd, rn, offset, pre, writeBack);
    public static uint Ldrb(int rd, int rn, int offset = 0) => Transfer(true, rd, rn, offset, byteAccess: true);
    public static uint Strb(int rd, int rn, int offset = 0) => Transfer(false, rd, rn, offset, byteAccess: true);

    /// <summary>LDR/STR with a register offset shifted by an immediate.</summary>
    public static uint TransferReg(bool load, int rd, int rn, int rm, Shift shift = Shift.Lsl, int amount = 0, bool up = true) =>
        0xE6000000 | (1u << 24) | (up ? 1u << 23 : 0) | (load ? 1u << 20 : 0) | ((uint)rn << 16) | ((uint)rd << 12) |
        ((uint)amount << 7) | ((uint)shift << 5) | (uint)rm;

    public enum HalfKind : uint { Strh = 0x0B, Ldrh = 0x10_0B, Ldrsb = 0x10_0D, Ldrsh = 0x10_0F }

    /// <summary>LDRH/STRH/LDRSB/LDRSH with an immediate offset.</summary>
    public static uint HalfTransfer(HalfKind kind, int rd, int rn, int offset = 0, bool pre = true, bool writeBack = false)
    {
        uint abs = (uint)Math.Abs(offset);
        uint load = (uint)kind >> 8 != 0 ? 1u << 20 : 0;
        return 0xE0400000 | (pre ? 1u << 24 : 0) | (offset >= 0 ? 1u << 23 : 0) | (writeBack ? 1u << 21 : 0) | load |
            ((uint)rn << 16) | ((uint)rd << 12) | ((abs & 0xF0) << 4) | (((uint)kind & 0xF) << 4) | (abs & 0xF);
    }

    /// <summary>LDM/STM Rn{!}, {list}{^}.</summary>
    public static uint Block(bool load, int rn, ushort list, bool pre, bool up, bool writeBack = false, bool s = false) =>
        0xE8000000 | (pre ? 1u << 24 : 0) | (up ? 1u << 23 : 0) | (s ? 1u << 22 : 0) | (writeBack ? 1u << 21 : 0) |
        (load ? 1u << 20 : 0) | ((uint)rn << 16) | list;

    public static ushort List(params int[] registers)
    {
        ushort list = 0;
        foreach (int r in registers) list |= (ushort)(1 << r);
        return list;
    }

    public static uint Swp(int rd, int rm, int rn, bool byteAccess = false) =>
        0xE1000090 | (byteAccess ? 1u << 22 : 0) | ((uint)rn << 16) | ((uint)rd << 12) | (uint)rm;

    public static uint Mrs(int rd, bool spsr = false) => 0xE10F0000 | (spsr ? 1u << 22 : 0) | ((uint)rd << 12);

    /// <summary>MSR CPSR/SPSR_fields, Rm. <paramref name="fields"/> is bits 16-19: 8 = f, 4 = s, 2 = x, 1 = c.</summary>
    public static uint Msr(int rm, uint fields = 0xF, bool spsr = false) =>
        0xE120F000 | (spsr ? 1u << 22 : 0) | (fields << 16) | (uint)rm;

    public static uint MsrImm(uint value, uint fields = 0x8, bool spsr = false) =>
        0xE320F000 | (spsr ? 1u << 22 : 0) | (fields << 16) | Imm(value).Bits;

    /// <summary>B/BL from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static uint B(uint from, uint to, bool link = false, Cond cond = Cond.Al) =>
        ((uint)cond << 28) | 0x0A000000 | (link ? 1u << 24 : 0) | (((to - from - 8) >> 2) & 0xFFFFFF);

    public static uint Bx(int rm) => 0xE12FFF10 | (uint)rm;
    public static uint Swi(uint comment) => 0xEF000000 | (comment & 0xFFFFFF);
    public const uint Undefined = 0xE7F000F0;
    public const uint Nop = 0xE1A00000;

    /// <summary>Thumb encoders.</summary>
    public static class T
    {
        public static ushort ShiftImm(Shift shift, int rd, int rs, int amount) =>
            (ushort)(((uint)shift << 11) | ((uint)amount << 6) | ((uint)rs << 3) | (uint)rd);

        public static ushort AddReg(int rd, int rs, int rn) => (ushort)(0x1800 | (rn << 6) | (rs << 3) | rd);
        public static ushort SubReg(int rd, int rs, int rn) => (ushort)(0x1A00 | (rn << 6) | (rs << 3) | rd);
        public static ushort AddImm3(int rd, int rs, int imm) => (ushort)(0x1C00 | (imm << 6) | (rs << 3) | rd);
        public static ushort SubImm3(int rd, int rs, int imm) => (ushort)(0x1E00 | (imm << 6) | (rs << 3) | rd);

        public static ushort Mov(int rd, int imm) => (ushort)(0x2000 | (rd << 8) | imm);
        public static ushort Cmp(int rd, int imm) => (ushort)(0x2800 | (rd << 8) | imm);
        public static ushort Add(int rd, int imm) => (ushort)(0x3000 | (rd << 8) | imm);
        public static ushort Sub(int rd, int imm) => (ushort)(0x3800 | (rd << 8) | imm);

        public enum AluOp { And, Eor, Lsl, Lsr, Asr, Adc, Sbc, Ror, Tst, Neg, Cmp, Cmn, Orr, Mul, Bic, Mvn }

        public static ushort Alu(AluOp op, int rd, int rs) => (ushort)(0x4000 | ((int)op << 6) | (rs << 3) | rd);

        /// <summary>Format 5: ADD/CMP/MOV with any registers.</summary>
        public static ushort HiAdd(int rd, int rs) => Hi(0, rd, rs);
        public static ushort HiCmp(int rd, int rs) => Hi(1, rd, rs);
        public static ushort HiMov(int rd, int rs) => Hi(2, rd, rs);
        public static ushort Bx(int rs) => (ushort)(0x4700 | (rs << 3));

        private static ushort Hi(int op, int rd, int rs) =>
            (ushort)(0x4400 | (op << 8) | ((rd & 8) << 4) | (rs << 3) | (rd & 7));

        public static ushort LdrPc(int rd, int wordOffset) => (ushort)(0x4800 | (rd << 8) | wordOffset);

        /// <summary>Format 7: 0 STR, 1 STRB, 2 LDR, 3 LDRB [Rb, Ro].</summary>
        public static ushort TransferReg(int kind, int rd, int rb, int ro) => (ushort)(0x5000 | (kind << 10) | (ro << 6) | (rb << 3) | rd);

        /// <summary>Format 8: 0 STRH, 1 LDSB, 2 LDRH, 3 LDSH [Rb, Ro].</summary>
        public static ushort TransferSigned(int kind, int rd, int rb, int ro) => (ushort)(0x5200 | (kind << 10) | (ro << 6) | (rb << 3) | rd);

        public static ushort Str(int rd, int rb, int wordOffset) => (ushort)(0x6000 | (wordOffset << 6) | (rb << 3) | rd);
        public static ushort Ldr(int rd, int rb, int wordOffset) => (ushort)(0x6800 | (wordOffset << 6) | (rb << 3) | rd);
        public static ushort Strb(int rd, int rb, int offset) => (ushort)(0x7000 | (offset << 6) | (rb << 3) | rd);
        public static ushort Ldrb(int rd, int rb, int offset) => (ushort)(0x7800 | (offset << 6) | (rb << 3) | rd);
        public static ushort Strh(int rd, int rb, int halfOffset) => (ushort)(0x8000 | (halfOffset << 6) | (rb << 3) | rd);
        public static ushort Ldrh(int rd, int rb, int halfOffset) => (ushort)(0x8800 | (halfOffset << 6) | (rb << 3) | rd);
        public static ushort StrSp(int rd, int wordOffset) => (ushort)(0x9000 | (rd << 8) | wordOffset);
        public static ushort LdrSp(int rd, int wordOffset) => (ushort)(0x9800 | (rd << 8) | wordOffset);
        public static ushort AddPc(int rd, int wordOffset) => (ushort)(0xA000 | (rd << 8) | wordOffset);
        public static ushort AddSp(int rd, int wordOffset) => (ushort)(0xA800 | (rd << 8) | wordOffset);
        public static ushort AdjustSp(int bytes) => (ushort)(0xB000 | (bytes < 0 ? 0x80 | (-bytes >> 2) : bytes >> 2));
        public static ushort Push(int list, bool lr = false) => (ushort)(0xB400 | (lr ? 0x100 : 0) | list);
        public static ushort Pop(int list, bool pc = false) => (ushort)(0xBC00 | (pc ? 0x100 : 0) | list);
        public static ushort Stmia(int rb, int list) => (ushort)(0xC000 | (rb << 8) | list);
        public static ushort Ldmia(int rb, int list) => (ushort)(0xC800 | (rb << 8) | list);

        public static ushort BCond(Cond cond, uint from, uint to) => (ushort)(0xD000 | ((int)cond << 8) | (int)(((to - from - 4) >> 1) & 0xFF));
        public static ushort Swi(int comment) => (ushort)(0xDF00 | comment);
        public static ushort B(uint from, uint to) => (ushort)(0xE000 | (int)(((to - from - 4) >> 1) & 0x7FF));

        /// <summary>The two halves of BL from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static (ushort High, ushort Low) Bl(uint from, uint to)
        {
            uint offset = to - from - 4;
            return ((ushort)(0xF000 | ((offset >> 12) & 0x7FF)), (ushort)(0xF800 | ((offset >> 1) & 0x7FF)));
        }

        public const ushort Undefined = 0xDE00;
    }
}
