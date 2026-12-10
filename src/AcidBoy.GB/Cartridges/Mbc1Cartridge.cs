using AcidBoy.Core;

namespace AcidBoy.GB.Cartridges;

/// <summary>
/// MBC1 memory bank controller (cartridge types 0x01, 0x02, 0x03).
///
/// Registers (write-only, selected by address):
///   0x0000-0x1FFF  RAM enable  - 0x0A in the low nibble enables external RAM.
///   0x2000-0x3FFF  BANK1       - 5-bit ROM bank number; 0 is translated to 1.
///   0x4000-0x5FFF  BANK2       - 2-bit value: RAM bank, or ROM bank bits 5-6 on large ROMs.
///   0x6000-0x7FFF  MODE        - 0 = simple banking, 1 = advanced banking.
///
/// In mode 1, BANK2 also affects the 0x0000-0x3FFF area and selects the RAM bank.
/// In mode 0, 0x0000-0x3FFF is always bank 0 and RAM bank 0 is used.
/// </summary>
public sealed class Mbc1Cartridge : Cartridge
{
    private bool _ramEnabled;
    private int _bank1 = 1;
    private int _bank2;
    private bool _advancedMode;

    public Mbc1Cartridge(byte[] rom, CartridgeHeader header) : base(rom, header) { }

    internal int CurrentRomBankHigh => ((_bank2 << 5) | _bank1) & RomBankMask;
    internal int CurrentRomBankLow => _advancedMode ? (_bank2 << 5) & RomBankMask : 0;
    internal int CurrentRamBank => _advancedMode ? _bank2 : 0;
    internal bool RamEnabled => _ramEnabled;

    public override byte Read(ushort address)
    {
        switch (address >> 13)
        {
            case 0: // 0x0000-0x1FFF
            case 1: // 0x2000-0x3FFF
                return Rom[CurrentRomBankLow * RomBankSize + address];

            case 2: // 0x4000-0x5FFF
            case 3: // 0x6000-0x7FFF
                return Rom[CurrentRomBankHigh * RomBankSize + (address - 0x4000)];

            case 5: // 0xA000-0xBFFF
                if (!_ramEnabled || Ram.Length == 0) return 0xFF;
                return Ram[RamOffset(address)];

            default:
                return 0xFF;
        }
    }

    public override void Write(ushort address, byte value)
    {
        switch (address >> 13)
        {
            case 0:
                _ramEnabled = (value & 0x0F) == 0x0A;
                break;
            case 1:
                _bank1 = value & 0x1F;
                if (_bank1 == 0) _bank1 = 1;
                break;
            case 2:
                _bank2 = value & 0x03;
                break;
            case 3:
                _advancedMode = (value & 0x01) != 0;
                break;
            case 5:
                if (!_ramEnabled || Ram.Length == 0) return;
                Ram[RamOffset(address)] = value;
                RamDirty = true;
                break;
        }
    }

    private protected override void SaveMapper(StateWriter w)
    {
        w.Write(_ramEnabled);
        w.Write(_bank1);
        w.Write(_bank2);
        w.Write(_advancedMode);
    }

    private protected override void LoadMapper(StateReader r)
    {
        _ramEnabled = r.ReadBool();
        _bank1 = Math.Max(1, r.ReadInt32() & 0x1F);
        _bank2 = r.ReadInt32() & 0x03;
        _advancedMode = r.ReadBool();
    }

    public override void Reset()
    {
        _ramEnabled = false;
        _bank1 = 1;
        _bank2 = 0;
        _advancedMode = false;
    }

    // Carts with 2 KiB / 8 KiB RAM ignore the bank bits, which the modulo handles.
    private int RamOffset(ushort address) =>
        (CurrentRamBank * RamBankSize + (address - 0xA000)) % Ram.Length;
}
