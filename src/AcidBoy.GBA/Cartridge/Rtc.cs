using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>
/// The game pak's Seiko S-3511 real-time clock (GBATEK "GBA Cart Real-Time Clock (RTC)" and, for the serial
/// protocol and registers it shares, "DS Real-Time Clock (RTC)"), on the GPIO pins: SCK (pin 0), SIO (pin 1) and
/// CS (pin 2).
/// </summary>
/// <remarks>
/// <para>A transfer starts when CS goes high and ends when it goes low. While CS is high the chip samples SIO on each
/// rising SCK edge and, when it answers, presents its next bit on the falling edge. Every byte, the command
/// included, travels LSB first ("Fwd" in GBATEK): the command is <c>0110</c> in bits 0-3, the register in bits 4-6
/// and the direction in bit 7 (1 = read). Games that follow Seiko's MSB-first commands send the same bits as
/// 0x60-0x67 shifted out from bit 7, which arrives as the same value.</para>
/// <para>Registers: 0 force reset (any access), 2 date and time (7 bytes: year, month, day, day of week, hour,
/// minute, second, BCD), 3 force IRQ (any access; ignored), 4 control (1 byte), 6 time (3 bytes). 1, 5 and 7 read
/// 0xFF and ignore writes. The hour has the PM flag in bit 7, read only in 24-hour mode (GBATEK "DS Real-Time
/// Clock": "PM=1 if hour = 12h..23h"); the day of the week counts from Sunday = 0.</para>
/// <para>The emulated game pak always has a healthy battery: control starts at 0x40 (24-hour mode, power-off flag
/// clear), as mGBA starts it. The power-off flag clears when the control register is read (GBATEK "GBA Cart
/// Real-Time Clock": "auto cleared on read"). The clock itself always runs from
/// <see cref="TimeProvider.GetLocalNow"/>: a date or time the game writes is kept as an offset from it in the
/// cartridge's <see cref="RtcClock"/>, with the control register, so both survive a reset of the console and go
/// into the .sav. The chip's reset command clears that offset and the control register instead of going back to 2000-01-01 as the
/// real chip does, so a game that resets the chip still sees the real time.</para>
/// </remarks>
public sealed class Rtc : IGpioChip
{
    public const int Sck = 1, Sio = 2, Cs = 4;

    /// <summary>
    /// A healthy chip in 24-hour mode, GBATEK's "(usually 1)" for bit 6; mGBA starts its RTC the same way
    /// (<c>hw->rtc.control = 0x40</c> in src/gba/cart/gpio.c). After a battery failure it would be 0x82.
    /// </summary>
    public const byte PowerOnControl = 0x40;

    public const byte PowerOffFlag = 0x80, Hour24Flag = 0x40;
    private const byte WritableControl = 0x6A; // bits 1, 3, 5 and 6

    private const int CmdReset = 0, CmdDateTime = 2, CmdForceIrq = 3, CmdControl = 4, CmdTime = 6;

    private enum Phase { Idle, Command, Receive, Send, Ignore }

    private readonly RtcClock _clock;
    private readonly byte[] _buffer = new byte[7];
    private Phase _phase;
    private bool _sck, _cs;
    private int _bit, _shift, _register, _index, _length;
    private int _output;

    /// <summary>A chip counting <paramref name="clock"/>, the cartridge's.</summary>
    public Rtc(RtcClock clock) => _clock = clock;

    /// <summary>A chip with a clock of its own (for tests).</summary>
    public Rtc(TimeProvider time) : this(new RtcClock(time))
    {
    }

    /// <summary>The control register (GBATEK "Control Register"): bit 6 = 24-hour mode, bit 7 = power was lost.</summary>
    public byte Control
    {
        get => _clock.Control;
        internal set => _clock.Control = value;
    }

    /// <summary>The time the chip counts: the host's local time plus what the game set.</summary>
    public DateTime Now => _clock.Now;

    int IGpioChip.Output => _output;

    /// <summary>True while a command is being sent or answered (for tests).</summary>
    internal bool InTransfer => _phase is Phase.Command or Phase.Receive or Phase.Send;

    void IGpioChip.PinsChanged(int pins)
    {
        bool sck = (pins & Sck) != 0, cs = (pins & Cs) != 0;
        bool rising = sck && !_sck, falling = !sck && _sck;
        bool selected = cs && _cs;
        _sck = sck;
        _cs = cs;

        if (!cs)
        {
            _phase = Phase.Idle;
            _output = 0;
            return;
        }
        if (!selected)
        {
            _phase = Phase.Command; // CS just went high: a command byte follows
            _bit = _shift = 0;
            return;
        }

        if (_phase == Phase.Send)
        {
            if (rising && ++_bit == 8)
            {
                _bit = 0;
                _index++;
            }
            else if (falling) PresentBit();
            return;
        }
        if (rising && _phase != Phase.Idle)
        {
            _shift |= (pins & Sio) >> 1 << _bit;
            if (++_bit == 8)
            {
                int value = _shift;
                _bit = _shift = 0;
                ByteReceived(value);
            }
        }
    }

    /// <summary>
    /// The transfer in progress, the control register and the game's adjustment of the clock (an offset from the
    /// host's time, so a state loaded later shows the time then, plus the game's adjustment).
    /// </summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("RTC ", 1);
        writer.Write(_buffer);
        writer.Write((int)_phase);
        writer.Write(_sck);
        writer.Write(_cs);
        writer.Write(_bit);
        writer.Write(_shift);
        writer.Write(_register);
        writer.Write(_index);
        writer.Write(_length);
        writer.Write(_output);
        writer.Write(_clock.Offset.Ticks);
        writer.Write(Control);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("RTC ", 1);
        reader.ReadInto<byte>(_buffer);
        int phase = reader.ReadInt32();
        _phase = phase is >= (int)Phase.Idle and <= (int)Phase.Ignore ? (Phase)phase : Phase.Idle;
        _sck = reader.ReadBool();
        _cs = reader.ReadBool();
        _bit = reader.ReadInt32() & 7;
        _shift = reader.ReadInt32() & 0xFF;
        _register = reader.ReadInt32() & 7;
        int index = reader.ReadInt32();
        _length = Math.Clamp(reader.ReadInt32(), 0, _buffer.Length);
        // Sending may run past the answer (it reads 0xFF there); receiving stays inside the buffer.
        _index = _phase == Phase.Receive ? Math.Clamp(index, 0, Math.Max(_length - 1, 0)) : Math.Max(index, 0);
        _output = reader.ReadInt32() & Sio;
        _clock.Offset = TimeSpan.FromTicks(reader.ReadInt64());
        Control = reader.ReadByte();
        reader.EndChunk();
    }

    private void PresentBit()
    {
        int value = _index < _length ? _buffer[_index] : 0xFF;
        _output = (value >> _bit & 1) << 1;
    }

    private void ByteReceived(int value)
    {
        if (_phase == Phase.Receive)
        {
            _buffer[_index++] = (byte)value;
            if (_index == _length)
            {
                Apply();
                _phase = Phase.Ignore;
            }
            return;
        }
        if (_phase != Phase.Command) return;

        if ((value & 0xF) != 0x6)
        {
            _phase = Phase.Ignore; // not a command
            return;
        }
        _register = value >> 4 & 7;
        bool read = (value & 0x80) != 0;
        _index = 0;
        _length = _register switch
        {
            CmdControl => 1,
            CmdDateTime => 7,
            CmdTime => 3,
            _ => 0,
        };

        if (_register == CmdReset)
        {
            Reset();
            _phase = Phase.Ignore;
        }
        else if (read)
        {
            Latch();
            _phase = Phase.Send;
            PresentBit();
        }
        else _phase = _length > 0 ? Phase.Receive : Phase.Ignore; // force IRQ and the alarm registers do nothing
    }

    /// <summary>GBATEK "Force Reset/Irq Registers": every register clears. The clock keeps the host's time (see remarks).</summary>
    private void Reset()
    {
        Control = 0;
        _clock.Offset = TimeSpan.Zero;
    }

    private void Latch()
    {
        switch (_register)
        {
            case CmdControl:
                _buffer[0] = Control;
                Control &= unchecked((byte)~PowerOffFlag); // auto cleared on read
                break;
            case CmdDateTime:
            {
                var now = Now;
                _buffer[0] = Bcd(now.Year % 100);
                _buffer[1] = Bcd(now.Month);
                _buffer[2] = Bcd(now.Day);
                _buffer[3] = (byte)now.DayOfWeek;
                LatchTime(now, 4);
                break;
            }
            case CmdTime:
                LatchTime(Now, 0);
                break;
            default:
                _length = 0; // 1, 5 and 7 read 0xFF
                break;
        }
    }

    private void LatchTime(DateTime now, int at)
    {
        int hour = now.Hour;
        int shown = (Control & Hour24Flag) != 0 ? hour : hour % 12;
        _buffer[at] = (byte)(Bcd(shown) | (hour >= 12 ? 0x80 : 0));
        _buffer[at + 1] = Bcd(now.Minute);
        _buffer[at + 2] = Bcd(now.Second);
    }

    private void Apply()
    {
        switch (_register)
        {
            case CmdControl:
                Control = (byte)(Control & PowerOffFlag | _buffer[0] & WritableControl);
                break;
            case CmdDateTime:
            {
                int year = FromBcd(_buffer[0]), month = FromBcd(_buffer[1] & 0x1F), day = FromBcd(_buffer[2] & 0x3F);
                if (year < 0 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(2000 + year, month)) return;
                SetTime(new DateTime(2000 + year, month, day), 4);
                break;
            }
            case CmdTime:
                SetTime(Now.Date, 0);
                break;
        }
    }

    /// <summary>Sets the clock to <paramref name="date"/> at the hour, minute and second in the buffer; an invalid time is ignored.</summary>
    private void SetTime(DateTime date, int at)
    {
        int hour = FromBcd(_buffer[at] & 0x3F), minute = FromBcd(_buffer[at + 1] & 0x7F), second = FromBcd(_buffer[at + 2] & 0x7F);
        if ((Control & Hour24Flag) == 0)
        {
            if (hour is < 0 or > 11) return;
            if ((_buffer[at] & 0x80) != 0) hour += 12;
        }
        if (hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 59) return;
        var target = date.AddHours(hour).AddMinutes(minute).AddSeconds(second);
        _clock.Set(target);
    }

    private static byte Bcd(int value) => RtcClock.Bcd(value);

    private static int FromBcd(int value) => RtcClock.FromBcd(value);
}
