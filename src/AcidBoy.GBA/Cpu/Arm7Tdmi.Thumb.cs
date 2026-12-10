using System.Numerics;

namespace AcidBoy.GBA;

// The Thumb instruction set (GBATEK "THUMB Instruction Set", formats 1-19). The table is indexed by opcode bits
// 15-6. Handlers run with R15 = the instruction's address + 4 and the next fetch already done.
public sealed unsafe partial class Arm7Tdmi
{
    private static readonly delegate*<Arm7Tdmi, uint, void>[] s_thumb = BuildThumbTable();

    private static delegate*<Arm7Tdmi, uint, void>[] BuildThumbTable()
    {
        var table = new delegate*<Arm7Tdmi, uint, void>[1024];
        for (int i = 0; i < table.Length; i++) table[i] = DecodeThumb(i);
        return table;
    }

    /// <summary>Picks the handler for opcode bits 15-6 (<paramref name="i"/>: bit 9 is opcode bit 15).</summary>
    private static delegate*<Arm7Tdmi, uint, void> DecodeThumb(int i)
    {
        switch (i >> 7)
        {
            case 0:
                return ((i >> 5) & 3) == 3 ? &OpThumbAddSubtract : &OpThumbShiftImmediate;
            case 1:
                return &OpThumbImmediate;
            case 2:
                if ((i >> 4) == 0x10) return &OpThumbAlu;
                if ((i >> 4) == 0x11) return &OpThumbHighRegister;
                if ((i >> 5) == 0x09) return &OpThumbLoadPcRelative;
                return (i & 0x8) == 0 ? &OpThumbTransferRegister : &OpThumbTransferSigned;
            case 3:
                return &OpThumbTransferImmediate;
            case 4:
                return (i & 0x40) == 0 ? &OpThumbTransferHalf : &OpThumbTransferStack;
            case 5:
                if ((i & 0x40) == 0) return &OpThumbLoadAddress;
                if (((i >> 2) & 0xF) == 0) return &OpThumbAdjustStack;
                if (((i >> 2) & 0x6) == 0x4) return &OpThumbPushPop;
                return &OpUndefined;
            case 6:
                if ((i & 0x40) == 0) return &OpThumbMultipleTransfer;
                return ((i >> 2) & 0xF) switch
                {
                    0xF => &OpThumbSoftwareInterrupt,
                    0xE => &OpUndefined,
                    _ => &OpThumbConditionalBranch,
                };
            default:
                return ((i >> 5) & 3) switch
                {
                    0 => &OpThumbBranch,
                    1 => &OpUndefined,
                    2 => &OpThumbBranchLinkHigh,
                    _ => &OpThumbBranchLinkLow,
                };
        }
    }

    private static void OpThumbAddSubtract(Arm7Tdmi c, uint op) => c.ThumbAddSubtract(op);
    private static void OpThumbShiftImmediate(Arm7Tdmi c, uint op) => c.ThumbShiftImmediate(op);
    private static void OpThumbImmediate(Arm7Tdmi c, uint op) => c.ThumbImmediate(op);
    private static void OpThumbAlu(Arm7Tdmi c, uint op) => c.ThumbAlu(op);
    private static void OpThumbHighRegister(Arm7Tdmi c, uint op) => c.ThumbHighRegister(op);
    private static void OpThumbLoadPcRelative(Arm7Tdmi c, uint op) => c.ThumbLoadPcRelative(op);
    private static void OpThumbTransferRegister(Arm7Tdmi c, uint op) => c.ThumbTransferRegister(op);
    private static void OpThumbTransferSigned(Arm7Tdmi c, uint op) => c.ThumbTransferSigned(op);
    private static void OpThumbTransferImmediate(Arm7Tdmi c, uint op) => c.ThumbTransferImmediate(op);
    private static void OpThumbTransferHalf(Arm7Tdmi c, uint op) => c.ThumbTransferHalf(op);
    private static void OpThumbTransferStack(Arm7Tdmi c, uint op) => c.ThumbTransferStack(op);
    private static void OpThumbLoadAddress(Arm7Tdmi c, uint op) => c.ThumbLoadAddress(op);
    private static void OpThumbAdjustStack(Arm7Tdmi c, uint op) => c.ThumbAdjustStack(op);
    private static void OpThumbPushPop(Arm7Tdmi c, uint op) => c.ThumbPushPop(op);
    private static void OpThumbMultipleTransfer(Arm7Tdmi c, uint op) => c.ThumbMultipleTransfer(op);
    private static void OpThumbSoftwareInterrupt(Arm7Tdmi c, uint op) => c.SoftwareInterrupt((int)(op & 0xFF), c._r[15] - 2);
    private static void OpThumbConditionalBranch(Arm7Tdmi c, uint op) => c.ThumbConditionalBranch(op);
    private static void OpThumbBranch(Arm7Tdmi c, uint op) => c.Branch(c._r[15] + (uint)(((int)(op << 21)) >> 20), true);

    // BL, first half: LR = PC + (offset << 12).
    private static void OpThumbBranchLinkHigh(Arm7Tdmi c, uint op) => c._r[14] = c._r[15] + (uint)(((int)(op << 21)) >> 9);

    private static void OpThumbBranchLinkLow(Arm7Tdmi c, uint op) => c.ThumbBranchLinkLow(op);

    // Format 1: LSL/LSR/ASR Rd, Rs, #offset.
    private void ThumbShiftImmediate(uint op)
    {
        uint carry = CarryBit;
        uint result = ShiftByImmediate((op >> 11) & 3, _r[(op >> 3) & 7], (int)((op >> 6) & 0x1F), ref carry);
        SetNZC(result, carry);
        _r[op & 7] = result;
    }

    // Format 2: ADD/SUB Rd, Rs, Rn/#imm3.
    private void ThumbAddSubtract(uint op)
    {
        uint n = _r[(op >> 3) & 7];
        uint m = (op & (1u << 10)) != 0 ? (op >> 6) & 7 : _r[(op >> 6) & 7];
        _r[op & 7] = (op & (1u << 9)) != 0 ? Subtract(n, m, true) : Add(n, m, true);
    }

    // Format 3: MOV/CMP/ADD/SUB Rd, #imm8.
    private void ThumbImmediate(uint op)
    {
        int rd = (int)((op >> 8) & 7);
        uint imm = op & 0xFF;
        switch ((op >> 11) & 3)
        {
            case 0: _r[rd] = imm; SetNZ(imm); break;
            case 1: Subtract(_r[rd], imm, true); break;
            case 2: _r[rd] = Add(_r[rd], imm, true); break;
            default: _r[rd] = Subtract(_r[rd], imm, true); break;
        }
    }

    // Format 4: ALU operations on low registers.
    private void ThumbAlu(uint op)
    {
        int rd = (int)(op & 7);
        uint d = _r[rd], s = _r[(op >> 3) & 7];
        uint carry = CarryBit;
        switch ((op >> 6) & 0xF)
        {
            case 0x0: d &= s; SetNZ(d); break;
            case 0x1: d ^= s; SetNZ(d); break;
            case 0x2:
                BusIdle(1);
                _fetchAccess = CodeN;
                d = ShiftByRegister(0, d, (int)(s & 0xFF), ref carry);
                SetNZC(d, carry);
                break;
            case 0x3:
                BusIdle(1);
                _fetchAccess = CodeN;
                d = ShiftByRegister(1, d, (int)(s & 0xFF), ref carry);
                SetNZC(d, carry);
                break;
            case 0x4:
                BusIdle(1);
                _fetchAccess = CodeN;
                d = ShiftByRegister(2, d, (int)(s & 0xFF), ref carry);
                SetNZC(d, carry);
                break;
            case 0x5: d = AddWithCarry(d, s, true); break;
            case 0x6: d = SubtractWithCarry(d, s, true); break;
            case 0x7:
                BusIdle(1);
                _fetchAccess = CodeN;
                d = ShiftByRegister(3, d, (int)(s & 0xFF), ref carry);
                SetNZC(d, carry);
                break;
            case 0x8: SetNZ(d & s); return;
            case 0x9: d = Subtract(0, s, true); break;
            case 0xA: Subtract(d, s, true); return;
            case 0xB: Add(d, s, true); return;
            case 0xC: d |= s; SetNZ(d); break;
            case 0xD:
                // MUL Rd, Rs = MULS Rd, Rs, Rd: the early termination looks at Rd.
                BusIdle(MultiplyCycles(d, true));
                _fetchAccess = CodeN;
                d *= s;
                SetNZ(d);
                break;
            case 0xE: d &= ~s; SetNZ(d); break;
            default: d = ~s; SetNZ(d); break;
        }
        _r[rd] = d;
    }

    // Format 5: ADD/CMP/MOV with high registers, and BX.
    private void ThumbHighRegister(uint op)
    {
        int rd = (int)((op & 7) | ((op >> 4) & 8));
        uint s = _r[(op >> 3) & 0xF];
        switch ((op >> 8) & 3)
        {
            case 0:
                uint sum = _r[rd] + s;
                if (rd == 15) Branch(sum, true);
                else _r[rd] = sum;
                break;
            case 1:
                Subtract(_r[rd], s, true);
                break;
            case 2:
                if (rd == 15) Branch(s, true);
                else _r[rd] = s;
                break;
            default:
                Branch(s, (s & 1) != 0);
                break;
        }
    }

    // Format 6: LDR Rd, [PC, #imm8 * 4], with PC word-aligned.
    private void ThumbLoadPcRelative(uint op)
    {
        uint value = BusRead32(((_r[15] & ~2u) + ((op & 0xFF) << 2)) & ~3u, Access.NonSequential);
        BusIdle(1);
        _fetchAccess = CodeN;
        _r[(op >> 8) & 7] = value;
    }

    // Format 7: STR/STRB/LDR/LDRB Rd, [Rb, Ro].
    private void ThumbTransferRegister(uint op)
    {
        uint address = _r[(op >> 3) & 7] + _r[(op >> 6) & 7];
        ThumbTransfer((op >> 10) & 3, (int)(op & 7), address);
    }

    // Format 8: STRH/LDSB/LDRH/LDSH Rd, [Rb, Ro].
    private void ThumbTransferSigned(uint op)
    {
        uint address = _r[(op >> 3) & 7] + _r[(op >> 6) & 7];
        int rd = (int)(op & 7);
        _fetchAccess = CodeN;
        switch ((op >> 10) & 3)
        {
            case 0:
                BusWrite16(address, (ushort)_r[rd], Access.NonSequential);
                return;
            case 1:
                _r[rd] = (uint)(sbyte)BusRead8(address, Access.NonSequential);
                break;
            case 2:
                _r[rd] = ReadHalfRotated(address);
                break;
            default:
                _r[rd] = ReadHalfSigned(address);
                break;
        }
        BusIdle(1);
    }

    // Format 9: STR/LDR/STRB/LDRB Rd, [Rb, #imm5 (* 4 for words)].
    private void ThumbTransferImmediate(uint op)
    {
        bool byteAccess = (op & (1u << 12)) != 0;
        uint offset = (op >> 6) & 0x1F;
        uint address = _r[(op >> 3) & 7] + (byteAccess ? offset : offset << 2);
        // Same kinds as format 7: 0 STR, 1 STRB, 2 LDR, 3 LDRB.
        ThumbTransfer(((op >> 10) & 2) | (byteAccess ? 1u : 0u), (int)(op & 7), address);
    }

    private void ThumbTransfer(uint kind, int rd, uint address)
    {
        _fetchAccess = CodeN;
        switch (kind)
        {
            case 0:
                BusWrite32(address, _r[rd], Access.NonSequential);
                return;
            case 1:
                BusWrite8(address, (byte)_r[rd], Access.NonSequential);
                return;
            case 2:
                _r[rd] = ReadWordRotated(address, Access.NonSequential);
                break;
            default:
                _r[rd] = BusRead8(address, Access.NonSequential);
                break;
        }
        BusIdle(1);
    }

    // Format 10: STRH/LDRH Rd, [Rb, #imm5 * 2].
    private void ThumbTransferHalf(uint op)
    {
        uint address = _r[(op >> 3) & 7] + ((op >> 5) & 0x3E);
        int rd = (int)(op & 7);
        _fetchAccess = CodeN;
        if ((op & (1u << 11)) == 0)
        {
            BusWrite16(address, (ushort)_r[rd], Access.NonSequential);
            return;
        }
        _r[rd] = ReadHalfRotated(address);
        BusIdle(1);
    }

    // Format 11: STR/LDR Rd, [SP, #imm8 * 4].
    private void ThumbTransferStack(uint op)
    {
        uint address = _r[13] + ((op & 0xFF) << 2);
        ThumbTransfer((op >> 10) & 2, (int)((op >> 8) & 7), address);
    }

    // Format 12: ADD Rd, PC/SP, #imm8 * 4 (PC word-aligned).
    private void ThumbLoadAddress(uint op)
    {
        uint source = (op & (1u << 11)) != 0 ? _r[13] : _r[15] & ~2u;
        _r[(op >> 8) & 7] = source + ((op & 0xFF) << 2);
    }

    // Format 13: ADD SP, #+/-imm7 * 4.
    private void ThumbAdjustStack(uint op)
    {
        uint offset = (op & 0x7F) << 2;
        _r[13] = (op & 0x80) != 0 ? _r[13] - offset : _r[13] + offset;
    }

    // Format 14: PUSH {Rlist, LR} / POP {Rlist, PC}. POP PC stays in Thumb on ARMv4.
    // An empty list (without LR/PC) transfers R15 and moves SP by 0x40, as LDM/STM do.
    private void ThumbPushPop(uint op)
    {
        uint list = op & 0xFF;
        bool extra = (op & (1u << 8)) != 0;
        bool empty = list == 0 && !extra;
        uint size = empty ? 0x40u : (uint)(BitOperations.PopCount(list) + (extra ? 1 : 0)) * 4;
        Access access = Access.NonSequential;
        _fetchAccess = CodeN;

        if ((op & (1u << 11)) == 0)
        {
            uint address = _r[13] - size;
            _r[13] = address;
            if (empty)
            {
                BusWrite32(address, _r[15] + 2, access);
                return;
            }
            for (uint bits = list; bits != 0; bits &= bits - 1)
            {
                BusWrite32(address, _r[BitOperations.TrailingZeroCount(bits)], access);
                access = Access.Sequential;
                address += 4;
            }
            if (extra) BusWrite32(address, _r[14], access);
        }
        else
        {
            uint address = _r[13];
            _r[13] = address + size;
            if (empty)
            {
                uint target = BusRead32(address, access);
                BusIdle(1);
                Branch(target, true);
                return;
            }
            for (uint bits = list; bits != 0; bits &= bits - 1)
            {
                _r[BitOperations.TrailingZeroCount(bits)] = BusRead32(address, access);
                access = Access.Sequential;
                address += 4;
            }
            uint pc = extra ? BusRead32(address, access) : 0;
            BusIdle(1);
            if (extra) Branch(pc, true);
        }
    }

    // Format 15: STMIA/LDMIA Rb!, {Rlist}. Same base-in-list and empty-list rules as ARM's LDM/STM.
    private void ThumbMultipleTransfer(uint op)
    {
        int rb = (int)((op >> 8) & 7);
        uint list = op & 0xFF;
        uint address = _r[rb];
        Access access = Access.NonSequential;
        _fetchAccess = CodeN;

        if (list == 0)
        {
            _r[rb] = address + 0x40;
            if ((op & (1u << 11)) == 0) BusWrite32(address & ~3u, _r[15] + 2, access);
            else
            {
                uint target = BusRead32(address & ~3u, access);
                BusIdle(1);
                Branch(target, true);
            }
            return;
        }

        uint final = address + (uint)BitOperations.PopCount(list) * 4;
        if ((op & (1u << 11)) == 0)
        {
            bool first = true;
            for (uint bits = list; bits != 0; bits &= bits - 1)
            {
                BusWrite32(address & ~3u, _r[BitOperations.TrailingZeroCount(bits)], access);
                access = Access.Sequential;
                address += 4;
                if (first)
                {
                    first = false;
                    _r[rb] = final;
                }
            }
        }
        else
        {
            _r[rb] = final;
            for (uint bits = list; bits != 0; bits &= bits - 1)
            {
                _r[BitOperations.TrailingZeroCount(bits)] = BusRead32(address & ~3u, access);
                access = Access.Sequential;
                address += 4;
            }
            BusIdle(1);
        }
    }

    // Format 16: B<cond> with a signed 8-bit halfword offset.
    private void ThumbConditionalBranch(uint op)
    {
        if (((s_conditions[(op >> 8) & 0xF] >> (int)(_cpsr >> 28)) & 1) != 0)
            Branch(_r[15] + (uint)((int)(sbyte)op << 1), true);
    }

    // Format 19, second half: PC = LR + (offset << 1), LR = the next instruction | 1.
    private void ThumbBranchLinkLow(uint op)
    {
        uint target = _r[14] + ((op & 0x7FF) << 1);
        _r[14] = (_r[15] - 2) | 1;
        Branch(target, true);
    }
}
