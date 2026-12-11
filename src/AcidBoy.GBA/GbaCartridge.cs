using System.Text;
using AcidBoy.Core;
using AcidBoy.GBA.Saves;

namespace AcidBoy.GBA;

/// <summary>
/// A Game Boy Advance game pak (GBATEK "GBA Cartridge Header") and its backup memory. A game pak with a save chip or
/// a clock <see cref="HasBattery"/>, so the apps write its .sav file: the raw chip image (see
/// <see cref="ISaveChip.Export"/>), followed for a clock by mGBA's 16-byte RTC footer (see <see cref="RtcClock"/>).
/// </summary>
public sealed class GbaCartridge : IGameMedia
{
    public const int HeaderSize = 0xC0;
    public const int MaxRomSize = 32 * 1024 * 1024;

    private const int TitleOffset = 0xA0, TitleLength = 12;
    private const int GameCodeOffset = 0xAC, GameCodeLength = 4;
    private const int FixedValueOffset = 0xB2, FixedValue = 0x96;
    internal const int ComplementOffset = 0xBD;

    private GbaCartridge(byte[] rom, TimeProvider time)
    {
        Rom = rom;
        Time = time;
        Title = ReadText(rom, TitleOffset, TitleLength);
        GameCode = ReadText(rom, GameCodeOffset, GameCodeLength);
        SaveType = DetectSaveType(rom);
        HasRtc = DetectRtc(rom, GameCode);
        if (HasRtc) Clock = new RtcClock(time);
        SaveChip = SaveType switch
        {
            SaveType.Sram => new Sram(),
            SaveType.Flash64 => new Flash(1),
            SaveType.Flash128 => new Flash(2),
            SaveType.Eeprom => new Eeprom(),
            _ => null,
        };
    }

    /// <summary>The ROM as loaded.</summary>
    public byte[] Rom { get; }

    /// <summary>The title at 0xA0 (12 bytes), trimmed, with unprintable bytes dropped.</summary>
    public string Title { get; }

    /// <summary>The four-letter game code at 0xAC, such as "AXVE".</summary>
    public string GameCode { get; }

    /// <summary>Wall-clock time for the game pak's real-time clock (the system clock unless a test passes one).</summary>
    public TimeProvider Time { get; }

    /// <summary>
    /// True when the game pak has the Seiko S-3511 real-time clock on its GPIO port (Pokemon Ruby, Sapphire, Emerald,
    /// Boktai...): see <see cref="DetectRtc"/>.
    /// </summary>
    public bool HasRtc { get; }

    /// <summary>The clock's battery-backed state when <see cref="HasRtc"/>: it outlives a reset of the console.</summary>
    public RtcClock? Clock { get; }

    /// <summary>
    /// True when the ROM holds Seiko's RTC library ID "SIIRTC_V" at a word-aligned offset (like the backup IDs), or,
    /// when a game lacks it, its code is Pokemon Ruby (AXV), Sapphire (AXP) or Emerald (BPE), or FireRed (BPR) or
    /// LeafGreen (BPG). Those two have no clock, but ROM hacks built on them often add one with their own code and
    /// keep the game code. mGBA does the same for Pokemon ROM hacks (src/gba/overrides.c: FLASH1M and HW_RTC when the
    /// ROM says "pokemon red version" at 0x108 but its CRC isn't an official release's); here the original games get
    /// the clock too, which changes nothing for them, as they never touch the GPIO port.
    /// </summary>
    public static bool DetectRtc(ReadOnlySpan<byte> rom, string gameCode)
    {
        ReadOnlySpan<byte> id = "SIIRTC_V"u8;
        for (int i = 0; i + id.Length <= rom.Length; i += 4)
            if (rom[i] == (byte)'S' && rom[i..].StartsWith(id)) return true;
        return gameCode.StartsWith("AXV", StringComparison.Ordinal) || gameCode.StartsWith("AXP", StringComparison.Ordinal)
            || gameCode.StartsWith("BPE", StringComparison.Ordinal) || gameCode.StartsWith("BPR", StringComparison.Ordinal)
            || gameCode.StartsWith("BPG", StringComparison.Ordinal);
    }

    /// <summary>The backup memory, from the ID string the save library left in the ROM.</summary>
    public SaveType SaveType { get; }

    /// <summary>The backup memory itself, or null without one.</summary>
    public ISaveChip? SaveChip { get; }

    public GamePlatform Platform => GamePlatform.GameBoyAdvance;
    public string RomExtension => ".gba";

    /// <summary>True when a save chip or a clock was detected: the apps then load and write the game's .sav file.</summary>
    public bool HasBattery => SaveChip is not null || Clock is not null;

    /// <summary>True when the chip's data or the clock (a time or control register the game set) changed.</summary>
    public bool SaveDirty
    {
        get => (SaveChip?.Dirty ?? false) || (Clock?.Dirty ?? false);
        set
        {
            if (SaveChip is not null) SaveChip.Dirty = value;
            if (Clock is not null) Clock.Dirty = value;
        }
    }

    /// <summary>
    /// The chip's data (empty for an EEPROM of unknown size never written), then, with a clock, mGBA's RTC footer:
    /// a game pak with a clock always has something to save.
    /// </summary>
    public byte[] ExportSaveData()
    {
        byte[] chip = SaveChip?.Export() ?? [];
        if (Clock is null) return chip;
        var data = new byte[chip.Length + RtcClock.FooterLength];
        chip.CopyTo(data, 0);
        Clock.WriteFooter(data.AsSpan(chip.Length));
        return data;
    }

    /// <summary>
    /// Loads a .sav: with a clock, a file exactly one of the chip's sizes plus 16 bytes ends with mGBA's RTC footer,
    /// which sets the clock; the chip gets only its own bytes. Other files go to the chip whole, and the clock keeps
    /// the host's time.
    /// </summary>
    public void ImportSaveData(ReadOnlySpan<byte> data)
    {
        if (Clock is not null && data.Length >= RtcClock.FooterLength && IsChipSize(data.Length - RtcClock.FooterLength))
        {
            int chip = data.Length - RtcClock.FooterLength;
            Clock.ReadFooter(data[chip..]);
            data = data[..chip];
        }
        if (data.Length > 0) SaveChip?.Import(data);
    }

    /// <summary>
    /// True when a .sav of <paramref name="length"/> bytes is the whole chip: 0 without one, and either EEPROM size or
    /// 0 for an EEPROM (one of unknown size never written saves only the footer).
    /// </summary>
    private bool IsChipSize(int length) => SaveChip switch
    {
        null => length == 0,
        Eeprom => length is 0 or Eeprom.SmallSize or Eeprom.LargeSize,
        Sram => length == Sram.Size,
        Flash flash => length == (flash.Type == SaveType.Flash128 ? 2 : 1) * Flash.BankSize,
        _ => false,
    };

    // GBATEK "GBA Cart Backup IDs": the string sits at a word-aligned offset. FRAM ("SRAM_F_V") works like SRAM.
    private static readonly (byte[] Id, SaveType Type)[] SaveIds =
    [
        ("EEPROM_V"u8.ToArray(), SaveType.Eeprom),
        ("SRAM_V"u8.ToArray(), SaveType.Sram),
        ("SRAM_F_V"u8.ToArray(), SaveType.Sram),
        ("FLASH_V"u8.ToArray(), SaveType.Flash64),
        ("FLASH512_V"u8.ToArray(), SaveType.Flash64),
        ("FLASH1M_V"u8.ToArray(), SaveType.Flash128),
    ];

    /// <summary>The save type named by the first backup ID string at a word-aligned offset; <see cref="SaveType.None"/> without one.</summary>
    public static SaveType DetectSaveType(ReadOnlySpan<byte> rom)
    {
        for (int i = 0; i + 6 <= rom.Length; i += 4)
        {
            byte first = rom[i];
            if (first is not ((byte)'E' or (byte)'S' or (byte)'F')) continue;
            var rest = rom[i..];
            foreach (var (id, type) in SaveIds)
                if (rest.StartsWith(id)) return type;
        }
        return SaveType.None;
    }

    /// <summary>A new console starts: the chip forgets half-sent commands but keeps its data.</summary>
    internal void ResetSaveState()
    {
        switch (SaveChip)
        {
            case Flash flash: flash.ResetState(); break;
            case Eeprom eeprom: eeprom.ResetState(); break;
        }
    }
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
    public static GbaCartridge Load(byte[] rom, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(rom);
        if (!HasValidHeader(rom))
            throw new NotSupportedException("Not a Game Boy Advance ROM.");
        if (rom.Length > MaxRomSize)
            throw new NotSupportedException("The ROM is larger than 32 MiB, the most a Game Boy Advance game pak can hold.");
        return new GbaCartridge(rom, time ?? TimeProvider.System);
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
