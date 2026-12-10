using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>A Game Boy Advance game pak. CONTRACT (phase 3, T0); task T2 implements it (no saves until phase 6).</summary>
public sealed class GbaCartridge : IGameMedia
{
    public const int HeaderSize = 0xC0;
    public const int MaxRomSize = 32 * 1024 * 1024;

    private GbaCartridge(byte[] rom)
    {
        Rom = rom;
    }

    /// <summary>The ROM as loaded.</summary>
    public byte[] Rom { get; }

    public string Title => throw new NotImplementedException("T2: GbaCartridge");
    public GamePlatform Platform => GamePlatform.GameBoyAdvance;
    public string RomExtension => ".gba";
    public bool HasBattery => false;
    public bool SaveDirty { get; set; }
    public byte[] ExportSaveData() => [];
    public void ImportSaveData(ReadOnlySpan<byte> data) { }
    public bool RumbleActive => false;

    /// <summary>True for a GBA header: see <see cref="GbaCore.Recognizes"/>.</summary>
    public static bool HasValidHeader(ReadOnlySpan<byte> rom) => throw new NotImplementedException("T2: GbaCartridge");

    /// <exception cref="NotSupportedException">The ROM isn't a GBA ROM or is larger than 32 MiB.</exception>
    public static GbaCartridge Load(byte[] rom) => throw new NotImplementedException("T2: GbaCartridge");
}
