using System.Numerics;
using AcidBoy.Core;
using AcidBoy.GB.Hardware;

namespace AcidBoy.GB;

/// <summary>
/// Sharp SM83 CPU core. Every memory access and internal delay advances the rest of the system
/// by one machine cycle through <see cref="Bus.Tick"/>, so instruction timings are accurate at
/// M-cycle granularity.
/// </summary>
public sealed class Cpu
{
    private const byte FlagZ = 0x80;
    private const byte FlagN = 0x40;
    private const byte FlagH = 0x20;
    private const byte FlagC = 0x10;

    private readonly Bus _bus;

    public byte A, F, B, C, D, E, H, L;
    public ushort SP, PC;

    public bool Ime { get; private set; }
    public bool Halted { get; private set; }
    public bool Stopped { get; private set; }

    /// <summary>True after executing an illegal opcode; the real CPU locks up until reset.</summary>
    public bool Locked { get; private set; }

    private int _eiDelay;
    private bool _haltBug;

    public Cpu(Bus bus) => _bus = bus;

    internal void Save(StateWriter w)
    {
        w.BeginChunk("CPU ", 1);
        w.Write(A); w.Write(F); w.Write(B); w.Write(C); w.Write(D); w.Write(E); w.Write(H); w.Write(L);
        w.Write(SP);
        w.Write(PC);
        w.Write(Ime);
        w.Write(Halted);
        w.Write(Stopped);
        w.Write(Locked);
        w.Write(_eiDelay);
        w.Write(_haltBug);
        w.EndChunk();
    }

    internal void Load(StateReader r)
    {
        r.OpenChunk("CPU ", 1);
        A = r.ReadByte(); F = r.ReadByte(); B = r.ReadByte(); C = r.ReadByte();
        D = r.ReadByte(); E = r.ReadByte(); H = r.ReadByte(); L = r.ReadByte();
        SP = r.ReadUInt16();
        PC = r.ReadUInt16();
        Ime = r.ReadBool();
        Halted = r.ReadBool();
        Stopped = r.ReadBool();
        Locked = r.ReadBool();
        _eiDelay = r.ReadInt32();
        _haltBug = r.ReadBool();
        r.EndChunk();
    }

    public ushort AF
    {
        get => (ushort)((A << 8) | F);
        set { A = (byte)(value >> 8); F = (byte)(value & 0xF0); }
    }

    public ushort BC
    {
        get => (ushort)((B << 8) | C);
        set { B = (byte)(value >> 8); C = (byte)value; }
    }

    public ushort DE
    {
        get => (ushort)((D << 8) | E);
        set { D = (byte)(value >> 8); E = (byte)value; }
    }

    public ushort HL
    {
        get => (ushort)((H << 8) | L);
        set { H = (byte)(value >> 8); L = (byte)value; }
    }

    internal void InitializePostBoot(CpuRegisters registers)
    {
        AF = registers.AF;
        BC = registers.BC;
        DE = registers.DE;
        HL = registers.HL;
        SP = registers.SP;
        PC = registers.PC;
    }

    /// <summary>Executes one instruction (or services one interrupt / idles one cycle while halted).</summary>
    public void Step()
    {
        if (Locked)
        {
            _bus.Tick();
            return;
        }

        if (Stopped)
        {
            if (!_bus.Joypad.AnyPressed)
            {
                _bus.Tick();
                return;
            }
            Stopped = false;
        }

        int pending = _bus.Interrupts.Pending;
        if (Halted)
        {
            if (pending == 0)
            {
                _bus.Tick();
                return;
            }
            Halted = false;
        }

        if (Ime && pending != 0)
        {
            ServiceInterrupt();
            return;
        }

        Execute(FetchOpcode());

        // EI takes effect after the instruction following it.
        if (_eiDelay > 0 && --_eiDelay == 0)
            Ime = true;
    }

    private void ServiceInterrupt()
    {
        Ime = false;
        Idle();
        Idle();
        Write(--SP, (byte)(PC >> 8));
        // The vector is chosen after the high byte push (which may overwrite IE at 0xFFFF).
        int pending = _bus.Interrupts.Pending;
        Write(--SP, (byte)PC);

        if (pending == 0)
        {
            PC = 0x0000;
        }
        else
        {
            int bit = BitOperations.TrailingZeroCount(pending);
            _bus.Interrupts.Clear(bit);
            PC = (ushort)(0x40 + bit * 8);
        }
        Idle();
    }

    // ------------------------------------------------------------------ bus helpers

    private byte Read(ushort address)
    {
        _bus.Tick();
        return _bus.Read(address);
    }

    private void Write(ushort address, byte value)
    {
        _bus.Tick();
        _bus.Write(address, value);
    }

    private void Idle() => _bus.Tick();

    private byte FetchOpcode()
    {
        byte opcode = Read(PC);
        if (_haltBug) _haltBug = false; // HALT bug: PC fails to increment once
        else PC++;
        return opcode;
    }

    private byte Imm8() => Read(PC++);

    private ushort Imm16()
    {
        byte lo = Imm8();
        byte hi = Imm8();
        return (ushort)((hi << 8) | lo);
    }

    private void Push(ushort value)
    {
        Idle();
        Write(--SP, (byte)(value >> 8));
        Write(--SP, (byte)value);
    }

    private ushort Pop()
    {
        byte lo = Read(SP++);
        byte hi = Read(SP++);
        return (ushort)((hi << 8) | lo);
    }

    // ------------------------------------------------------------------ register helpers

    private byte GetR(int index) => index switch
    {
        0 => B, 1 => C, 2 => D, 3 => E, 4 => H, 5 => L, 6 => Read(HL), _ => A,
    };

    private void SetR(int index, byte value)
    {
        switch (index)
        {
            case 0: B = value; break;
            case 1: C = value; break;
            case 2: D = value; break;
            case 3: E = value; break;
            case 4: H = value; break;
            case 5: L = value; break;
            case 6: Write(HL, value); break;
            default: A = value; break;
        }
    }

    private bool Condition(int opcode) => ((opcode >> 3) & 3) switch
    {
        0 => (F & FlagZ) == 0,
        1 => (F & FlagZ) != 0,
        2 => (F & FlagC) == 0,
        _ => (F & FlagC) != 0,
    };

    private void SetFlags(bool z, bool n, bool h, bool c) =>
        F = (byte)((z ? FlagZ : 0) | (n ? FlagN : 0) | (h ? FlagH : 0) | (c ? FlagC : 0));

    private bool Carry => (F & FlagC) != 0;

    // ------------------------------------------------------------------ execution

    private void Execute(byte op)
    {
        switch (op)
        {
            case 0x00: break; // NOP

            // 16-bit loads
            case 0x01: BC = Imm16(); break;
            case 0x11: DE = Imm16(); break;
            case 0x21: HL = Imm16(); break;
            case 0x31: SP = Imm16(); break;

            case 0x02: Write(BC, A); break;
            case 0x12: Write(DE, A); break;
            case 0x22: Write(HL, A); HL++; break;
            case 0x32: Write(HL, A); HL--; break;
            case 0x0A: A = Read(BC); break;
            case 0x1A: A = Read(DE); break;
            case 0x2A: A = Read(HL); HL++; break;
            case 0x3A: A = Read(HL); HL--; break;

            // 16-bit inc/dec
            case 0x03: BC++; Idle(); break;
            case 0x13: DE++; Idle(); break;
            case 0x23: HL++; Idle(); break;
            case 0x33: SP++; Idle(); break;
            case 0x0B: BC--; Idle(); break;
            case 0x1B: DE--; Idle(); break;
            case 0x2B: HL--; Idle(); break;
            case 0x3B: SP--; Idle(); break;

            // 8-bit inc/dec/load immediate
            case 0x04: case 0x0C: case 0x14: case 0x1C: case 0x24: case 0x2C: case 0x34: case 0x3C:
            {
                int r = op >> 3;
                SetR(r, Inc(GetR(r)));
                break;
            }
            case 0x05: case 0x0D: case 0x15: case 0x1D: case 0x25: case 0x2D: case 0x35: case 0x3D:
            {
                int r = op >> 3;
                SetR(r, Dec(GetR(r)));
                break;
            }
            case 0x06: case 0x0E: case 0x16: case 0x1E: case 0x26: case 0x2E: case 0x36: case 0x3E:
                SetR(op >> 3, Imm8());
                break;

            // Accumulator rotates
            case 0x07: A = (byte)((A << 1) | (A >> 7)); SetFlags(false, false, false, (A & 1) != 0); break;
            case 0x0F: SetFlags(false, false, false, (A & 1) != 0); A = (byte)((A >> 1) | (A << 7)); break;
            case 0x17:
            {
                bool carry = (A & 0x80) != 0;
                A = (byte)((A << 1) | (Carry ? 1 : 0));
                SetFlags(false, false, false, carry);
                break;
            }
            case 0x1F:
            {
                bool carry = (A & 1) != 0;
                A = (byte)((A >> 1) | (Carry ? 0x80 : 0));
                SetFlags(false, false, false, carry);
                break;
            }

            case 0x08:
            {
                ushort address = Imm16();
                Write(address, (byte)SP);
                Write((ushort)(address + 1), (byte)(SP >> 8));
                break;
            }

            case 0x09: AddHl(BC); break;
            case 0x19: AddHl(DE); break;
            case 0x29: AddHl(HL); break;
            case 0x39: AddHl(SP); break;

            case 0x10: Stop(); break;

            // Relative jumps
            case 0x18: JumpRelative(true); break;
            case 0x20: case 0x28: case 0x30: case 0x38: JumpRelative(Condition(op)); break;

            case 0x27: Daa(); break;
            case 0x2F: A = (byte)~A; F = (byte)(F | FlagN | FlagH); break;
            case 0x37: F = (byte)((F & FlagZ) | FlagC); break;
            case 0x3F: F = (byte)((F & FlagZ) | (Carry ? 0 : FlagC)); break;

            case 0x76: Halt(); break;

            // LD r, r'
            case >= 0x40 and <= 0x7F:
                SetR((op >> 3) & 7, GetR(op & 7));
                break;

            // ALU A, r
            case >= 0x80 and <= 0xBF:
                Alu((op >> 3) & 7, GetR(op & 7));
                break;

            // ALU A, d8
            case 0xC6: case 0xCE: case 0xD6: case 0xDE: case 0xE6: case 0xEE: case 0xF6: case 0xFE:
                Alu((op >> 3) & 7, Imm8());
                break;

            // Returns
            case 0xC0: case 0xC8: case 0xD0: case 0xD8:
                Idle();
                if (Condition(op))
                {
                    PC = Pop();
                    Idle();
                }
                break;
            case 0xC9: PC = Pop(); Idle(); break;
            case 0xD9: PC = Pop(); Idle(); Ime = true; _eiDelay = 0; break;

            // Stack
            case 0xC1: BC = Pop(); break;
            case 0xD1: DE = Pop(); break;
            case 0xE1: HL = Pop(); break;
            case 0xF1: AF = Pop(); break;
            case 0xC5: Push(BC); break;
            case 0xD5: Push(DE); break;
            case 0xE5: Push(HL); break;
            case 0xF5: Push(AF); break;

            // Absolute jumps
            case 0xC3: PC = Imm16(); Idle(); break;
            case 0xC2: case 0xCA: case 0xD2: case 0xDA:
            {
                ushort target = Imm16();
                if (Condition(op))
                {
                    Idle();
                    PC = target;
                }
                break;
            }
            case 0xE9: PC = HL; break;

            // Calls
            case 0xCD:
            {
                ushort target = Imm16();
                Push(PC);
                PC = target;
                break;
            }
            case 0xC4: case 0xCC: case 0xD4: case 0xDC:
            {
                ushort target = Imm16();
                if (Condition(op))
                {
                    Push(PC);
                    PC = target;
                }
                break;
            }

            case 0xC7: case 0xCF: case 0xD7: case 0xDF: case 0xE7: case 0xEF: case 0xF7: case 0xFF:
                Push(PC);
                PC = (ushort)(op & 0x38);
                break;

            case 0xCB: ExecuteCb(Imm8()); break;

            // High-page loads
            case 0xE0: Write((ushort)(0xFF00 | Imm8()), A); break;
            case 0xF0: A = Read((ushort)(0xFF00 | Imm8())); break;
            case 0xE2: Write((ushort)(0xFF00 | C), A); break;
            case 0xF2: A = Read((ushort)(0xFF00 | C)); break;
            case 0xEA: Write(Imm16(), A); break;
            case 0xFA: A = Read(Imm16()); break;

            // Stack pointer arithmetic
            case 0xE8:
            {
                SP = AddSpSigned(Imm8());
                Idle();
                Idle();
                break;
            }
            case 0xF8:
            {
                HL = AddSpSigned(Imm8());
                Idle();
                break;
            }
            case 0xF9: SP = HL; Idle(); break;

            case 0xF3: Ime = false; _eiDelay = 0; break;
            case 0xFB: if (!Ime && _eiDelay == 0) _eiDelay = 2; break;

            // 0xD3, 0xDB, 0xDD, 0xE3, 0xE4, 0xEB, 0xEC, 0xED, 0xF4, 0xFC, 0xFD
            default:
                Locked = true;
                break;
        }
    }

    private void ExecuteCb(byte op)
    {
        int r = op & 7;
        int bit = (op >> 3) & 7;
        byte value = GetR(r);

        switch (op >> 6)
        {
            case 0:
                SetR(r, Rotate(bit, value));
                break;
            case 1: // BIT
                F = (byte)((F & FlagC) | FlagH | ((value & (1 << bit)) == 0 ? FlagZ : 0));
                break;
            case 2: // RES
                SetR(r, (byte)(value & ~(1 << bit)));
                break;
            default: // SET
                SetR(r, (byte)(value | (1 << bit)));
                break;
        }
    }

    private byte Rotate(int kind, byte value)
    {
        int result;
        bool carry;
        switch (kind)
        {
            case 0: carry = (value & 0x80) != 0; result = (value << 1) | (value >> 7); break;      // RLC
            case 1: carry = (value & 0x01) != 0; result = (value >> 1) | (value << 7); break;      // RRC
            case 2: carry = (value & 0x80) != 0; result = (value << 1) | (Carry ? 1 : 0); break;   // RL
            case 3: carry = (value & 0x01) != 0; result = (value >> 1) | (Carry ? 0x80 : 0); break; // RR
            case 4: carry = (value & 0x80) != 0; result = value << 1; break;                      // SLA
            case 5: carry = (value & 0x01) != 0; result = (value >> 1) | (value & 0x80); break;    // SRA
            case 6: carry = false; result = (value >> 4) | (value << 4); break;                   // SWAP
            default: carry = (value & 0x01) != 0; result = value >> 1; break;                     // SRL
        }
        byte b = (byte)result;
        SetFlags(b == 0, false, false, carry);
        return b;
    }

    // ------------------------------------------------------------------ ALU

    private void Alu(int operation, byte value)
    {
        int a = A;
        switch (operation)
        {
            case 0: // ADD
            {
                int r = a + value;
                SetFlags((byte)r == 0, false, (a & 0xF) + (value & 0xF) > 0xF, r > 0xFF);
                A = (byte)r;
                break;
            }
            case 1: // ADC
            {
                int c = Carry ? 1 : 0;
                int r = a + value + c;
                SetFlags((byte)r == 0, false, (a & 0xF) + (value & 0xF) + c > 0xF, r > 0xFF);
                A = (byte)r;
                break;
            }
            case 2: // SUB
            {
                int r = a - value;
                SetFlags((byte)r == 0, true, (a & 0xF) < (value & 0xF), r < 0);
                A = (byte)r;
                break;
            }
            case 3: // SBC
            {
                int c = Carry ? 1 : 0;
                int r = a - value - c;
                SetFlags((byte)r == 0, true, (a & 0xF) - (value & 0xF) - c < 0, r < 0);
                A = (byte)r;
                break;
            }
            case 4: // AND
                A = (byte)(a & value);
                SetFlags(A == 0, false, true, false);
                break;
            case 5: // XOR
                A = (byte)(a ^ value);
                SetFlags(A == 0, false, false, false);
                break;
            case 6: // OR
                A = (byte)(a | value);
                SetFlags(A == 0, false, false, false);
                break;
            default: // CP
            {
                int r = a - value;
                SetFlags((byte)r == 0, true, (a & 0xF) < (value & 0xF), r < 0);
                break;
            }
        }
    }

    private byte Inc(byte value)
    {
        byte r = (byte)(value + 1);
        F = (byte)((F & FlagC) | (r == 0 ? FlagZ : 0) | ((value & 0xF) == 0xF ? FlagH : 0));
        return r;
    }

    private byte Dec(byte value)
    {
        byte r = (byte)(value - 1);
        F = (byte)((F & FlagC) | FlagN | (r == 0 ? FlagZ : 0) | ((value & 0xF) == 0 ? FlagH : 0));
        return r;
    }

    private void AddHl(ushort value)
    {
        int hl = HL;
        int r = hl + value;
        F = (byte)((F & FlagZ) | ((hl & 0xFFF) + (value & 0xFFF) > 0xFFF ? FlagH : 0) | (r > 0xFFFF ? FlagC : 0));
        HL = (ushort)r;
        Idle();
    }

    private ushort AddSpSigned(byte offset)
    {
        int sp = SP;
        SetFlags(false, false, (sp & 0xF) + (offset & 0xF) > 0xF, (sp & 0xFF) + offset > 0xFF);
        return (ushort)(sp + (sbyte)offset);
    }

    private void Daa()
    {
        int a = A;
        bool carry = Carry;
        if ((F & FlagN) == 0)
        {
            if (carry || a > 0x99) { a += 0x60; carry = true; }
            if ((F & FlagH) != 0 || (a & 0x0F) > 0x09) a += 0x06;
        }
        else
        {
            if (carry) a -= 0x60;
            if ((F & FlagH) != 0) a -= 0x06;
        }
        A = (byte)a;
        F = (byte)((A == 0 ? FlagZ : 0) | (F & FlagN) | (carry ? FlagC : 0));
    }

    // ------------------------------------------------------------------ control flow

    private void JumpRelative(bool taken)
    {
        sbyte offset = (sbyte)Imm8();
        if (!taken) return;
        Idle();
        PC = (ushort)(PC + offset);
    }

    private void Halt()
    {
        if (!Ime && _bus.Interrupts.Pending != 0)
            _haltBug = true; // HALT exits immediately and the next byte is read twice
        else
            Halted = true;
    }

    private void Stop()
    {
        Imm8(); // STOP is a 2-byte instruction
        if (_bus.TrySpeedSwitch()) return;
        Stopped = true;
    }
}
