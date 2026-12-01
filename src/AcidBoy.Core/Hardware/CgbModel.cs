using AcidBoy.Core.Cartridges;

namespace AcidBoy.Core.Hardware;

/// <summary>Game Boy Color running a color-aware game in CGB mode.</summary>
public class CgbModel : HardwareModel
{
    public override string Name => "Game Boy Color";
    public override string ShortName => "CGB";
    public override HardwareFeatures Features => HardwareFeatures.AllCgb;
    public override int WorkRamBanks => 8;
    public override int VideoRamBanks => 2;
    public override ushort PostBootDivider => 0x1EA0;

    public override CpuRegisters GetPostBootRegisters(CartridgeHeader header) =>
        new(AF: 0x1180, BC: 0x0000, DE: 0xFF56, HL: 0x000D);
}

/// <summary>
/// Game Boy Advance running a Game Boy Color game. The hardware behaves like a CGB, but the boot
/// ROM sets bit 0 of B (and clears Z), which some games check to unlock GBA-only extras.
/// </summary>
public class AgbModel : CgbModel
{
    public override string Name => "Game Boy Advance";
    public override string ShortName => "AGB";

    public override CpuRegisters GetPostBootRegisters(CartridgeHeader header) =>
        new(AF: 0x1100, BC: 0x0100, DE: 0xFF56, HL: 0x000D);
}
