using System.Text;

namespace AcidBoy.GB.Cartridges;

/// <summary>Parsed view of the cartridge header located at 0x0100-0x014F.</summary>
public sealed class CartridgeHeader
{
    /// <summary>The logo every licensed cartridge holds at 0x104-0x133; the boot ROM refuses carts without it.</summary>
    public static ReadOnlySpan<byte> NintendoLogo =>
    [
        0xCE, 0xED, 0x66, 0x66, 0xCC, 0x0D, 0x00, 0x0B, 0x03, 0x73, 0x00, 0x83, 0x00, 0x0C, 0x00, 0x0D,
        0x00, 0x08, 0x11, 0x1F, 0x88, 0x89, 0x00, 0x0E, 0xDC, 0xCC, 0x6E, 0xE6, 0xDD, 0xDD, 0xD9, 0x99,
        0xBB, 0xBB, 0x67, 0x63, 0x6E, 0x0E, 0xEC, 0xCC, 0xDD, 0xDC, 0x99, 0x9F, 0xBB, 0xB9, 0x33, 0x3E,
    ];

    /// <summary>Offset of <see cref="NintendoLogo"/> in the ROM.</summary>
    public const int LogoOffset = 0x104;

    public required string Title { get; init; }
    public required byte CgbFlag { get; init; }
    public required byte CartridgeType { get; init; }
    public required int RomSize { get; init; }
    public required int RamSize { get; init; }
    public required byte HeaderChecksum { get; init; }
    public required byte SgbFlag { get; init; }
    public required byte OldLicensee { get; init; }
    public required bool HeaderChecksumValid { get; init; }

    /// <summary>Mask ROM version number (0x14C); tells revisions of the same game apart.</summary>
    public byte Version { get; init; }

    /// <summary>Big-endian sum of every ROM byte except these two (0x14E-0x14F). Not verified by hardware.</summary>
    public ushort GlobalChecksum { get; init; }

    /// <summary>The cartridge declares Game Boy Color support (0x80 or 0xC0).</summary>
    public bool SupportsCgb => (CgbFlag & 0x80) != 0;

    /// <summary>The cartridge only runs on a Game Boy Color.</summary>
    public bool CgbOnly => CgbFlag == 0xC0;

    /// <summary>
    /// The cartridge uses Super Game Boy functions. The SGB BIOS only enables them when the SGB flag
    /// (0x146) is 0x03 and the old licensee code (0x14B) is 0x33.
    /// </summary>
    public bool SupportsSgb => SgbFlag == 0x03 && OldLicensee == 0x33;

    public bool HasBattery => CartridgeType is 0x03 or 0x06 or 0x09 or 0x0D or 0x0F or 0x10 or 0x13 or 0x1B or 0x1E or 0x22 or 0xFF;

    public string MapperName => CartridgeType switch
    {
        0x00 => "ROM ONLY",
        0x01 => "MBC1",
        0x02 => "MBC1+RAM",
        0x03 => "MBC1+RAM+BATTERY",
        0x05 or 0x06 => "MBC2",
        0x08 => "ROM+RAM",
        0x09 => "ROM+RAM+BATTERY",
        0x0B or 0x0C or 0x0D => "MMM01",
        >= 0x0F and <= 0x13 => "MBC3",
        >= 0x19 and <= 0x1E => "MBC5",
        0x20 => "MBC6",
        0x22 => "MBC7",
        0xFC => "POCKET CAMERA",
        0xFD => "BANDAI TAMA5",
        0xFE => "HuC3",
        0xFF => "HuC1",
        _ => $"UNKNOWN (0x{CartridgeType:X2})",
    };

    public static CartridgeHeader Parse(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < 0x150)
            throw new InvalidDataException("ROM is too small to contain a cartridge header.");

        byte cgbFlag = rom[0x143];
        // On CGB-aware carts the last title bytes are reused for the manufacturer code / CGB flag.
        int titleLength = (cgbFlag & 0x80) != 0 ? 15 : 16;
        var title = new StringBuilder();
        for (int i = 0; i < titleLength; i++)
        {
            byte c = rom[0x134 + i];
            if (c == 0) break;
            title.Append(c is >= 0x20 and < 0x7F ? (char)c : '?');
        }

        byte checksum = 0;
        for (int i = 0x134; i <= 0x14C; i++)
            checksum = (byte)(checksum - rom[i] - 1);

        int romSizeCode = rom[0x148];
        int romSize = romSizeCode <= 8 ? 0x8000 << romSizeCode : rom.Length;

        int ramSize = rom[0x149] switch
        {
            0x01 => 0x800,     // unofficial 2 KiB
            0x02 => 0x2000,    // 8 KiB
            0x03 => 0x8000,    // 32 KiB (4 banks)
            0x04 => 0x20000,   // 128 KiB
            0x05 => 0x10000,   // 64 KiB
            _ => 0,
        };

        return new CartridgeHeader
        {
            Title = title.ToString().Trim(),
            CgbFlag = cgbFlag,
            CartridgeType = rom[0x147],
            RomSize = romSize,
            RamSize = ramSize,
            HeaderChecksum = rom[0x14D],
            SgbFlag = rom[0x146],
            OldLicensee = rom[0x14B],
            HeaderChecksumValid = checksum == rom[0x14D],
            Version = rom[0x14C],
            GlobalChecksum = (ushort)(rom[0x14E] << 8 | rom[0x14F]),
        };
    }
}
