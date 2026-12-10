using AcidBoy.Core;
using AcidBoy.GB.Audio;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;

namespace AcidBoy.GB;

/// <summary>
/// The system bus: decodes the 16-bit address space and advances every component in lockstep
/// with the CPU. The CPU calls <see cref="Tick"/> once per machine cycle (each memory access or
/// internal delay), which keeps memory timing accurate relative to the PPU, timer and APU.
/// </summary>
public sealed class Bus
{
    private readonly Cartridge _cartridge;
    private readonly Ppu _ppu;
    private readonly Apu _apu;
    private readonly Timer _timer;
    private readonly Joypad _joypad;
    private readonly Serial _serial;
    private readonly Interrupts _interrupts;
    private readonly bool _hasDoubleSpeed;
    private readonly bool _hasVramDma;
    private readonly bool _hasWramBanking;
    private readonly int _wramBankMask;

    private readonly byte[] _wram;
    private readonly byte[] _hram = new byte[0x7F];
    private int _wramBank = 1;

    // OAM DMA
    private bool _dmaActive;
    private int _dmaSource;
    private int _dmaIndex;
    private int _dmaDelay;
    private byte _dmaRegister = 0xFF;

    // CGB VRAM DMA
    private int _hdmaSource;
    private int _hdmaDestination;
    private int _hdmaRemaining = 0x7F;
    private bool _hdmaActive;

    private bool _speedSwitchArmed;
    private readonly bool _cartridgeTicks;

    internal Bus(Cartridge cartridge, Ppu ppu, Apu apu, Timer timer, Joypad joypad, Serial serial,
        Interrupts interrupts, HardwareModel model)
    {
        _cartridge = cartridge;
        _ppu = ppu;
        _apu = apu;
        _timer = timer;
        _joypad = joypad;
        _serial = serial;
        _interrupts = interrupts;
        _hasDoubleSpeed = model.Supports(HardwareFeatures.DoubleSpeed);
        _hasVramDma = model.Supports(HardwareFeatures.VramDma);
        _hasWramBanking = model.WorkRamBanks > 2;
        _wramBankMask = model.WorkRamBanks - 1;
        _wram = new byte[model.WorkRamBanks * 0x1000];
        _cartridgeTicks = cartridge.RequiresTick;
    }

    public bool DoubleSpeed { get; private set; }

    internal void Save(StateWriter w)
    {
        w.BeginChunk("BUS ", 1);
        w.Write(_wram);
        w.Write(_hram);
        w.Write(_wramBank);
        w.Write(_dmaActive);
        w.Write(_dmaSource);
        w.Write(_dmaIndex);
        w.Write(_dmaDelay);
        w.Write(_dmaRegister);
        w.Write(_hdmaSource);
        w.Write(_hdmaDestination);
        w.Write(_hdmaRemaining);
        w.Write(_hdmaActive);
        w.Write(_speedSwitchArmed);
        w.Write(DoubleSpeed);
        w.Write(ElapsedDots);
        w.EndChunk();
    }

    internal void Load(StateReader r)
    {
        r.OpenChunk("BUS ", 1);
        r.ReadInto<byte>(_wram);
        r.ReadInto<byte>(_hram);
        _wramBank = Math.Clamp(r.ReadInt32(), 1, Math.Max(1, _wramBankMask));
        _dmaActive = r.ReadBool();
        _dmaSource = r.ReadInt32() & 0xFF00;
        _dmaIndex = Math.Clamp(r.ReadInt32(), 0, _ppu.Oam.Length);
        _dmaDelay = r.ReadInt32();
        _dmaRegister = r.ReadByte();
        _hdmaSource = r.ReadInt32() & 0xFFFF;
        _hdmaDestination = r.ReadInt32() & 0x1FFF;
        _hdmaRemaining = r.ReadInt32() & 0x7F;
        _hdmaActive = r.ReadBool();
        _speedSwitchArmed = r.ReadBool();
        DoubleSpeed = r.ReadBool();
        ElapsedDots = r.ReadInt64();
        r.EndChunk();
    }

    /// <summary>Elapsed time measured in 4 MHz dots (unaffected by CGB double speed).</summary>
    public long ElapsedDots { get; private set; }

    internal Interrupts Interrupts => _interrupts;
    internal Joypad Joypad => _joypad;

    /// <summary>Advances all components by one CPU machine cycle.</summary>
    public void Tick()
    {
        // The timer and serial run off the CPU clock; PPU/APU run at a fixed 4 MHz.
        int dots = DoubleSpeed ? 2 : 4;
        _timer.Tick(4);
        _serial.Tick(4);
        _ppu.Tick(dots);
        _apu.Tick(dots);
        if (_cartridgeTicks) _cartridge.Tick(dots);
        ElapsedDots += dots;

        if (_dmaActive) StepOamDma();

        if (_ppu.HBlankStarted)
        {
            _ppu.HBlankStarted = false;
            if (_hdmaActive) TransferHdmaBlock();
        }
    }

    // ------------------------------------------------------------------ memory map

    public byte Read(ushort address)
    {
        switch (address >> 12)
        {
            case <= 0x7:
            case 0xA:
            case 0xB:
                return _cartridge.Read(address);
            case 0x8:
            case 0x9:
                return _ppu.ReadVram(address);
            case 0xC:
            case 0xE:
                return _wram[address & 0x0FFF];
            case 0xD:
                return _wram[BankedWramOffset(address)];
            default: // 0xF000-0xFFFF
                if (address < 0xFE00) return _wram[BankedWramOffset(address)];
                if (address < 0xFEA0) return _dmaActive ? (byte)0xFF : _ppu.ReadOam(address);
                if (address < 0xFF00) return 0x00;
                if (address < 0xFF80) return ReadIo(address);
                if (address < 0xFFFF) return _hram[address - 0xFF80];
                return _interrupts.Enable;
        }
    }

    public void Write(ushort address, byte value)
    {
        switch (address >> 12)
        {
            case <= 0x7:
            case 0xA:
            case 0xB:
                _cartridge.Write(address, value);
                break;
            case 0x8:
            case 0x9:
                _ppu.WriteVram(address, value);
                break;
            case 0xC:
            case 0xE:
                _wram[address & 0x0FFF] = value;
                break;
            case 0xD:
                _wram[BankedWramOffset(address)] = value;
                break;
            default:
                if (address < 0xFE00) _wram[BankedWramOffset(address)] = value;
                else if (address < 0xFEA0) { if (!_dmaActive) _ppu.WriteOam(address, value); }
                else if (address < 0xFF00) { }
                else if (address < 0xFF80) WriteIo(address, value);
                else if (address < 0xFFFF) _hram[address - 0xFF80] = value;
                else _interrupts.Enable = value;
                break;
        }
    }

    private int BankedWramOffset(ushort address) => (_wramBank << 12) | (address & 0x0FFF);

    /// <summary>
    /// Reads work RAM (0xC000-0xDFFF, or its echo up to 0xFDFF) or high RAM (0xFF80-0xFFFE) without
    /// side effects, for tools that watch game state. 0xD000-0xDFFF comes from WRAM bank
    /// <paramref name="wramBank"/>, whatever bank the game has selected.
    /// </summary>
    public byte Peek(ushort address, int wramBank = 1)
    {
        if (address is >= 0xFF80 and <= 0xFFFE) return _hram[address - 0xFF80];
        if (address is >= 0xE000 and <= 0xFDFF) address -= 0x2000; // echo RAM
        if (address is < 0xC000 or > 0xDFFF) throw new ArgumentOutOfRangeException(nameof(address), "Only work RAM and high RAM can be peeked.");
        if (address < 0xD000) return _wram[address & 0x0FFF];
        int banks = _wram.Length >> 12;
        return _wram[(Math.Clamp(wramBank, 1, banks - 1) << 12) | (address & 0x0FFF)];
    }

    /// <summary>Copies work RAM (every bank) and high RAM, for memory dumps.</summary>
    public (byte[] Wram, byte[] Hram) SnapshotRam() => ([.. _wram], [.. _hram]);

    private byte ReadIo(ushort address)
    {
        switch (address)
        {
            case 0xFF00: return _joypad.Read();
            case 0xFF01:
            case 0xFF02: return _serial.Read(address);
            case >= 0xFF04 and <= 0xFF07: return _timer.Read(address);
            case 0xFF0F: return _interrupts.Flags;
            case >= 0xFF10 and <= 0xFF3F: return _apu.Read(address);
            case 0xFF46: return _dmaRegister;
            case >= 0xFF40 and <= 0xFF4B: return _ppu.ReadRegister(address);
            case 0xFF4D: return _hasDoubleSpeed ? (byte)(0x7E | (DoubleSpeed ? 0x80 : 0) | (_speedSwitchArmed ? 1 : 0)) : (byte)0xFF;
            case 0xFF4F: return _ppu.ReadRegister(address);
            case 0xFF55: return _hasVramDma ? (byte)((_hdmaActive ? 0x00 : 0x80) | _hdmaRemaining) : (byte)0xFF;
            case >= 0xFF68 and <= 0xFF6B: return _ppu.ReadRegister(address);
            case 0xFF70: return _hasWramBanking ? (byte)(~_wramBankMask | _wramBank) : (byte)0xFF;
            default: return 0xFF;
        }
    }

    private void WriteIo(ushort address, byte value)
    {
        switch (address)
        {
            case 0xFF00: _joypad.Write(value); break;
            case 0xFF01:
            case 0xFF02: _serial.Write(address, value); break;
            case >= 0xFF04 and <= 0xFF07: _timer.Write(address, value); break;
            case 0xFF0F: _interrupts.Flags = value; break;
            case >= 0xFF10 and <= 0xFF3F: _apu.Write(address, value); break;
            case 0xFF46: StartOamDma(value); break;
            case >= 0xFF40 and <= 0xFF4B: _ppu.WriteRegister(address, value); break;
            case 0xFF4D: if (_hasDoubleSpeed) _speedSwitchArmed = (value & 1) != 0; break;
            case 0xFF4F: _ppu.WriteRegister(address, value); break;
            case 0xFF51: if (_hasVramDma) _hdmaSource = (_hdmaSource & 0x00FF) | (value << 8); break;
            case 0xFF52: if (_hasVramDma) _hdmaSource = (_hdmaSource & 0xFF00) | (value & 0xF0); break;
            case 0xFF53: if (_hasVramDma) _hdmaDestination = (_hdmaDestination & 0x00FF) | ((value & 0x1F) << 8); break;
            case 0xFF54: if (_hasVramDma) _hdmaDestination = (_hdmaDestination & 0xFF00) | (value & 0xF0); break;
            case 0xFF55: if (_hasVramDma) StartHdma(value); break;
            case >= 0xFF68 and <= 0xFF6B: _ppu.WriteRegister(address, value); break;
            case 0xFF70:
                if (_hasWramBanking)
                {
                    _wramBank = value & _wramBankMask;
                    if (_wramBank == 0) _wramBank = 1;
                }
                break;
        }
    }

    // ------------------------------------------------------------------ DMA

    private void StartOamDma(byte value)
    {
        _dmaRegister = value;
        _dmaSource = value << 8;
        _dmaIndex = 0;
        _dmaDelay = 1;
        _dmaActive = true;
    }

    private void StepOamDma()
    {
        if (_dmaDelay > 0)
        {
            _dmaDelay--;
            return;
        }

        _ppu.Oam[_dmaIndex] = ReadForDma(_dmaSource + _dmaIndex);
        if (++_dmaIndex == _ppu.Oam.Length)
            _dmaActive = false;
    }

    /// <summary>Raw read used by the DMA engines (no OAM lockout, echo RAM above 0xE000).</summary>
    private byte ReadForDma(int address)
    {
        if (address >= 0xE000) address -= 0x2000;
        return address switch
        {
            < 0x8000 => _cartridge.Read((ushort)address),
            < 0xA000 => _ppu.ReadVram((ushort)address),
            < 0xC000 => _cartridge.Read((ushort)address),
            < 0xD000 => _wram[address & 0x0FFF],
            _ => _wram[BankedWramOffset((ushort)address)],
        };
    }

    private void StartHdma(byte value)
    {
        if (_hdmaActive && (value & 0x80) == 0)
        {
            // Writing bit 7 = 0 during an HBlank DMA cancels it.
            _hdmaActive = false;
            return;
        }

        _hdmaRemaining = value & 0x7F;
        if ((value & 0x80) != 0)
        {
            _hdmaActive = true;
            if (!_ppu.LcdEnabled || _ppu.Mode == PpuMode.HBlank)
                TransferHdmaBlock();
            return;
        }

        // General purpose DMA: copies everything at once while the CPU is stalled.
        while (true)
        {
            CopyHdmaBlock();
            for (int i = 0; i < (DoubleSpeed ? 16 : 8); i++) Tick();
            if (_hdmaRemaining == 0) break;
            _hdmaRemaining--;
        }
        _hdmaRemaining = 0x7F;
    }

    private void TransferHdmaBlock()
    {
        CopyHdmaBlock();
        if (_hdmaRemaining == 0)
        {
            _hdmaActive = false;
            _hdmaRemaining = 0x7F;
        }
        else
        {
            _hdmaRemaining--;
        }
    }

    private void CopyHdmaBlock()
    {
        for (int i = 0; i < 16; i++)
        {
            byte value = ReadForDma((_hdmaSource + i) & 0xFFFF);
            _ppu.WriteVram((ushort)(0x8000 | ((_hdmaDestination + i) & 0x1FFF)), value);
        }
        _hdmaSource = (_hdmaSource + 16) & 0xFFFF;
        _hdmaDestination = (_hdmaDestination + 16) & 0x1FFF;
    }

    // ------------------------------------------------------------------ speed switch

    /// <summary>Called by STOP. Returns true if a CGB speed switch was performed.</summary>
    internal bool TrySpeedSwitch()
    {
        if (!_hasDoubleSpeed || !_speedSwitchArmed) return false;
        _speedSwitchArmed = false;
        DoubleSpeed = !DoubleSpeed;
        _timer.ResetDivider();
        return true;
    }
}
