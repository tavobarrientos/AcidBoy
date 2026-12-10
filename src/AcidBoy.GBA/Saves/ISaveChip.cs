namespace AcidBoy.GBA.Saves;

/// <summary>The kind of backup memory a game pak has, found from the ID string the SDK's save library leaves in the ROM.</summary>
public enum SaveType
{
    None,
    /// <summary>"SRAM_V": 32 KB of battery-backed SRAM at 0x0E000000.</summary>
    Sram,
    /// <summary>"FLASH_V" or "FLASH512_V": 64 KB of flash.</summary>
    Flash64,
    /// <summary>"FLASH1M_V": 128 KB of flash in two 64 KB banks.</summary>
    Flash128,
    /// <summary>"EEPROM_V": 512 bytes or 8 KB of serial EEPROM, read and written bit by bit through DMA3.</summary>
    Eeprom,
}

/// <summary>
/// A game pak's backup memory, as the bus sees it. GBATEK "GBA Cart Backup IDs", "GBA Cart Backup SRAM/FRAM",
/// "GBA Cart Backup Flash ROM" and "GBA Cart Backup EEPROM". CONTRACT (phase 4, T0).
/// <para>
/// SRAM and flash sit on the 8-bit bus at 0x0E000000-0x0FFFFFFF (mirrored every 64 KB): the bus passes the address
/// within the region and one byte; wider reads repeat the byte and wider writes store the byte the address selects.
/// EEPROM sits at 0x0D000000 (0x0DFFFF00 and up for ROMs over 16 MB): each 16-bit access carries one bit in bit 0.
/// </para>
/// </summary>
public interface ISaveChip
{
    SaveType Type { get; }

    /// <summary>A bus read of the chip; it may advance the chip's state (flash ID mode, EEPROM serial reads).</summary>
    byte Read(uint address);

    /// <summary>A bus write to the chip.</summary>
    void Write(uint address, byte value);

    /// <summary>What a read would give, without changing anything (for <c>Peek</c>).</summary>
    byte Peek(uint address);

    /// <summary>Set by every write that changes the stored data.</summary>
    bool Dirty { get; set; }

    /// <summary>
    /// A copy of the stored data in the usual .sav layout (raw chip contents: SRAM 32 KB, flash 64 or 128 KB, EEPROM
    /// 512 bytes or 8 KB); empty when there is nothing to save yet (an EEPROM of unknown size never written).
    /// </summary>
    byte[] Export();

    /// <summary>Loads a .sav image; shorter images fill the start, longer ones are cut.</summary>
    void Import(ReadOnlySpan<byte> data);
}
