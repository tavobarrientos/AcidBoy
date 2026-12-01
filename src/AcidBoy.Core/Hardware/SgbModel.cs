using AcidBoy.Core.Cartridges;

namespace AcidBoy.Core.Hardware;

/// <summary>
/// Super Game Boy: DMG hardware inside a SNES cartridge. It adds the SGB command channel over the
/// joypad register, palette colorization, a 256x224 border and up to four controllers.
/// The original SGB derives its clock from the SNES and runs about 2.4% faster than a DMG.
/// </summary>
public class SgbModel : DmgModel
{
    public override string Name => "Super Game Boy";
    public override string ShortName => "SGB";
    public override HardwareFeatures Features => HardwareFeatures.SuperGameBoy;
    public override int ClockRate => 4295454;

    public override CpuRegisters GetPostBootRegisters(CartridgeHeader header) =>
        new(AF: (ushort)(PostBootA << 8), BC: 0x0014, DE: 0x0000, HL: 0xC060);
}

/// <summary>Super Game Boy 2: same as the SGB, but with A = 0xFF at boot and an accurate DMG clock.</summary>
public class Sgb2Model : SgbModel
{
    public override string Name => "Super Game Boy 2";
    public override string ShortName => "SGB2";
    public override int ClockRate => DefaultClockRate;
    protected override byte PostBootA => 0xFF;
}
