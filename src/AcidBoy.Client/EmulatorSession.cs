using AcidBoy.Core;
using AcidBoy.Core.Cartridges;

namespace AcidBoy.Client;

/// <summary>A loaded ROM plus its battery save file.</summary>
public sealed class EmulatorSession
{
    private GameBoyOptions _options;

    /// <summary>Loads a ROM file; the save sits next to it with <paramref name="saveExtension"/>.</summary>
    /// <param name="saveExtension">Save file extension; the second copy of a game in a two-game link uses ".2.sav".</param>
    public EmulatorSession(string romPath, GameBoyOptions options, string saveExtension = ".sav")
        : this(File.ReadAllBytes(romPath), Path.ChangeExtension(romPath, saveExtension), options, romPath)
    {
    }

    /// <summary>
    /// Loads a ROM from memory with its save at <paramref name="savePath"/>, for apps that keep ROMs
    /// and saves in their own storage (the mobile app). The save's folder is created on the first write.
    /// </summary>
    public EmulatorSession(byte[] rom, string savePath, GameBoyOptions options)
        : this(rom, savePath, options, romPath: null)
    {
    }

    private EmulatorSession(byte[] rom, string savePath, GameBoyOptions options, string? romPath)
    {
        _options = options;
        RomPath = romPath;
        SavePath = savePath;
        Cartridge = Cartridge.Load(rom);
        RomSha1 = System.Security.Cryptography.SHA1.HashData(rom);

        if (Cartridge.HasBattery && File.Exists(SavePath))
            Cartridge.ImportSaveData(File.ReadAllBytes(SavePath));

        GameBoy = new GameBoy(Cartridge, options);
    }

    /// <summary>The ROM file, or null when the ROM was loaded from memory.</summary>
    public string? RomPath { get; }
    public string SavePath { get; }
    public Cartridge Cartridge { get; }

    /// <summary>SHA-1 of the ROM as stored on disk; identifies the exact game and revision online.</summary>
    public byte[] RomSha1 { get; }
    public GameBoy GameBoy { get; private set; }

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Cartridge.Header.Title) ? Cartridge.Header.Title
        : RomPath is not null ? Path.GetFileNameWithoutExtension(RomPath)
        : "Game";

    /// <summary>Power-cycles the console, optionally with new options (e.g. a different hardware model).</summary>
    public void Reset(GameBoyOptions? options = null)
    {
        if (options is not null) _options = options;
        GameBoy = new GameBoy(Cartridge, _options);
    }

    /// <summary>
    /// Writes battery-backed state to disk if it changed since the last save. <paramref name="force"/>
    /// saves regardless, which keeps the RTC timestamp current when the game is closed.
    /// </summary>
    public void SaveIfDirty(bool force = false)
    {
        if (!Cartridge.HasBattery || (!Cartridge.RamDirty && !force)) return;
        try
        {
            if (Path.GetDirectoryName(SavePath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllBytes(SavePath, Cartridge.ExportSaveData());
            Cartridge.RamDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Failed to write save file '{SavePath}': {ex.Message}");
        }
    }
}
