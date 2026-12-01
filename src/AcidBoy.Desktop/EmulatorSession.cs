using AcidBoy.Core;
using AcidBoy.Core.Cartridges;

namespace AcidBoy.Desktop;

/// <summary>A loaded ROM plus its battery save file.</summary>
internal sealed class EmulatorSession
{
    private GameBoyOptions _options;

    /// <param name="saveExtension">Save file extension; the second copy of a game in a two-game link uses ".2.sav".</param>
    public EmulatorSession(string romPath, GameBoyOptions options, string saveExtension = ".sav")
    {
        _options = options;
        RomPath = romPath;
        SavePath = Path.ChangeExtension(romPath, saveExtension);
        Cartridge = Cartridge.Load(romPath);
        RomSha1 = System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(romPath));

        if (Cartridge.HasBattery && File.Exists(SavePath))
            Cartridge.ImportSaveData(File.ReadAllBytes(SavePath));

        GameBoy = new GameBoy(Cartridge, options);
    }

    public string RomPath { get; }
    public string SavePath { get; }
    public Cartridge Cartridge { get; }

    /// <summary>SHA-1 of the ROM file as stored on disk; identifies the exact game and revision online.</summary>
    public byte[] RomSha1 { get; }
    public GameBoy GameBoy { get; private set; }

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Cartridge.Header.Title) ? Path.GetFileNameWithoutExtension(RomPath) : Cartridge.Header.Title;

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
            File.WriteAllBytes(SavePath, Cartridge.ExportSaveData());
            Cartridge.RamDirty = false;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Failed to write save file '{SavePath}': {ex.Message}");
        }
    }
}
