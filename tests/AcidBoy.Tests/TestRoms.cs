using AcidBoy.GB.Cartridges;

namespace AcidBoy.Tests;

internal static class TestRoms
{
    /// <summary>
    /// Builds a ROM image where the first byte of every 16 KiB bank holds the bank number
    /// (bank 0 holds the header, so its marker lives at 0x0000). The header has the Nintendo logo unless
    /// <paramref name="program"/>, placed at 0x100, is longer than 4 bytes and covers it.
    /// </summary>
    /// <param name="programAt">
    /// Where <paramref name="program"/> goes. Past the header (0x150 or more), a <c>JP</c> at 0x100 jumps to it and the
    /// logo stays whole, so <c>GameBoyCore</c> recognizes the ROM; the program must then only use relative jumps.
    /// </param>
    public static byte[] Create(byte cartridgeType, int romBanks, byte ramSizeCode = 0, byte cgbFlag = 0, byte[]? program = null, bool sgb = false,
        int programAt = 0x100)
    {
        var rom = new byte[romBanks * 0x4000];
        for (int bank = 0; bank < romBanks; bank++)
        {
            rom[bank * 0x4000] = (byte)bank;
            rom[bank * 0x4000 + 1] = 0xAB;
        }

        // Real cartridges carry the logo; a program longer than 4 bytes overwrites it, so such ROMs
        // aren't recognized by GameBoyCore (Cartridge.Load still takes them).
        CartridgeHeader.NintendoLogo.CopyTo(rom.AsSpan(CartridgeHeader.LogoOffset));
        "TESTROM"u8.CopyTo(rom.AsSpan(0x134));
        rom[0x143] = cgbFlag;
        rom[0x147] = cartridgeType;
        rom[0x148] = (byte)System.Numerics.BitOperations.Log2((uint)(romBanks / 2));
        rom[0x149] = ramSizeCode;
        if (sgb)
        {
            rom[0x146] = 0x03; // SGB functions
            rom[0x14B] = 0x33; // old licensee code required by the SGB BIOS
        }

        if (programAt != 0x100)
        {
            if (programAt < 0x150) throw new ArgumentOutOfRangeException(nameof(programAt), "The program must go at 0x100 or past the header");
            rom[0x100] = 0xC3; // JP programAt
            rom[0x101] = (byte)programAt;
            rom[0x102] = (byte)(programAt >> 8);
        }
        program?.CopyTo(rom, programAt);

        byte checksum = 0;
        for (int i = 0x134; i <= 0x14C; i++) checksum = (byte)(checksum - rom[i] - 1);
        rom[0x14D] = checksum;
        return rom;
    }
}
