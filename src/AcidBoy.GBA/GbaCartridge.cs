using System.Text;
using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>A Game Boy Advance game pak (GBATEK "GBA Cartridge Header"). No saves until a later phase.</summary>
public sealed class GbaCartridge : IGameMedia
{
    public const int HeaderSize = 0xC0;
    public const int MaxRomSize = 32 * 1024 * 1024;

    private const int TitleOffset = 0xA0, TitleLength = 12;
    private const int GameCodeOffset = 0xAC, GameCodeLength = 4;
    private const int FixedValueOffset = 0xB2, FixedValue = 0x96;
    private const int ComplementOffset = 0xBD;

    private GbaCartridge(byte[] rom)
    {
        Rom = rom;
        Title = ReadText(rom, TitleOffset, TitleLength);
        GameCode = ReadText(rom, GameCodeOffset, GameCodeLength);
    }

    /// <summary>The ROM as loaded.</summary>
    public byte[] Rom { get; }

    /// <summary>The title at 0xA0 (12 bytes), trimmed, with unprintable bytes dropped.</summary>
    public string Title { get; }

    /// <summary>The four-letter game code at 0xAC, such as "AXVE".</summary>
    public string GameCode { get; }

    public GamePlatform Platform => GamePlatform.GameBoyAdvance;
    public string RomExtension => ".gba";
    public bool HasBattery => false;
    public bool SaveDirty { get; set; }
    public byte[] ExportSaveData() => [];
    public void ImportSaveData(ReadOnlySpan<byte> data) { }
    public bool RumbleActive => false;

    /// <summary>True for a GBA header: see <see cref="GbaCore.Recognizes"/>.</summary>
    public static bool HasValidHeader(ReadOnlySpan<byte> rom) =>
        rom.Length >= HeaderSize && rom[FixedValueOffset] == FixedValue && rom[ComplementOffset] == HeaderComplement(rom);

    /// <summary>The header complement check: -(sum of 0xA0..0xBC) - 0x19, as a byte.</summary>
    public static byte HeaderComplement(ReadOnlySpan<byte> rom)
    {
        int sum = 0;
        for (int i = TitleOffset; i < ComplementOffset; i++)
            sum += rom[i];
        return (byte)(-sum - 0x19);
    }

    /// <exception cref="NotSupportedException">The ROM isn't a GBA ROM or is larger than 32 MiB.</exception>
    public static GbaCartridge Load(byte[] rom)
    {
        ArgumentNullException.ThrowIfNull(rom);
        if (!HasValidHeader(rom))
            throw new NotSupportedException("Not a Game Boy Advance ROM.");
        if (rom.Length > MaxRomSize)
            throw new NotSupportedException("The ROM is larger than 32 MiB, the most a Game Boy Advance game pak can hold.");
        return new GbaCartridge(rom);
    }

    private static string ReadText(byte[] rom, int offset, int length)
    {
        var text = new StringBuilder(length);
        for (int i = offset; i < offset + length; i++)
        {
            byte b = rom[i];
            if (b == 0) break;
            if (b is >= 0x20 and < 0x7F) text.Append((char)b);
        }
        return text.ToString().Trim();
    }
}
