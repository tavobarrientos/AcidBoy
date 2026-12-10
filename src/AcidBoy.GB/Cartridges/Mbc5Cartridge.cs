using AcidBoy.Core;

namespace AcidBoy.GB.Cartridges;

/// <summary>
/// MBC5 memory bank controller (cartridge types 0x19-0x1E; 0x1C-0x1E have a rumble motor).
///
/// Registers (write-only, selected by address):
///   0x0000-0x1FFF  RAM enable   - exactly 0x0A enables external RAM.
///   0x2000-0x2FFF  ROMB0        - low 8 bits of the ROM bank (bank 0 is selectable).
///   0x3000-0x3FFF  ROMB1        - bit 8 of the ROM bank (up to 512 banks / 8 MiB).
///   0x4000-0x5FFF  RAMB         - RAM bank 0-15; on rumble carts bit 3 drives the motor
///                                 and only bits 0-2 select the RAM bank.
/// 0x0000-0x3FFF always maps ROM bank 0.
/// </summary>
public sealed class Mbc5Cartridge : Cartridge
{
    private readonly bool _hasRumble;
    private bool _ramEnabled;
    private int _romBank = 1;
    private int _ramBank;
    private bool _rumble;

    public Mbc5Cartridge(byte[] rom, CartridgeHeader header) : base(rom, header)
    {
        _hasRumble = header.CartridgeType is >= 0x1C and <= 0x1E;
    }

    public override bool RumbleActive => _rumble;

    internal int CurrentRomBank => _romBank & RomBankMask;
    internal int CurrentRamBank => _ramBank;

    public override byte Read(ushort address)
    {
        if (address < 0x4000)
            return Rom[address];

        if (address < 0x8000)
            return Rom[CurrentRomBank * RomBankSize + (address - 0x4000)];

        if (address is >= 0xA000 and < 0xC000)
        {
            if (!_ramEnabled || Ram.Length == 0) return 0xFF;
            return Ram[RamOffset(address)];
        }

        return 0xFF;
    }

    public override void Write(ushort address, byte value)
    {
        switch (address >> 12)
        {
            case 0x0:
            case 0x1:
                _ramEnabled = value == 0x0A;
                break;
            case 0x2:
                _romBank = (_romBank & 0x100) | value;
                break;
            case 0x3:
                _romBank = (_romBank & 0xFF) | ((value & 0x01) << 8);
                break;
            case 0x4:
            case 0x5:
                if (_hasRumble)
                {
                    _rumble = (value & 0x08) != 0;
                    _ramBank = value & 0x07;
                }
                else
                {
                    _ramBank = value & 0x0F;
                }
                break;
            case 0xA:
            case 0xB:
                if (!_ramEnabled || Ram.Length == 0) return;
                Ram[RamOffset(address)] = value;
                RamDirty = true;
                break;
        }
    }

    private protected override void SaveMapper(StateWriter w)
    {
        w.Write(_ramEnabled);
        w.Write(_romBank);
        w.Write(_ramBank);
        w.Write(_rumble);
    }

    private protected override void LoadMapper(StateReader r)
    {
        _ramEnabled = r.ReadBool();
        _romBank = r.ReadInt32() & 0x1FF;
        _ramBank = r.ReadInt32() & 0x0F;
        _rumble = r.ReadBool() && _hasRumble;
    }

    public override void Reset()
    {
        _ramEnabled = false;
        _romBank = 1;
        _ramBank = 0;
        _rumble = false;
    }

    private int RamOffset(ushort address) =>
        (_ramBank * RamBankSize + (address - 0xA000)) % Ram.Length;
}
