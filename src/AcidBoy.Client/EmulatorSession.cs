using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;

namespace AcidBoy.Client;

/// <summary>A loaded ROM plus its battery save file, and the emulator running it.</summary>
public sealed class EmulatorSession
{
    private EmulatorOptions _options;
    private GameBoyOptions? _gameBoyOptions; // TEMP(facade): set by the GameBoyOptions members, used instead of _options

    /// <summary>Loads a ROM file; the save sits next to it with <paramref name="saveExtension"/>.</summary>
    /// <param name="saveExtension">Save file extension; the second copy of a game in a two-game link uses ".2.sav".</param>
    /// <param name="factory">Picks the core; <see cref="Emulators.Default"/> when null.</param>
    /// <exception cref="NotSupportedException">No core recognizes the ROM, or its cartridge isn't supported.</exception>
    public EmulatorSession(string romPath, EmulatorOptions options, string saveExtension = ".sav", EmulatorFactory? factory = null)
        : this(File.ReadAllBytes(romPath), Path.ChangeExtension(romPath, saveExtension), options, null, factory, romPath)
    {
    }

    /// <summary>
    /// Loads a ROM from memory with its save at <paramref name="savePath"/>, for apps that keep ROMs
    /// and saves in their own storage (the mobile app). The save's folder is created on the first write.
    /// </summary>
    /// <param name="factory">Picks the core; <see cref="Emulators.Default"/> when null.</param>
    /// <exception cref="NotSupportedException">No core recognizes the ROM, or its cartridge isn't supported.</exception>
    public EmulatorSession(byte[] rom, string savePath, EmulatorOptions options, EmulatorFactory? factory = null)
        : this(rom, savePath, options, null, factory, romPath: null)
    {
    }

    // TEMP(facade): Game Boy options, until the desktop and mobile apps move to EmulatorOptions.
    public EmulatorSession(string romPath, GameBoyOptions options, string saveExtension = ".sav")
        : this(File.ReadAllBytes(romPath), Path.ChangeExtension(romPath, saveExtension), new EmulatorOptions(), options, null, romPath)
    {
    }

    // TEMP(facade): Game Boy options, until the desktop and mobile apps move to EmulatorOptions.
    public EmulatorSession(byte[] rom, string savePath, GameBoyOptions options)
        : this(rom, savePath, new EmulatorOptions(), options, null, romPath: null)
    {
    }

    private EmulatorSession(byte[] rom, string savePath, EmulatorOptions options, GameBoyOptions? gameBoyOptions,
        EmulatorFactory? factory, string? romPath)
    {
        _options = options;
        _gameBoyOptions = gameBoyOptions;
        RomPath = romPath;
        SavePath = savePath;
        (Core, Media) = (factory ?? Emulators.Default).Load(rom);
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

    // TEMP(facade): the Game Boy behind the facade, until the desktop and mobile apps move to it.
    public GameBoy GameBoy => Emulator as GameBoy ?? throw new InvalidOperationException("This session is not a Game Boy game.");

    // TEMP(facade): the Game Boy cartridge behind the facade, until the desktop and mobile apps move to it.
    public Cartridge Cartridge => Media as Cartridge ?? throw new InvalidOperationException("This session is not a Game Boy game.");

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Media.Title) ? Media.Title
        : RomPath is not null ? Path.GetFileNameWithoutExtension(RomPath)
        : "Game";

    /// <summary>Power-cycles the console, optionally with new options (e.g. a different hardware model). The save stays.</summary>
    public void Reset(EmulatorOptions? options = null)
    {
        if (options is not null)
        {
            _options = options;
            _gameBoyOptions = null;
        }
        Emulator = CreateEmulator();
    }

    // TEMP(facade): Game Boy options, until the desktop and mobile apps move to EmulatorOptions.
    public void Reset(GameBoyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _gameBoyOptions = options;
        Emulator = CreateEmulator();
    }

    private IEmulator CreateEmulator() =>
        _gameBoyOptions is { } gameBoy && Media is Cartridge cartridge // TEMP(facade)
            ? new GameBoy(cartridge, gameBoy)
            : Core.Create(Media, _options);

    /// <summary>
    /// Writes battery-backed state to disk if it changed since the last save. <paramref name="force"/>
    /// saves regardless, which keeps the RTC timestamp current when the game is closed.
    /// </summary>
    public void SaveIfDirty(bool force = false)
    {
        if (!Media.HasBattery || (!Media.SaveDirty && !force)) return;
        try
        {
            if (Path.GetDirectoryName(SavePath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllBytes(SavePath, Media.ExportSaveData());
            Media.SaveDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Failed to write save file '{SavePath}': {ex.Message}");
        }
    }
}
