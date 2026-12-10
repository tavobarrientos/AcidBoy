namespace AcidBoy.GBA;

/// <summary>
/// A device on the game pak's GPIO port (GBATEK "GBA Cart I/O Port (GPIO)"): 0x080000C4 data (bits 0-3),
/// 0x080000C6 direction (1 = the GBA drives the pin), 0x080000C8 control (bit 0: the port is readable; while it is
/// clear, reads give the ROM's bytes). CONTRACT (phase 5, T0).
/// </summary>
public interface IGpioDevice
{
    /// <summary>Control bit 0: reads of 0xC4-0xC9 come from the port instead of the ROM.</summary>
    bool ReadEnabled { get; }

    /// <summary>A halfword read at <paramref name="offset"/> (0xC4, 0xC6 or 0xC8) while <see cref="ReadEnabled"/>.</summary>
    ushort Read(uint offset);

    /// <summary>A halfword write at <paramref name="offset"/> (0xC4, 0xC6 or 0xC8); always reaches the port.</summary>
    void Write(uint offset, ushort value);
}
