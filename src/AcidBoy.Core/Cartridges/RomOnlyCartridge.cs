namespace AcidBoy.Core.Cartridges;

/// <summary>32 KiB ROM with no mapper, optionally with up to 8 KiB of RAM (types 0x00, 0x08, 0x09).</summary>
public sealed class RomOnlyCartridge : Cartridge
{
    public RomOnlyCartridge(byte[] rom, CartridgeHeader header) : base(rom, header) { }

    public override byte Read(ushort address)
    {
        if (address < 0x8000)
            return Rom[address];

        if (address is >= 0xA000 and < 0xC000 && Ram.Length > 0)
            return Ram[(address - 0xA000) % Ram.Length];

        return 0xFF;
    }

    public override void Write(ushort address, byte value)
    {
        if (address is >= 0xA000 and < 0xC000 && Ram.Length > 0)
        {
            Ram[(address - 0xA000) % Ram.Length] = value;
            RamDirty = true;
        }
    }

    public override void Reset() { }
}
