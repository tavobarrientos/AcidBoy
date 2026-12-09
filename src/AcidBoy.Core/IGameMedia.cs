namespace AcidBoy.Core;

/// <summary>
/// A loaded game: the cartridge with its ROM and battery-backed state. It outlives the emulators made from it,
/// so a reset keeps the save.
/// </summary>
public interface IGameMedia
{
    /// <summary>The title in the ROM header, such as "POKEMON RED".</summary>
    string Title { get; }

    /// <summary>The console the game is made for.</summary>
    GamePlatform Platform { get; }

    /// <summary>The usual file extension for this ROM, with its dot: ".gb", ".gbc" or ".gba".</summary>
    string RomExtension { get; }

    /// <summary>True when the cartridge has battery-backed state that should be persisted.</summary>
    bool HasBattery { get; }

    /// <summary>Set whenever battery-backed state changes; the frontend clears it after saving.</summary>
    bool SaveDirty { get; set; }

    /// <summary>Serializes battery-backed state in the conventional <c>.sav</c> layout.</summary>
    byte[] ExportSaveData();

    /// <summary>Restores state produced by <see cref="ExportSaveData"/> (or another emulator's .sav).</summary>
    void ImportSaveData(ReadOnlySpan<byte> data);

    /// <summary>True while the cartridge's rumble motor is switched on.</summary>
    bool RumbleActive { get; }
}
