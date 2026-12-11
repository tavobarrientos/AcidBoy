namespace AcidBoy.GBA;

/// <summary>The processor modes (CPSR bits 0-4).</summary>
public enum CpuMode : uint
{
    User = 0x10,
    Fiq = 0x11,
    Irq = 0x12,
    Supervisor = 0x13,
    Abort = 0x17,
    Undefined = 0x1B,
    System = 0x1F,
}

/// <summary>
/// The GBA's ARM7TDMI (ARMv4T): ARM and Thumb states, banked registers, the 3-stage pipeline as seen by PC.
/// CONTRACT (phase 3, T0): the public members below are what the bus, BIOS layer, headless runner and tests use.
/// </summary>
/// <remarks>
/// <para>
/// Pipeline (GBATEK "ARM CPU Instruction Cycle Times"): the CPU holds two prefetched opcodes. Each instruction
/// starts by fetching the opcode at R15 (its own address + 8 in ARM, + 4 in Thumb), then runs. Between instructions
/// R15 is the next instruction's address + 8 / + 4. <see cref="Branch"/> flushes and refills the pipeline: one
/// non-sequential and one sequential code fetch.
/// </para>
/// <para>
/// Fetch access rule (the bus's ROM timing depends on it): a code fetch is sequential, except the first fetch after
/// an instruction that accessed data memory (LDR/STR/LDM/STM/SWP and the Thumb equivalents) or spent internal
/// cycles (shifts by register, multiplies), which is non-sequential, and the refill after a branch, which is
/// non-sequential then sequential. This matches NanoBoyAdvance, checked with the SingleStepTests vectors.
/// </para>
/// <para>Decoding goes through lookup tables built once (see <c>Cpu/</c>): 4096 ARM entries, 1024 Thumb entries.</para>
/// </remarks>
public sealed unsafe partial class Arm7Tdmi
{
    public const uint FlagN = 1u << 31, FlagZ = 1u << 30, FlagC = 1u << 29, FlagV = 1u << 28;
    public const uint FlagI = 1u << 7, FlagF = 1u << 6, FlagT = 1u << 5;

    private const Access CodeN = Access.NonSequential | Access.Code;
    private const Access CodeS = Access.Sequential | Access.Code;

    // Register banks: 0 User/System, 1 FIQ, 2 Supervisor, 3 Abort, 4 IRQ, 5 Undefined. Invalid modes use bank 0.
    private const int BankUser = 0, BankFiq = 1, BankSupervisor = 2, BankAbort = 3, BankIrq = 4, BankUndefined = 5;
    private static readonly byte[] s_bankOfMode = BuildBankTable();

    private readonly IArmBus _bus;
    private readonly uint[] _r;
    private uint _cpsr = (uint)CpuMode.Supervisor | FlagI | FlagF;

    // R8-R12 of the bank not in R: [0..4] User/System (shared by every non-FIQ mode), [5..9] FIQ.
    private readonly uint[] _bankedHigh = new uint[10];
    // R13-R14 per bank (the current bank's live copy is in R).
    private readonly uint[] _bankedSpLr = new uint[12];
    private readonly uint[] _spsr = new uint[6];

    private uint _pipe0, _pipe1;
    private Access _fetchAccess = CodeS;
    private bool _flushed;

    public Arm7Tdmi(IArmBus bus)
    {
        _bus = bus;
        _gba = bus as GbaBus;
        _interrupts = _gba?.Interrupts;
        _scheduler = _gba?.Scheduler;
        _r = R;
    }

    /// <summary>
    /// The registers of the current mode. R[15] reads as the executing instruction's address + 8 (ARM) or + 4
    /// (Thumb) while an instruction runs; between instructions it holds the address of the next one to execute
    /// plus that offset, as on hardware. Write R[15] only through <see cref="Branch"/>.
    /// </summary>
    public uint[] R { get; } = new uint[16];

    /// <summary>CPSR. Setting it switches the register bank when the mode bits change.</summary>
    public uint Cpsr
    {
        get => _cpsr;
        set
        {
            int from = s_bankOfMode[_cpsr & 0x1F], to = s_bankOfMode[value & 0x1F];
            if (from != to) SwitchBank(from, to);
            _cpsr = value;
        }
    }

    /// <summary>SPSR of the current mode (0 and ignored in User and System modes).</summary>
    public uint Spsr
    {
        get
        {
            int bank = s_bankOfMode[_cpsr & 0x1F];
            return bank == BankUser ? 0 : _spsr[bank];
        }
        set
        {
            int bank = s_bankOfMode[_cpsr & 0x1F];
            if (bank != BankUser) _spsr[bank] = value;
            _stateChanges++;
        }
    }

    public CpuMode Mode => (CpuMode)(_cpsr & 0x1F);

    public bool Thumb => (_cpsr & FlagT) != 0;

    /// <summary>The address of the instruction that runs next (or ran last, inside a hook).</summary>
    public uint ExecutingAddress => _r[15] - ((_cpsr & FlagT) != 0 ? 4u : 8u);

    /// <summary>Set by HALTCNT (or the HLE Halt SWI); cleared by <see cref="IArmBus.WakeLine"/>.</summary>
    public bool Halted
    {
        get => _halted;
        set
        {
            _halted = value;
            _stateChanges++;
        }
    }

    private bool _halted;

    /// <summary>When set, SWIs go to it first (HLE BIOS); otherwise they take the exception to 0x08.</summary>
    public ISwiHandler? SwiHandler { get; set; }

    /// <summary>Sets a register of another mode's bank (e.g. SP_irq for the post-boot state).</summary>
    public void SetBankedRegister(CpuMode mode, int register, uint value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)register, 15u, nameof(register));
        _stateChanges++;
        int bank = s_bankOfMode[(uint)mode & 0x1F], current = s_bankOfMode[_cpsr & 0x1F];
        if (register < 8 || register == 15) _r[register] = value;
        else if (register < 13)
        {
            if ((bank == BankFiq) == (current == BankFiq)) _r[register] = value;
            else _bankedHigh[(bank == BankFiq ? 5 : 0) + register - 8] = value;
        }
        else if (bank == current) _r[register] = value;
        else _bankedSpLr[bank * 2 + register - 13] = value;
    }

    /// <summary>Gets a register of another mode's bank.</summary>
    public uint GetBankedRegister(CpuMode mode, int register)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)register, 15u, nameof(register));
        int bank = s_bankOfMode[(uint)mode & 0x1F], current = s_bankOfMode[_cpsr & 0x1F];
        if (register < 8 || register == 15) return _r[register];
        if (register < 13)
        {
            return (bank == BankFiq) == (current == BankFiq)
                ? _r[register]
                : _bankedHigh[(bank == BankFiq ? 5 : 0) + register - 8];
        }
        return bank == current ? _r[register] : _bankedSpLr[bank * 2 + register - 13];
    }

    /// <summary>Jumps to <paramref name="address"/> in ARM or Thumb state and refills the pipeline.</summary>
    public void Branch(uint address, bool thumb)
    {
        if (thumb)
        {
            _cpsr |= FlagT;
            address &= ~1u;
            _pipe0 = BusFetch16(address, CodeN);
            _pipe1 = BusFetch16(address + 2, CodeS);
            _r[15] = address + 4;
        }
        else
        {
            _cpsr &= ~FlagT;
            address &= ~3u;
            _pipe0 = BusFetch32(address, CodeN);
            _pipe1 = BusFetch32(address + 4, CodeS);
            _r[15] = address + 8;
        }
        _fetchAccess = CodeS;
        _flushed = true;
    }

    /// <summary>
    /// Runs one instruction, or takes a pending IRQ, or (while halted) lets time pass to the next event.
    /// All time goes through the bus.
    /// </summary>
    public void Step()
    {
        if (Halted)
        {
            // One event per call, so the caller still sees frame ends while the CPU sleeps.
            if (!_bus.WakeLine)
            {
                _bus.IdleUntilNextEvent();
                if (!_bus.WakeLine) return;
            }
            Halted = false;
            return;
        }

        if ((_cpsr & FlagI) == 0 && IrqLine)
        {
            // LR_irq = the next instruction + 4 in both states (return with SUBS PC, LR, #4).
            Exception(CpuMode.Irq, 0x18, (_cpsr & FlagT) != 0 ? _r[15] : _r[15] - 4);
            return;
        }

        uint[] r = _r;
        if ((_cpsr & FlagT) != 0)
        {
            uint op = _pipe0;
            _pipe0 = _pipe1;
            _pipe1 = BusFetch16(r[15], _fetchAccess);
            _fetchAccess = CodeS;
            _flushed = false;
            s_thumb[(op >> 6) & 0x3FF](this, op);
            if (!_flushed) r[15] += 2;
            else if (_gba is not null) OnBranch();
        }
        else
        {
            uint op = _pipe0;
            _pipe0 = _pipe1;
            _pipe1 = BusFetch32(r[15], _fetchAccess);
            _fetchAccess = CodeS;
            _flushed = false;
            if (((s_conditions[op >> 28] >> (int)(_cpsr >> 28)) & 1) != 0)
                s_arm[((op >> 16) & 0xFF0) | ((op >> 4) & 0xF)](this, op);
            if (!_flushed) r[15] += 4;
            else if (_gba is not null) OnBranch();
        }
    }

    internal IArmBus Bus => _bus;

    /// <summary>The two prefetched opcodes (for tests that set up a pipeline state directly).</summary>
    internal (uint Decoded, uint Fetched) Pipeline
    {
        get => (_pipe0, _pipe1);
        set => (_pipe0, _pipe1) = value;
    }

    /// <summary>Another mode's SPSR (0 for User/System), for tests that set up a full CPU state.</summary>
    internal uint GetSpsr(CpuMode mode)
    {
        int bank = s_bankOfMode[(uint)mode & 0x1F];
        return bank == BankUser ? 0 : _spsr[bank];
    }

    internal void SetSpsr(CpuMode mode, uint value)
    {
        int bank = s_bankOfMode[(uint)mode & 0x1F];
        if (bank != BankUser) _spsr[bank] = value;
        _stateChanges++;
    }

    /// <summary>The access type of the next code fetch.</summary>
    internal Access NextFetchAccess { get => _fetchAccess; set => _fetchAccess = value; }

    /// <summary>Enters an exception: saves CPSR in the new mode's SPSR, sets LR, disables IRQs, jumps in ARM state.</summary>
    private void Exception(CpuMode mode, uint vector, uint returnAddress)
    {
        _stateChanges++;
        uint old = _cpsr;
        Cpsr = (old & ~(0x1Fu | FlagT)) | (uint)mode | FlagI;
        _spsr[s_bankOfMode[(uint)mode]] = old;
        _r[14] = returnAddress;
        Branch(vector, false);
    }

    /// <summary>SWI: offered to <see cref="SwiHandler"/> first; LR_svc = the next instruction.</summary>
    private void SoftwareInterrupt(int function, uint returnAddress)
    {
        _stateChanges++; // an HLE SWI may write memory directly
        if (SwiHandler is { } handler && handler.HandleSwi(this, function)) return;
        Exception(CpuMode.Supervisor, 0x08, returnAddress);
    }

    /// <summary>The undefined instruction exception; LR_und = the next instruction.</summary>
    private void UndefinedInstruction() =>
        Exception(CpuMode.Undefined, 0x04, _r[15] - ((_cpsr & FlagT) != 0 ? 2u : 4u));

    /// <summary>CPSR = SPSR (data processing with S and Rd = PC, LDM with S and PC). No-op in User/System.</summary>
    private void RestoreCpsr()
    {
        int bank = s_bankOfMode[_cpsr & 0x1F];
        if (bank != BankUser) Cpsr = _spsr[bank];
    }

    private void SwitchBank(int from, int to)
    {
        _stateChanges++;
        uint[] r = _r, spLr = _bankedSpLr;
        spLr[from * 2] = r[13];
        spLr[from * 2 + 1] = r[14];
        r[13] = spLr[to * 2];
        r[14] = spLr[to * 2 + 1];
        if (from == BankFiq || to == BankFiq)
        {
            int save = from == BankFiq ? 5 : 0, load = to == BankFiq ? 5 : 0;
            uint[] high = _bankedHigh;
            for (int i = 0; i < 5; i++)
            {
                high[save + i] = r[8 + i];
                r[8 + i] = high[load + i];
            }
        }
    }

    private static byte[] BuildBankTable()
    {
        var table = new byte[32];
        table[(int)CpuMode.Fiq] = BankFiq;
        table[(int)CpuMode.Supervisor] = BankSupervisor;
        table[(int)CpuMode.Abort] = BankAbort;
        table[(int)CpuMode.Irq] = BankIrq;
        table[(int)CpuMode.Undefined] = BankUndefined;
        return table;
    }
}
