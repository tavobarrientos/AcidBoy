using System.Numerics;

namespace AcidBoy.GBA;

// The ARM instruction set (GBATEK "ARM Instruction Set"). The table is indexed by opcode bits 27-20 and 7-4.
// Handlers run with R15 = the instruction's address + 8 and the next fetch already done.
public sealed unsafe partial class Arm7Tdmi
{
    // Function pointers to static methods: one indirect call per instruction, with no delegate or closure.
    private static readonly delegate*<Arm7Tdmi, uint, void>[] s_arm = BuildArmTable();

    private static delegate*<Arm7Tdmi, uint, void>[] BuildArmTable()
    {
        var table = new delegate*<Arm7Tdmi, uint, void>[4096];
        for (int i = 0; i < table.Length; i++) table[i] = DecodeArm(i >> 4, i & 0xF);
        return table;
    }

    /// <summary>Picks the handler for opcode bits 27-20 (<paramref name="hi"/>) and 7-4 (<paramref name="lo"/>).</summary>
    private static delegate*<Arm7Tdmi, uint, void> DecodeArm(int hi, int lo)
    {
        switch (hi >> 5)
        {
            case 0:
                if (hi == 0x12 && lo == 0x1) return &OpArmBranchExchange;
                if (lo == 0x9)
                {
                    if ((hi & 0xFC) == 0x00) return &OpArmMultiply;
                    if ((hi & 0xF8) == 0x08) return &OpArmMultiplyLong;
                    if ((hi & 0xFB) == 0x10) return &OpArmSwap;
                    return &OpUndefined;
                }
                if ((lo & 0x9) == 0x9) return &OpArmHalfwordTransfer;
                if ((hi & 0x19) == 0x10)
                {
                    // TST/TEQ/CMP/CMN without S: the PSR transfer space.
                    if (lo == 0 && (hi & 0xFB) == 0x10) return &OpArmMrs;
                    if (lo == 0 && (hi & 0xFB) == 0x12) return &OpArmMsrRegister;
                    return &OpUndefined;
                }
                return (lo & 1) == 0 ? &OpArmDataShiftImmediate : &OpArmDataShiftRegister;
            case 1:
                if ((hi & 0x19) == 0x10)
                {
                    if ((hi & 0xFB) == 0x32) return &OpArmMsrImmediate;
                    return &OpUndefined;
                }
                return &OpArmDataImmediate;
            case 2:
                return &OpArmSingleTransfer;
            case 3:
                return (lo & 1) != 0 ? &OpUndefined : &OpArmSingleTransfer;
            case 4:
                return &OpArmBlockTransfer;
            case 5:
                return &OpArmBranch;
            case 6:
                // Coprocessor data transfers: the GBA has no coprocessor, so they are undefined.
                return &OpUndefined;
            default:
                return (hi & 0x10) != 0 ? &OpArmSoftwareInterrupt : &OpUndefined;
        }
    }

    private static void OpUndefined(Arm7Tdmi c, uint op) => c.UndefinedInstruction();
    private static void OpArmBranchExchange(Arm7Tdmi c, uint op) => c.ArmBranchExchange(op);
    private static void OpArmMultiply(Arm7Tdmi c, uint op) => c.ArmMultiply(op);
    private static void OpArmMultiplyLong(Arm7Tdmi c, uint op) => c.ArmMultiplyLong(op);
    private static void OpArmSwap(Arm7Tdmi c, uint op) => c.ArmSwap(op);
    private static void OpArmHalfwordTransfer(Arm7Tdmi c, uint op) => c.ArmHalfwordTransfer(op);
    private static void OpArmMrs(Arm7Tdmi c, uint op) => c.ArmMrs(op);
    private static void OpArmMsrRegister(Arm7Tdmi c, uint op) => c.ArmMsr(op, c._r[op & 0xF]);
    private static void OpArmMsrImmediate(Arm7Tdmi c, uint op) =>
        c.ArmMsr(op, BitOperations.RotateRight(op & 0xFF, (int)((op >> 7) & 0x1E)));
    private static void OpArmDataShiftImmediate(Arm7Tdmi c, uint op) => c.ArmDataShiftImmediate(op);
    private static void OpArmDataShiftRegister(Arm7Tdmi c, uint op) => c.ArmDataShiftRegister(op);
    private static void OpArmDataImmediate(Arm7Tdmi c, uint op) => c.ArmDataImmediate(op);
    private static void OpArmSingleTransfer(Arm7Tdmi c, uint op) => c.ArmSingleTransfer(op);
    private static void OpArmBlockTransfer(Arm7Tdmi c, uint op) => c.ArmBlockTransfer(op);
    private static void OpArmBranch(Arm7Tdmi c, uint op) => c.ArmBranch(op);
    private static void OpArmSoftwareInterrupt(Arm7Tdmi c, uint op) =>
        c.SoftwareInterrupt((int)((op >> 16) & 0xFF), c._r[15] - 4);

    // --- Data processing -------------------------------------------------------------------------------------

    private void ArmDataImmediate(uint op)
    {
        int rotate = (int)((op >> 7) & 0x1E);
        uint value = BitOperations.RotateRight(op & 0xFF, rotate);
        uint carry = rotate == 0 ? CarryBit : value >> 31;
        ArmDataProcessing(op, _r[(op >> 16) & 0xF], value, carry);
    }

    private void ArmDataShiftImmediate(uint op)
    {
        uint carry = CarryBit;
        uint value = ShiftByImmediate((op >> 5) & 3, _r[op & 0xF], (int)((op >> 7) & 0x1F), ref carry);
        ArmDataProcessing(op, _r[(op >> 16) & 0xF], value, carry);
    }

    private void ArmDataShiftRegister(uint op)
    {
        // The shift amount is read in an extra internal cycle, by which time PC has moved on: PC reads as + 12.
        BusIdle(1);
        _fetchAccess = CodeN;
        uint rm = op & 0xF, rn = (op >> 16) & 0xF;
        uint m = rm == 15 ? _r[15] + 4 : _r[rm];
        uint n = rn == 15 ? _r[15] + 4 : _r[rn];
        uint carry = CarryBit;
        uint value = ShiftByRegister((op >> 5) & 3, m, (int)(_r[(op >> 8) & 0xF] & 0xFF), ref carry);
        ArmDataProcessing(op, n, value, carry);
    }

    private void ArmDataProcessing(uint op, uint n, uint m, uint carry)
    {
        int rd = (int)((op >> 12) & 0xF);
        bool s = (op & (1u << 20)) != 0;
        bool logicalFlags = s;
        uint result;
        switch ((op >> 21) & 0xF)
        {
            case 0x0: result = n & m; break;
            case 0x1: result = n ^ m; break;
            case 0x2: result = Subtract(n, m, s); logicalFlags = false; break;
            case 0x3: result = Subtract(m, n, s); logicalFlags = false; break;
            case 0x4: result = Add(n, m, s); logicalFlags = false; break;
            case 0x5: result = AddWithCarry(n, m, s); logicalFlags = false; break;
            case 0x6: result = SubtractWithCarry(n, m, s); logicalFlags = false; break;
            case 0x7: result = SubtractWithCarry(m, n, s); logicalFlags = false; break;
            case 0x8: SetNZC(n & m, carry); ArmTestDone(rd); return;
            case 0x9: SetNZC(n ^ m, carry); ArmTestDone(rd); return;
            case 0xA: Subtract(n, m, true); ArmTestDone(rd); return;
            case 0xB: Add(n, m, true); ArmTestDone(rd); return;
            case 0xC: result = n | m; break;
            case 0xD: result = m; break;
            case 0xE: result = n & ~m; break;
            default: result = ~m; break;
        }

        if (rd != 15)
        {
            if (logicalFlags) SetNZC(result, carry);
            _r[rd] = result;
            return;
        }

        // Rd = PC: with S, CPSR = SPSR (the exception return), then the jump in the restored state. User and
        // System have no SPSR: there S sets the flags as usual.
        if (s)
        {
            if (s_bankOfMode[_cpsr & 0x1F] != BankUser) RestoreCpsr();
            else if (logicalFlags) SetNZC(result, carry);
        }
        Branch(result, (_cpsr & FlagT) != 0);
    }

    /// <summary>TST/TEQ/CMP/CMN with Rd = PC (the ARMv2 "P" forms) also copy SPSR to CPSR.</summary>
    private void ArmTestDone(int rd)
    {
        if (rd == 15) RestoreCpsr();
    }

    // --- Multiply --------------------------------------------------------------------------------------------

    private void ArmMultiply(uint op)
    {
        uint rs = ReadLate((op >> 8) & 0xF);
        uint result = ReadLate(op & 0xF) * rs;
        int cycles = MultiplyCycles(rs, true);
        if ((op & (1u << 21)) != 0)
        {
            result += ReadLate((op >> 12) & 0xF);
            cycles++;
        }
        BusIdle(cycles);
        _fetchAccess = CodeN;
        if ((op & (1u << 20)) != 0) SetNZ(result);
        WriteRegister((int)((op >> 16) & 0xF), result);
    }

    private void ArmMultiplyLong(uint op)
    {
        bool signed = (op & (1u << 22)) != 0, accumulate = (op & (1u << 21)) != 0;
        uint rm = ReadLate(op & 0xF), rs = ReadLate((op >> 8) & 0xF);
        int lo = (int)((op >> 12) & 0xF), hi = (int)((op >> 16) & 0xF);
        ulong result = signed ? (ulong)((long)(int)rm * (int)rs) : (ulong)rm * rs;
        int cycles = MultiplyCycles(rs, signed) + 1;
        if (accumulate)
        {
            result += ((ulong)ReadLate((uint)hi) << 32) | ReadLate((uint)lo);
            cycles++;
        }
        BusIdle(cycles);
        _fetchAccess = CodeN;
        if ((op & (1u << 20)) != 0)
            _cpsr = (_cpsr & ~(FlagN | FlagZ)) | ((uint)(result >> 32) & FlagN) | (result == 0 ? FlagZ : 0);
        // RdHi is written last, so it wins when both name the same register (and PC refills once).
        if (lo != hi) WriteRegister(lo, (uint)result);
        WriteRegister(hi, (uint)(result >> 32));
    }

    // --- Loads and stores ------------------------------------------------------------------------------------

    /// <summary>LDR/STR/LDRB/STRB. Unaligned word loads rotate; PC stores as + 12; the load wins over write-back.</summary>
    private void ArmSingleTransfer(uint op)
    {
        int rn = (int)((op >> 16) & 0xF), rd = (int)((op >> 12) & 0xF);
        uint offset;
        if ((op & (1u << 25)) == 0) offset = op & 0xFFF;
        else
        {
            uint carry = CarryBit;
            offset = ShiftByImmediate((op >> 5) & 3, _r[op & 0xF], (int)((op >> 7) & 0x1F), ref carry);
        }

        uint baseAddress = _r[rn];
        uint offsetAddress = (op & (1u << 23)) != 0 ? baseAddress + offset : baseAddress - offset;
        bool preIndex = (op & (1u << 24)) != 0;
        uint address = preIndex ? offsetAddress : baseAddress;
        bool writeBack = (!preIndex || (op & (1u << 21)) != 0) && rn != 15;
        bool byteAccess = (op & (1u << 22)) != 0;
        _fetchAccess = CodeN;

        if ((op & (1u << 20)) != 0)
        {
            uint value = byteAccess
                ? BusRead8(address, Access.NonSequential)
                : ReadWordRotated(address, Access.NonSequential);
            if (writeBack) _r[rn] = offsetAddress;
            BusIdle(1);
            if (rd == 15) Branch(value, false);
            else _r[rd] = value;
        }
        else
        {
            uint value = rd == 15 ? _r[15] + 4 : _r[rd];
            if (byteAccess) BusWrite8(address, (byte)value, Access.NonSequential);
            else BusWrite32(address, value, Access.NonSequential);
            if (writeBack) _r[rn] = offsetAddress;
        }
    }

    /// <summary>LDRH/STRH/LDRSB/LDRSH (GBATEK "ARM Opcodes: Memory: Halfword, Doubleword, and Signed Data Transfer").</summary>
    private void ArmHalfwordTransfer(uint op)
    {
        int rn = (int)((op >> 16) & 0xF), rd = (int)((op >> 12) & 0xF);
        uint offset = (op & (1u << 22)) != 0 ? ((op >> 4) & 0xF0) | (op & 0xF) : _r[op & 0xF];
        uint baseAddress = _r[rn];
        uint offsetAddress = (op & (1u << 23)) != 0 ? baseAddress + offset : baseAddress - offset;
        bool preIndex = (op & (1u << 24)) != 0;
        uint address = preIndex ? offsetAddress : baseAddress;
        bool writeBack = (!preIndex || (op & (1u << 21)) != 0) && rn != 15;
        uint kind = (op >> 5) & 3;
        _fetchAccess = CodeN;

        if ((op & (1u << 20)) != 0)
        {
            uint value = kind switch
            {
                1 => ReadHalfRotated(address),
                2 => (uint)(sbyte)BusRead8(address, Access.NonSequential),
                _ => ReadHalfSigned(address),
            };
            if (writeBack) _r[rn] = offsetAddress;
            BusIdle(1);
            if (rd == 15) Branch(value, false);
            else _r[rd] = value;
        }
        else
        {
            // Kinds 2 and 3 are LDRD/STRD on ARMv5; ARMv4 does no transfer for them.
            if (kind == 1)
            {
                uint value = rd == 15 ? _r[15] + 4 : _r[rd];
                BusWrite16(address, (ushort)value, Access.NonSequential);
            }
            if (writeBack) _r[rn] = offsetAddress;
        }
    }

    /// <summary>
    /// LDM/STM. An empty list transfers R15 and moves the base by 0x40. STM stores the old base only when it is
    /// the lowest register in the list (write-back happens after the first transfer); LDM's loaded base wins.
    /// S without PC (or STM with S) transfers the User bank; LDM with S and PC restores CPSR from SPSR.
    /// </summary>
    private void ArmBlockTransfer(uint op)
    {
        int rn = (int)((op >> 16) & 0xF);
        uint list = op & 0xFFFF;
        bool preIndex = (op & (1u << 24)) != 0, up = (op & (1u << 23)) != 0;
        bool s = (op & (1u << 22)) != 0, writeBack = (op & (1u << 21)) != 0 && rn != 15;
        bool load = (op & (1u << 20)) != 0;

        uint size;
        if (list == 0)
        {
            list = 0x8000;
            size = 0x40;
        }
        else size = (uint)BitOperations.PopCount(list) * 4;

        uint baseAddress = _r[rn];
        uint address, final;
        if (up)
        {
            final = baseAddress + size;
            address = preIndex ? baseAddress + 4 : baseAddress;
        }
        else
        {
            final = baseAddress - size;
            address = preIndex ? final : final + 4;
        }

        bool userBank = s && (!load || (list & 0x8000) == 0) && s_bankOfMode[_cpsr & 0x1F] != BankUser;
        Access access = Access.NonSequential;
        _fetchAccess = CodeN;

        if (load)
        {
            if (writeBack) _r[rn] = final;
            uint pc = 0;
            for (uint bits = list; bits != 0; bits &= bits - 1)
            {
                int reg = BitOperations.TrailingZeroCount(bits);
                uint value = BusRead32(address & ~3u, access);
                access = Access.Sequential;
                address += 4;
                if (reg == 15) pc = value;
                else if (userBank) SetBankedRegister(CpuMode.User, reg, value);
                else _r[reg] = value;
            }
            BusIdle(1);
            if ((list & 0x8000) != 0)
            {
                if (s) RestoreCpsr();
                Branch(pc, (_cpsr & FlagT) != 0);
            }
        }
        else
        {
            bool first = true;
            for (uint bits = list; bits != 0; bits &= bits - 1)
            {
                int reg = BitOperations.TrailingZeroCount(bits);
                uint value = reg == 15 ? _r[15] + 4 : userBank ? GetBankedRegister(CpuMode.User, reg) : _r[reg];
                BusWrite32(address & ~3u, value, access);
                access = Access.Sequential;
                address += 4;
                if (first)
                {
                    first = false;
                    if (writeBack) _r[rn] = final;
                }
            }
        }
    }

    /// <summary>SWP/SWPB: read, then write Rm, then Rd = the old value.</summary>
    private void ArmSwap(uint op)
    {
        uint address = ReadLate((op >> 16) & 0xF), source = ReadLate(op & 0xF);
        uint value;
        if ((op & (1u << 22)) != 0)
        {
            value = BusRead8(address, Access.NonSequential);
            BusWrite8(address, (byte)source, Access.NonSequential);
        }
        else
        {
            value = ReadWordRotated(address, Access.NonSequential);
            BusWrite32(address & ~3u, source, Access.NonSequential);
        }
        BusIdle(1);
        _fetchAccess = CodeN;
        WriteRegister((int)((op >> 12) & 0xF), value);
    }

    // --- PSR transfers ---------------------------------------------------------------------------------------

    private void ArmMrs(uint op)
    {
        // SPSR in User/System has no register: read CPSR.
        int bank = s_bankOfMode[_cpsr & 0x1F];
        _r[(op >> 12) & 0xF] = (op & (1u << 22)) != 0 && bank != BankUser ? _spsr[bank] : _cpsr;
    }

    /// <summary>
    /// MSR by field mask (f, s, x, c). User mode writes only the flags. Writing T switches the decoding state as on
    /// hardware (GBATEK: not to be relied on; use BX).
    /// </summary>
    private void ArmMsr(uint op, uint value)
    {
        uint mask = 0;
        if ((op & (1u << 19)) != 0) mask |= 0xFF000000;
        if ((op & (1u << 18)) != 0) mask |= 0x00FF0000;
        if ((op & (1u << 17)) != 0) mask |= 0x0000FF00;
        if ((op & (1u << 16)) != 0) mask |= 0x000000FF;
        int bank = s_bankOfMode[_cpsr & 0x1F];

        if ((op & (1u << 22)) != 0)
        {
            if (bank != BankUser) _spsr[bank] = (_spsr[bank] & ~mask) | (value & mask);
            return;
        }

        if ((CpuMode)(_cpsr & 0x1F) == CpuMode.User) mask &= 0xFF000000;
        // Mode bit 4 always reads as set on the ARM7TDMI (there are no 26-bit modes).
        Cpsr = (_cpsr & ~mask) | (value & mask) | 0x10;
    }

    // --- Branches --------------------------------------------------------------------------------------------

    private void ArmBranch(uint op)
    {
        if ((op & (1u << 24)) != 0) _r[14] = _r[15] - 4;
        Branch(_r[15] + (uint)(((int)(op << 8)) >> 6), false);
    }

    private void ArmBranchExchange(uint op)
    {
        uint target = _r[op & 0xF];
        Branch(target, (target & 1) != 0);
    }

    /// <summary>
    /// A register read after the instruction's first internal cycle (multiplies, SWP): PC has moved on and reads
    /// as + 12. Only unusual code uses PC there.
    /// </summary>
    private uint ReadLate(uint register) => register == 15 ? _r[15] + 4 : _r[register];

    /// <summary>Writes a result register; R15 (unpredictable for most of these instructions) jumps.</summary>
    private void WriteRegister(int register, uint value)
    {
        if (register == 15) Branch(value, (_cpsr & FlagT) != 0);
        else _r[register] = value;
    }

    // --- Memory helpers (shared with Thumb) ------------------------------------------------------------------

    /// <summary>A word load: the aligned word rotated right by 8 per misaligned byte.</summary>
    private uint ReadWordRotated(uint address, Access access) =>
        BitOperations.RotateRight(BusRead32(address & ~3u, access), (int)(address & 3) * 8);

    /// <summary>LDRH: a misaligned halfword load reads the aligned halfword rotated right by 8.</summary>
    private uint ReadHalfRotated(uint address) =>
        BitOperations.RotateRight(BusRead16(address & ~1u, Access.NonSequential), (int)(address & 1) * 8);

    /// <summary>LDRSH: on an odd address it loads the byte sign-extended, as LDRSB.</summary>
    private uint ReadHalfSigned(uint address) =>
        (address & 1) != 0
            ? (uint)(sbyte)BusRead8(address, Access.NonSequential)
            : (uint)(short)BusRead16(address, Access.NonSequential);
}
