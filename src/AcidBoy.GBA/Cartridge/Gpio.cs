using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>A chip wired to the game pak's GPIO pins, such as the <see cref="Rtc"/>.</summary>
internal interface IGpioChip
{
    /// <summary>The levels of the four pins changed (bit n = pin n), or may have: a data or direction write.</summary>
    void PinsChanged(int pins);

    /// <summary>The levels the chip drives on the pins the GBA reads (bit n = pin n); other pins read low.</summary>
    int Output { get; }
}

/// <summary>
/// The game pak's 4-bit GPIO port (GBATEK "GBA Cart I/O Port (GPIO)"), in the ROM chip at 0x080000C4 (data),
/// 0x080000C6 (direction, 1 = the GBA drives the pin) and 0x080000C8 (control, bit 0: readable). The data latch
/// keeps all four bits whatever the direction; a pin reads the latch while the GBA drives it and the chip's level
/// otherwise. Reads have no side effects, so <see cref="GbaBus.Peek"/> can go through them.
/// </summary>
public sealed class Gpio : IGpioDevice
{
    public const uint DataOffset = 0xC4, DirectionOffset = 0xC6, ControlOffset = 0xC8;

    private readonly IGpioChip _chip;
    private int _data, _direction, _control;

    internal Gpio(IGpioChip chip) => _chip = chip;

    /// <summary>A port with the game pak's real-time clock on it (SCK, SIO, CS on pins 0-2).</summary>
    public Gpio(Rtc rtc) : this((IGpioChip)rtc) { }

    public bool ReadEnabled => (_control & 1) != 0;

    /// <summary>The pin levels: the latch on pins the GBA drives, the chip's output on the others.</summary>
    public int Pins => (_data & _direction | _chip.Output & ~_direction) & 0xF;

    public ushort Read(uint offset) => offset switch
    {
        DataOffset => (ushort)Pins,
        DirectionOffset => (ushort)_direction,
        ControlOffset => (ushort)_control,
        _ => 0,
    };

    /// <summary>The port's latches; the chip on it saves its own state.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("GPIO", 1);
        writer.Write(_data);
        writer.Write(_direction);
        writer.Write(_control);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("GPIO", 1);
        _data = reader.ReadInt32() & 0xF;
        _direction = reader.ReadInt32() & 0xF;
        _control = reader.ReadInt32() & 1;
        reader.EndChunk();
    }

    public void Write(uint offset, ushort value)
    {
        switch (offset)
        {
            case DataOffset:
                _data = value & 0xF;
                _chip.PinsChanged(Pins);
                break;
            case DirectionOffset:
                _direction = value & 0xF;
                _chip.PinsChanged(Pins);
                break;
            case ControlOffset:
                _control = value & 1;
                break;
        }
    }
}
