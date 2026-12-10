using AcidBoy.Core;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;

namespace AcidBoy.GB;

/// <summary>The Game Boy, Game Boy Color and Super Game Boy, as an <see cref="IEmulatorCore"/>.</summary>
public sealed class GameBoyCore : IEmulatorCore
{
    public ConsoleFamily Family => ConsoleFamily.GameBoy;

    /// <summary>True when the ROM holds a whole header with the Nintendo logo at 0x104, as every licensed cartridge does.</summary>
    public bool Recognizes(ReadOnlySpan<byte> rom) =>
        rom.Length >= 0x150 &&
        rom.Slice(CartridgeHeader.LogoOffset, CartridgeHeader.NintendoLogo.Length).SequenceEqual(CartridgeHeader.NintendoLogo);

    /// <summary>Loads the cartridge, as <see cref="Cartridge.Load(byte[], TimeProvider?)"/> does.</summary>
    public IGameMedia Load(byte[] rom, TimeProvider? time = null) => Cartridge.Load(rom, time);

    /// <summary>Powers on a <see cref="GameBoy"/> for a cartridge this core loaded; the cartridge keeps its RAM.</summary>
    /// <exception cref="ArgumentException">The media did not come from a Game Boy core.</exception>
    public IEmulator Create(IGameMedia media, EmulatorOptions options)
    {
        if (media is not Cartridge cartridge)
            throw new ArgumentException("Not a Game Boy cartridge.", nameof(media));
        return new GameBoy(cartridge, ToGameBoyOptions(options));
    }

    /// <summary>The <see cref="GameBoyOptions"/> for facade options; an unknown model name means auto.</summary>
    public static GameBoyOptions ToGameBoyOptions(EmulatorOptions options) => new()
    {
        Model = HardwareModel.Parse(options.Model),
        SgbBorder = options.SgbBorder,
        AudioSampleRate = options.AudioSampleRate,
    };
}
