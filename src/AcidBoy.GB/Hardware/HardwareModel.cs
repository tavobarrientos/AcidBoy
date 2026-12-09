using AcidBoy.GB.Cartridges;

namespace AcidBoy.GB.Hardware;

/// <summary>
/// Individual hardware capabilities. Components ask the <see cref="HardwareModel"/> for a feature
/// instead of checking "is this a Game Boy Color", so new models can mix capabilities freely.
/// </summary>
[Flags]
public enum HardwareFeatures
{
    None = 0,

    /// <summary>BG/OBJ color palette RAM (BCPS/BCPD/OCPS/OCPD, 0xFF68-0xFF6B) and RGB555 output.</summary>
    ColorPalettes = 1 << 0,

    /// <summary>BG map attributes in VRAM bank 1 and the sprite VRAM-bank bit. Requires 2 VRAM banks.</summary>
    TileAttributes = 1 << 1,

    /// <summary>
    /// CGB priority rules: sprites are ordered by OAM index only, and LCDC bit 0 acts as a
    /// BG/window master-priority switch instead of a BG enable.
    /// </summary>
    CgbPriority = 1 << 2,

    /// <summary>KEY1 (0xFF4D) speed switch to the 8 MHz double-speed mode.</summary>
    DoubleSpeed = 1 << 3,

    /// <summary>VRAM DMA (HDMA1-HDMA5, 0xFF51-0xFF55), both general-purpose and HBlank.</summary>
    VramDma = 1 << 4,

    /// <summary>High-speed serial clock selected by SC bit 1.</summary>
    FastSerial = 1 << 5,

    /// <summary>
    /// Super Game Boy interface: command packets over the joypad register, palette colorization,
    /// the SNES border and multi-player joypads.
    /// </summary>
    SuperGameBoy = 1 << 6,

    /// <summary>Everything the Game Boy Color adds in CGB mode.</summary>
    AllCgb = ColorPalettes | TileAttributes | CgbPriority | DoubleSpeed | VramDma | FastSerial,
}

/// <summary>CPU register values at the moment the boot ROM hands control to the cartridge.</summary>
public readonly record struct CpuRegisters(ushort AF, ushort BC, ushort DE, ushort HL, ushort SP = 0xFFFE, ushort PC = 0x0100);

/// <summary>
/// Describes one console model as the running game sees it: which features exist, how much
/// banked memory there is and what state the boot ROM leaves behind. All model-specific
/// behaviour in the emulator is driven from here.
///
/// The built-in models are shared singletons (<see cref="Dmg"/>, <see cref="Mgb"/>,
/// <see cref="Cgb"/>, <see cref="Agb"/>). Custom models can be created by deriving from
/// <see cref="HardwareModel"/> or from one of the built-in model classes.
/// </summary>
public abstract class HardwareModel
{
    /// <summary>Original Game Boy (DMG-01).</summary>
    public static HardwareModel Dmg { get; } = new DmgModel();

    /// <summary>Game Boy Pocket / Light (MGB).</summary>
    public static HardwareModel Mgb { get; } = new MgbModel();

    /// <summary>Game Boy Color (CGB) in CGB mode.</summary>
    public static HardwareModel Cgb { get; } = new CgbModel();

    /// <summary>Game Boy Advance running a Game Boy Color game (AGB).</summary>
    public static HardwareModel Agb { get; } = new AgbModel();

    /// <summary>Super Game Boy (SGB).</summary>
    public static HardwareModel Sgb { get; } = new SgbModel();

    /// <summary>Super Game Boy 2 (SGB2).</summary>
    public static HardwareModel Sgb2 { get; } = new Sgb2Model();

    public static IReadOnlyList<HardwareModel> BuiltIn { get; } = [Dmg, Mgb, Cgb, Agb, Sgb, Sgb2];

    /// <summary>The standard Game Boy clock: 4.194304 MHz.</summary>
    public const int DefaultClockRate = 4194304;

    /// <summary>Human-readable name, e.g. "Game Boy Color".</summary>
    public abstract string Name { get; }

    /// <summary>Short identifier, e.g. "CGB". Used for lookups by name.</summary>
    public abstract string ShortName { get; }

    public abstract HardwareFeatures Features { get; }

    /// <summary>Number of 4 KiB work RAM banks: 2 (no banking) or a power of two up to 8 (SVBK).</summary>
    public abstract int WorkRamBanks { get; }

    /// <summary>Number of 8 KiB video RAM banks: 1, or 2 with VBK (0xFF4F).</summary>
    public abstract int VideoRamBanks { get; }

    /// <summary>
    /// Master clock in Hz. Everything is emulated in clock cycles, so a faster clock makes the
    /// game (and its audio pitch) run faster in real time, as on the original Super Game Boy.
    /// </summary>
    public virtual int ClockRate => DefaultClockRate;

    /// <summary>Upper 16-bit divider counter value after the boot ROM (DIV is its high byte).</summary>
    public abstract ushort PostBootDivider { get; }

    /// <summary>CPU registers after the boot ROM. Some models derive flags from the cartridge header.</summary>
    public abstract CpuRegisters GetPostBootRegisters(CartridgeHeader header);

    public bool Supports(HardwareFeatures features) => (Features & features) == features;

    /// <summary>
    /// Whether a game runs correctly on this model. CGB-only games need color hardware, and
    /// monochrome games need a monochrome model because the CGB's DMG-compatibility mode (boot-ROM
    /// colorization) is not emulated: on a color model they would never set up their palettes.
    /// </summary>
    public virtual bool CanRun(CartridgeHeader header) => Supports(HardwareFeatures.ColorPalettes)
        ? header.SupportsCgb
        : !header.CgbOnly;

    /// <summary>
    /// The model a cartridge runs on by default: CGB for color-aware games, SGB for games with
    /// Super Game Boy enhancements, DMG otherwise.
    /// </summary>
    public static HardwareModel ForCartridge(CartridgeHeader header) =>
        header.SupportsCgb ? Cgb : header.SupportsSgb ? Sgb : Dmg;

    /// <summary>
    /// Reads a model setting such as <see cref="AcidBoy.Core.EmulatorOptions.Model"/>: null for null or "auto"
    /// (the cartridge decides, see <see cref="ForCartridge"/>), else the built-in model with that short name, or
    /// null when there is none.
    /// </summary>
    public static HardwareModel? Parse(string? name) =>
        name is null || name.Equals(AutoName, StringComparison.OrdinalIgnoreCase) ? null : FromName(name);

    /// <summary>The model setting that lets the cartridge pick the model.</summary>
    public const string AutoName = "auto";

    /// <summary>Finds a built-in model by <see cref="ShortName"/> (case-insensitive).</summary>
    public static HardwareModel? FromName(string shortName) =>
        BuiltIn.FirstOrDefault(m => string.Equals(m.ShortName, shortName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Throws if the model describes hardware the emulator cannot assemble.</summary>
    public void Validate()
    {
        if (WorkRamBanks is not (2 or 4 or 8))
            throw new InvalidOperationException($"{this}: WorkRamBanks must be 2, 4 or 8.");
        if (VideoRamBanks is not (1 or 2))
            throw new InvalidOperationException($"{this}: VideoRamBanks must be 1 or 2.");
        if (Supports(HardwareFeatures.TileAttributes) && VideoRamBanks < 2)
            throw new InvalidOperationException($"{this}: TileAttributes requires 2 VRAM banks.");
    }

    public override string ToString() => $"{Name} ({ShortName})";
}
