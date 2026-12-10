using AcidBoy.Core;

namespace AcidBoy.GB.Cartridges;

/// <summary>
/// Base class for cartridges. A cartridge owns the ROM, the optional external RAM and the
/// memory bank controller logic that maps them into 0x0000-0x7FFF and 0xA000-0xBFFF.
/// </summary>
public abstract class Cartridge : IGameMedia
{
    protected const int RomBankSize = 0x4000;
    protected const int RamBankSize = 0x2000;

    protected readonly byte[] Rom;
    protected readonly byte[] Ram;
    protected readonly int RomBankMask;

    protected Cartridge(byte[] rom, CartridgeHeader header)
    {
        Header = header;
        Rom = NormalizeRom(rom, header);
        RomBankMask = Rom.Length / RomBankSize - 1;
        Ram = new byte[header.RamSize];
        Array.Fill(Ram, (byte)0xFF);
    }

    public CartridgeHeader Header { get; }

    /// <summary>The title in the header, such as "POKEMON RED".</summary>
    public string Title => Header.Title;

    /// <summary>Game Boy Color for color and dual-mode cartridges, Game Boy otherwise.</summary>
    public GamePlatform Platform => Header.SupportsCgb ? GamePlatform.GameBoyColor : GamePlatform.GameBoy;

    /// <summary>".gbc" for color and dual-mode cartridges, ".gb" otherwise.</summary>
    public string RomExtension => Header.SupportsCgb ? ".gbc" : ".gb";

    /// <summary>True when the cartridge has battery-backed state (RAM and/or clock) that should be persisted.</summary>
    public virtual bool HasBattery => Header.HasBattery && Ram.Length > 0;

    /// <summary>Set whenever battery-backed state changes; the frontend clears it after saving.</summary>
    public bool RamDirty { get; set; }

    bool IGameMedia.SaveDirty
    {
        get => RamDirty;
        set => RamDirty = value;
    }

    public int RamLength => Ram.Length;

    /// <summary>True while the cartridge's rumble motor is switched on (MBC5 rumble carts).</summary>
    public virtual bool RumbleActive => false;

    /// <summary>True if <see cref="Tick"/> must be called (e.g. cartridges with a real-time clock).</summary>
    public virtual bool RequiresTick => false;

    /// <summary>Advances cartridge hardware by the given number of 4 MHz dots (real time, not CPU speed).</summary>
    public virtual void Tick(int dots) { }

    /// <summary>Reads from 0x0000-0x7FFF (ROM) or 0xA000-0xBFFF (external RAM).</summary>
    public abstract byte Read(ushort address);

    /// <summary>Writes to the MBC registers (0x0000-0x7FFF) or external RAM (0xA000-0xBFFF).</summary>
    public abstract void Write(ushort address, byte value);

    /// <summary>Resets the mapper registers to their power-on state (RAM contents are kept).</summary>
    public abstract void Reset();

    /// <summary>Serializes battery-backed state in the conventional <c>.sav</c> layout.</summary>
    public virtual byte[] ExportSaveData() => (byte[])Ram.Clone();

    /// <summary>Restores state produced by <see cref="ExportSaveData"/> (or another emulator's .sav).</summary>
    public virtual void ImportSaveData(ReadOnlySpan<byte> data)
    {
        data[..Math.Min(data.Length, Ram.Length)].CopyTo(Ram);
        RamDirty = false;
    }

    /// <summary>Saves the RAM and the mapper's registers in one chunk.</summary>
    internal void Save(StateWriter w)
    {
        w.BeginChunk("CART", 1);
        w.Write(Ram);
        SaveMapper(w);
        w.EndChunk();
    }

    /// <summary>Loads the RAM and the mapper's registers, and marks the battery save as changed.</summary>
    internal void Load(StateReader r)
    {
        r.OpenChunk("CART", 1);
        r.ReadInto<byte>(Ram);
        LoadMapper(r);
        r.EndChunk();
        RamDirty = true;
    }

    /// <summary>Writes the mapper's own registers (after the RAM).</summary>
    private protected virtual void SaveMapper(StateWriter w) { }

    /// <summary>Reads what <see cref="SaveMapper"/> wrote.</summary>
    private protected virtual void LoadMapper(StateReader r) { }

    /// <summary>Creates the cartridge for a ROM image.</summary>
    /// <param name="timeProvider">Wall clock used by real-time-clock cartridges (defaults to the system clock).</param>
    public static Cartridge Load(byte[] rom, TimeProvider? timeProvider = null)
    {
        var header = CartridgeHeader.Parse(rom);
        return header.CartridgeType switch
        {
            0x00 or 0x08 or 0x09 => new RomOnlyCartridge(rom, header),
            >= 0x01 and <= 0x03 => new Mbc1Cartridge(rom, header),
            >= 0x0F and <= 0x13 => new Mbc3Cartridge(rom, header, timeProvider ?? TimeProvider.System),
            >= 0x19 and <= 0x1E => new Mbc5Cartridge(rom, header),
            _ => throw new NotSupportedException(
                $"Cartridge type {header.MapperName} is not supported yet. Supported: ROM ONLY, MBC1, MBC3, MBC5."),
        };
    }

    public static Cartridge Load(string path, TimeProvider? timeProvider = null) =>
        Load(File.ReadAllBytes(path), timeProvider);

    /// <summary>
    /// Pads the ROM to a power-of-two number of 16 KiB banks (at least 2) so bank numbers can
    /// simply be masked, matching how the unused high address lines behave on real hardware.
    /// </summary>
    private static byte[] NormalizeRom(byte[] rom, CartridgeHeader header)
    {
        int size = Math.Max(Math.Max(rom.Length, header.RomSize), 2 * RomBankSize);
        int padded = 2 * RomBankSize;
        while (padded < size) padded <<= 1;
        if (padded == rom.Length) return rom;

        var result = new byte[padded];
        Array.Fill(result, (byte)0xFF);
        rom.CopyTo(result, 0);
        return result;
    }
}
