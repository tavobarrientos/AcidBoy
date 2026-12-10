using System.Buffers.Binary;
using System.Text;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// Builds synthetic Game Boy Advance ROMs with a valid cartridge header (GBATEK, "GBA Cartridge Header") around a small
/// program, the way <see cref="TestRoms"/> does for the Game Boy. The Nintendo logo area (0x04-0x9F) stays zero: no
/// Nintendo bytes go into the repo, and the core's header check doesn't need them.
/// </summary>
internal static class GbaTestRoms
{
    /// <summary>Where the game pak's ROM is mapped (wait state 0).</summary>
    public const uint RomBase = 0x0800_0000;

    public const int TitleOffset = 0xA0, TitleLength = 12;
    public const int GameCodeOffset = 0xAC, MakerCodeOffset = 0xB0;
    public const int FixedValueOffset = 0xB2, ComplementOffset = 0xBD;

    /// <summary>The fixed value the header holds at 0xB2.</summary>
    public const byte FixedValue = 0x96;

    /// <summary>The first byte after the header: where the entry branch goes and ARM code starts.</summary>
    public const int CodeOffset = 0xC0;
    public const uint CodeAddress = RomBase + CodeOffset;

    /// <summary>Thumb code follows the two-instruction ARM stub at <see cref="CodeAddress"/>.</summary>
    public const int ThumbCodeOffset = CodeOffset + 8;
    public const uint ThumbCodeAddress = RomBase + ThumbCodeOffset;

    /// <summary><c>b 0x080000C0</c> at 0x08000000: (0xC0 - 8) / 4 = 0x2E words ahead.</summary>
    public const uint EntryBranch = 0xEA00_002E;

    /// <summary><c>add r0, pc, #1</c> (PC reads 0xC8, so r0 = the Thumb code's address with bit 0 set).</summary>
    public const uint ThumbStubAdd = 0xE28F_0001;

    /// <summary><c>bx r0</c>: enters Thumb state at <see cref="ThumbCodeAddress"/>.</summary>
    public const uint ThumbStubBx = 0xE12F_FF10;

    /// <summary><c>b .</c> in each state: how test programs end, and what the jsmolka check looks for.</summary>
    public const uint ArmBranchToSelf = 0xEAFF_FFFE;
    public const ushort ThumbBranchToSelf = 0xE7FE;

    /// <summary>
    /// A ROM of <paramref name="size"/> bytes with a valid header and either ARM code at <see cref="CodeAddress"/>
    /// or Thumb code at <see cref="ThumbCodeAddress"/>, entered through a small ARM <c>bx</c> stub. With neither, the
    /// ROM holds only the header and zeros (ARM <c>andeq r0, r0, r0</c>) from 0xC0 on.
    /// </summary>
    /// <param name="title">Up to 12 ASCII characters, stored at 0xA0 and padded with zeros.</param>
    public static byte[] Create(uint[]? armWords = null, ushort[]? thumbHalfwords = null, string title = "TESTROM", int size = 0x400)
    {
        if (armWords is not null && thumbHalfwords is not null)
            throw new ArgumentException("Give either ARM words or Thumb halfwords, not both.");
        if (title.Length > TitleLength || !Ascii.IsValid(title))
            throw new ArgumentException($"The title must be at most {TitleLength} ASCII characters.", nameof(title));

        int codeEnd = thumbHalfwords is not null ? ThumbCodeOffset + thumbHalfwords.Length * 2
            : CodeOffset + (armWords?.Length ?? 0) * 4;
        if (size < codeEnd)
            throw new ArgumentOutOfRangeException(nameof(size), $"The ROM needs at least {codeEnd} bytes.");

        var rom = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(rom, EntryBranch);
        Encoding.ASCII.GetBytes(title, rom.AsSpan(TitleOffset, TitleLength));
        "ATSE"u8.CopyTo(rom.AsSpan(GameCodeOffset)); // game code: "A" (normal game), "TS", "E" (USA)
        "01"u8.CopyTo(rom.AsSpan(MakerCodeOffset));
        rom[FixedValueOffset] = FixedValue;
        rom[ComplementOffset] = Complement(rom);

        if (armWords is not null)
        {
            for (int i = 0; i < armWords.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(CodeOffset + i * 4), armWords[i]);
        }
        else if (thumbHalfwords is not null)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(CodeOffset), ThumbStubAdd);
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(CodeOffset + 4), ThumbStubBx);
            for (int i = 0; i < thumbHalfwords.Length; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(ThumbCodeOffset + i * 2), thumbHalfwords[i]);
        }
        return rom;
    }

    /// <summary>The header's complement check: -(sum of bytes 0xA0-0xBC) - 0x19, in 8 bits.</summary>
    public static byte Complement(ReadOnlySpan<byte> rom)
    {
        int sum = 0;
        for (int i = TitleOffset; i < ComplementOffset; i++) sum += rom[i];
        return (byte)(-sum - 0x19);
    }
}
