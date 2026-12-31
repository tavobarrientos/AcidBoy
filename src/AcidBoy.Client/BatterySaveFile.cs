using AcidBoy.Core;
using AcidBoy.GB.Cartridges;
using AcidBoy.GBA;
using AcidBoy.GBA.Saves;

namespace AcidBoy.Client;

/// <summary>
/// Checks a <c>.sav</c> from elsewhere against the cartridge it is meant for. A battery save has no header naming its
/// game, so its size is all there is to go by: a save of another game with the same kind of memory can't be told apart.
/// </summary>
internal static class BatterySaveFile
{
    /// <summary>No supported save is larger: 128 KB of memory plus a clock's footer.</summary>
    public const int MaxSize = 0x20000 + GbClockFooter;

    // The Game Boy clock's footer, as VBA-M and BGB write it, and an older one with a 32-bit timestamp.
    private const int GbClockFooter = 48;
    private const int GbShortClockFooter = 44;

    /// <summary>
    /// The bytes to keep as <paramref name="media"/>'s save: the file itself, less anything after the cartridge's
    /// memory that the cartridge has no use for (a clock footer without a clock, or padding other emulators write).
    /// </summary>
    /// <param name="media">A freshly loaded cartridge; the save is tried on it, so don't play it afterwards.</param>
    /// <exception cref="InvalidDataException">The game keeps no battery save, or the file isn't one of its size.</exception>
    public static byte[] Check(IGameMedia media, byte[] data)
    {
        if (!media.HasBattery) throw new InvalidDataException("This game has no battery save.");
        int length = media switch
        {
            Cartridge gb => GameBoyLength(gb, data.Length),
            GbaCartridge gba => AdvanceLength(gba, data.Length),
            _ => data.Length, // another core's cartridge: only its own import can tell
        };
        if (length <= 0)
            throw new InvalidDataException(data.Length == 0
                ? "This file is empty."
                : $"This isn't a save of this game: its size ({data.Length:N0} bytes) doesn't match the cartridge's memory.");

        byte[] save = length == data.Length ? data : data[..length];
        media.ImportSaveData(save);
        return save;
    }

    private static int GameBoyLength(Cartridge cartridge, int length)
    {
        int ram = cartridge.RamLength;
        bool clock = cartridge.ExportSaveData().Length > ram;
        if (length == ram + GbClockFooter || length == ram + GbShortClockFooter) return clock ? length : ram;
        // The rare 2 KB chips are often saved as a whole 8 KB bank.
        return length == ram || (ram == 0x800 && length == 0x2000) ? ram : 0;
    }

    private static int AdvanceLength(GbaCartridge cartridge, int length)
    {
        int footer = RtcClock.FooterLength;
        int[] sizes = cartridge.SaveChip?.Type switch
        {
            null => [],
            SaveType.Sram => [Sram.Size],
            SaveType.Flash64 => [Flash.BankSize],
            SaveType.Flash128 => [2 * Flash.BankSize],
            _ => [Eeprom.SmallSize, Eeprom.LargeSize],
        };
        foreach (int size in sizes)
        {
            if (length == size) return size;
            if (length == size + footer) return cartridge.HasRtc ? length : size;
        }
        if (cartridge.SaveChip is null && length == footer) return length; // only a clock
        // Some emulators save SRAM as the whole 64 KB window it is mirrored in.
        return cartridge.SaveChip?.Type == SaveType.Sram && length == 2 * Sram.Size ? Sram.Size : 0;
    }
}
