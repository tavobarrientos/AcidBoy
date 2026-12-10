using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>
/// The Game Boy Advance core. Not in <c>Emulators.Default</c> yet (phase 3 has no tile video, audio or saves);
/// the desktop's <c>--experimental-gba</c> uses it. CONTRACT (phase 3, T0); task T2 implements it.
/// </summary>
public sealed class GbaCore : IEmulatorCore
{
    public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;

    /// <summary>A GBA ROM header: at least 0xC0 bytes, 0x96 at 0xB2 and a valid complement check at 0xBD.</summary>
    public bool Recognizes(ReadOnlySpan<byte> rom) => GbaCartridge.HasValidHeader(rom);

    public IGameMedia Load(byte[] rom, TimeProvider? time = null) => GbaCartridge.Load(rom, time);

    public IEmulator Create(IGameMedia media, EmulatorOptions options)
    {
        if (media is not GbaCartridge cartridge)
            throw new ArgumentException("Not a Game Boy Advance cartridge.", nameof(media));
        return new GameBoyAdvance(cartridge, options);
    }
}
