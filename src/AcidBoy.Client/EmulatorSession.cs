using AcidBoy.Core;

namespace AcidBoy.Client;

/// <summary>A loaded ROM plus its battery save file, and the emulator running it.</summary>
public sealed class EmulatorSession
{
    private EmulatorOptions _options;
    private readonly byte[] _rom;
    private readonly EmulatorFactory _factory;

    /// <summary>Loads a ROM file; the save sits next to it with <paramref name="saveExtension"/>.</summary>
    /// <param name="saveExtension">Save file extension; the second copy of a game in a two-game link uses ".2.sav".</param>
    /// <param name="factory">Picks the core; <see cref="Emulators.Default"/> when null.</param>
    /// <exception cref="NotSupportedException">No core recognizes the ROM, or its cartridge isn't supported.</exception>
    public EmulatorSession(string romPath, EmulatorOptions options, string saveExtension = ".sav", EmulatorFactory? factory = null)
        : this(File.ReadAllBytes(romPath), Path.ChangeExtension(romPath, saveExtension), options, factory, romPath)
    {
    }

    /// <summary>
    /// Loads a ROM from memory with its save at <paramref name="savePath"/>, for apps that keep ROMs
    /// and saves in their own storage (the mobile app). The save's folder is created on the first write.
    /// </summary>
    /// <param name="factory">Picks the core; <see cref="Emulators.Default"/> when null.</param>
    /// <exception cref="NotSupportedException">No core recognizes the ROM, or its cartridge isn't supported.</exception>
    public EmulatorSession(byte[] rom, string savePath, EmulatorOptions options, EmulatorFactory? factory = null)
        : this(rom, savePath, options, factory, romPath: null)
    {
    }

    private EmulatorSession(byte[] rom, string savePath, EmulatorOptions options, EmulatorFactory? factory, string? romPath)
    {
        _options = options;
        _rom = rom;
        _factory = factory ?? Emulators.Default;
        RomPath = romPath;
        SavePath = savePath;
        (Core, Media) = _factory.Load(rom);
        RomSha1 = System.Security.Cryptography.SHA1.HashData(rom);

        if (Media.HasBattery && File.Exists(SavePath))
            Media.ImportSaveData(File.ReadAllBytes(SavePath));

        Emulator = CreateEmulator();
    }

    /// <summary>The ROM file, or null when the ROM was loaded from memory.</summary>
    public string? RomPath { get; }
    public string SavePath { get; }

    /// <summary>The core that recognized the ROM.</summary>
    public IEmulatorCore Core { get; }

    /// <summary>The cartridge, with its battery-backed state; it outlives <see cref="Reset"/>.</summary>
    public IGameMedia Media { get; }

    /// <summary>The console running the game; <see cref="Reset"/> replaces it.</summary>
    public IEmulator Emulator { get; private set; }

    /// <summary>SHA-1 of the ROM as stored on disk; identifies the exact game and revision online.</summary>
    public byte[] RomSha1 { get; }

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Media.Title) ? Media.Title
        : RomPath is not null ? Path.GetFileNameWithoutExtension(RomPath)
        : "Game";

    /// <summary>Power-cycles the console, optionally with new options (e.g. a different hardware model). The save stays.</summary>
    public void Reset(EmulatorOptions? options = null)
    {
        if (options is not null) _options = options;
        Emulator = CreateEmulator();
    }

    private IEmulator CreateEmulator() => Core.Create(Media, _options);

    /// <summary>
    /// A new console of the same game and options with a cartridge of its own, empty and never written to a file: the
    /// hidden copy of a partner's console in a mirrored network link, which loads the partner's state (battery save
    /// included) without touching this session's save.
    /// </summary>
    public IEmulator CreateCopy()
    {
        var (core, media) = _factory.Load(_rom);
        return core.Create(media, _options);
    }

    /// <summary>
    /// Writes battery-backed state to disk if it changed since the last save. <paramref name="force"/>
    /// saves regardless, which keeps the RTC timestamp current when the game is closed.
    /// </summary>
    public void SaveIfDirty(bool force = false)
    {
        if (!Media.HasBattery || (!Media.SaveDirty && !force)) return;
        try
        {
            byte[] data = Media.ExportSaveData();
            if (data.Length == 0) return; // nothing to save yet (a GBA EEPROM of unknown size never written)
            if (Path.GetDirectoryName(SavePath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllBytes(SavePath, data);
            Media.SaveDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Failed to write save file '{SavePath}': {ex.Message}");
        }
    }
}
