namespace AcidBoy.Tests;

internal static class TestRoms
{
    /// <summary>
    /// Builds a ROM image where the first byte of every 16 KiB bank holds the bank number
    /// (bank 0 holds the header, so its marker lives at 0x0000).
    /// </summary>
    public static byte[] Create(byte cartridgeType, int romBanks, byte ramSizeCode = 0, byte cgbFlag = 0, byte[]? program = null, bool sgb = false)
    {
        var rom = new byte[romBanks * 0x4000];
        for (int bank = 0; bank < romBanks; bank++)
        {
            rom[bank * 0x4000] = (byte)bank;
            rom[bank * 0x4000 + 1] = 0xAB;
        }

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

        program?.CopyTo(rom, 0x100);

        byte checksum = 0;
        for (int i = 0x134; i <= 0x14C; i++) checksum = (byte)(checksum - rom[i] - 1);
        rom[0x14D] = checksum;
        return rom;
    }
}
