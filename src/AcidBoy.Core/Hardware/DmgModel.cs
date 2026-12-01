using AcidBoy.Core.Cartridges;

namespace AcidBoy.Core.Hardware;

/// <summary>Original Game Boy (DMG-01): monochrome, no banked memory, no CGB features.</summary>
public class DmgModel : HardwareModel
{
    public override string Name => "Game Boy";
    public override string ShortName => "DMG";
    public override HardwareFeatures Features => HardwareFeatures.None;
    public override int WorkRamBanks => 2;
    public override int VideoRamBanks => 1;
    public override ushort PostBootDivider => 0xABCC;

    /// <summary>Value the boot ROM leaves in A; it is how games tell DMG and MGB apart.</summary>
    protected virtual byte PostBootA => 0x01;

    /// <summary>
    /// The boot ROM leaves Z set and sets H and C only if the header checksum byte is non-zero.
    /// </summary>
    public override CpuRegisters GetPostBootRegisters(CartridgeHeader header)
    {
        byte flags = (byte)(header.HeaderChecksum == 0 ? 0x80 : 0xB0);
        return new CpuRegisters(
            AF: (ushort)((PostBootA << 8) | flags),
            BC: 0x0013,
            DE: 0x00D8,
            HL: 0x014D);
    }
}

/// <summary>Game Boy Pocket / Light: identical to the DMG except that A starts as 0xFF.</summary>
public class MgbModel : DmgModel
{
    public override string Name => "Game Boy Pocket";
    public override string ShortName => "MGB";
    protected override byte PostBootA => 0xFF;
}
