using System.Numerics;

namespace AcidBoy.GBA;

// The barrel shifter, the flag helpers and multiply timing, shared by ARM and Thumb
// (GBATEK "ARM Opcodes: Data Processing (ALU)" and "ARM Opcodes: Multiply and Multiply-Accumulate").
public sealed partial class Arm7Tdmi
{
    /// <summary>Per condition code, bit n set when flags NZCV = n pass it. NV (0xF) never passes on ARMv4.</summary>
    private static readonly ushort[] s_conditions = BuildConditionTable();

    private uint CarryBit => (_cpsr >> 29) & 1;

    /// <summary>
    /// Shift by an immediate amount: LSL #0 keeps the value and carry, LSR/ASR #0 mean #32, ROR #0 is RRX.
    /// <paramref name="carry"/> comes in as CPSR.C and leaves as the shifter's carry out.
    /// </summary>
    private static uint ShiftByImmediate(uint type, uint value, int amount, ref uint carry)
    {
        switch (type)
        {
            case 0:
                if (amount == 0) return value;
                carry = (value >> (32 - amount)) & 1;
                return value << amount;
            case 1:
                if (amount == 0)
                {
                    carry = value >> 31;
                    return 0;
                }
                carry = (value >> (amount - 1)) & 1;
                return value >> amount;
            case 2:
                if (amount == 0)
                {
                    carry = value >> 31;
                    return (uint)((int)value >> 31);
                }
                carry = (value >> (amount - 1)) & 1;
                return (uint)((int)value >> amount);
            default:
                if (amount == 0)
                {
                    uint rrx = (carry << 31) | (value >> 1);
                    carry = value & 1;
                    return rrx;
                }
                carry = (value >> (amount - 1)) & 1;
                return BitOperations.RotateRight(value, amount);
        }
    }

    /// <summary>Shift by a register's low byte: 0 changes nothing, 32 and more follow the ARM rules.</summary>
    private static uint ShiftByRegister(uint type, uint value, int amount, ref uint carry)
    {
        if (amount == 0) return value;
        switch (type)
        {
            case 0:
                if (amount < 32)
                {
                    carry = (value >> (32 - amount)) & 1;
                    return value << amount;
                }
                carry = amount == 32 ? value & 1 : 0;
                return 0;
            case 1:
                if (amount < 32)
                {
                    carry = (value >> (amount - 1)) & 1;
                    return value >> amount;
                }
                carry = amount == 32 ? value >> 31 : 0;
                return 0;
            case 2:
                if (amount < 32)
                {
                    carry = (value >> (amount - 1)) & 1;
                    return (uint)((int)value >> amount);
                }
                carry = value >> 31;
                return (uint)((int)value >> 31);
            default:
                amount &= 31;
                if (amount == 0)
                {
                    carry = value >> 31;
                    return value;
                }
                carry = (value >> (amount - 1)) & 1;
                return BitOperations.RotateRight(value, amount);
        }
    }

    private void SetNZ(uint result) =>
        _cpsr = (_cpsr & ~(FlagN | FlagZ)) | (result & FlagN) | (result == 0 ? FlagZ : 0);

    private void SetNZC(uint result, uint carry) =>
        _cpsr = (_cpsr & ~(FlagN | FlagZ | FlagC)) | (result & FlagN) | (result == 0 ? FlagZ : 0) | (carry << 29);

    private void SetNZCV(uint result, uint carry, uint overflow) =>
        _cpsr = (_cpsr & 0x0FFFFFFF) | (result & FlagN) | (result == 0 ? FlagZ : 0) | (carry << 29) | (overflow << 28);

    private uint Add(uint a, uint b, bool setFlags)
    {
        uint result = a + b;
        if (setFlags) SetNZCV(result, result < a ? 1u : 0u, (~(a ^ b) & (a ^ result)) >> 31);
        return result;
    }

    private uint AddWithCarry(uint a, uint b, bool setFlags)
    {
        ulong wide = (ulong)a + b + CarryBit;
        uint result = (uint)wide;
        if (setFlags) SetNZCV(result, (uint)(wide >> 32), (~(a ^ b) & (a ^ result)) >> 31);
        return result;
    }

    private uint Subtract(uint a, uint b, bool setFlags)
    {
        uint result = a - b;
        if (setFlags) SetNZCV(result, a >= b ? 1u : 0u, ((a ^ b) & (a ^ result)) >> 31);
        return result;
    }

    private uint SubtractWithCarry(uint a, uint b, bool setFlags)
    {
        uint borrow = CarryBit ^ 1;
        uint result = a - b - borrow;
        if (setFlags) SetNZCV(result, a >= (ulong)b + borrow ? 1u : 0u, ((a ^ b) & (a ^ result)) >> 31);
        return result;
    }

    /// <summary>
    /// Internal cycles of a multiply by <paramref name="multiplier"/>: 1 to 4, by how many of its upper bytes are
    /// all zero (or all one when <paramref name="signedEarlyOut"/>: MUL, MLA, SMULL, SMLAL).
    /// </summary>
    private static int MultiplyCycles(uint multiplier, bool signedEarlyOut)
    {
        if (signedEarlyOut && (int)multiplier < 0) multiplier = ~multiplier;
        if ((multiplier & 0xFFFFFF00) == 0) return 1;
        if ((multiplier & 0xFFFF0000) == 0) return 2;
        if ((multiplier & 0xFF000000) == 0) return 3;
        return 4;
    }

    private static ushort[] BuildConditionTable()
    {
        var table = new ushort[16];
        for (int cond = 0; cond < 16; cond++)
        {
            for (int flags = 0; flags < 16; flags++)
            {
                bool n = (flags & 8) != 0, z = (flags & 4) != 0, c = (flags & 2) != 0, v = (flags & 1) != 0;
                bool pass = cond switch
                {
                    0x0 => z,
                    0x1 => !z,
                    0x2 => c,
                    0x3 => !c,
                    0x4 => n,
                    0x5 => !n,
                    0x6 => v,
                    0x7 => !v,
                    0x8 => c && !z,
                    0x9 => !c || z,
                    0xA => n == v,
                    0xB => n != v,
                    0xC => !z && n == v,
                    0xD => z || n != v,
                    0xE => true,
                    _ => false,
                };
                if (pass) table[cond] |= (ushort)(1 << flags);
            }
        }
        return table;
    }
}
