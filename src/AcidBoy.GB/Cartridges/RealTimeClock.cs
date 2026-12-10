using AcidBoy.Core;
using System.Buffers.Binary;

namespace AcidBoy.GB.Cartridges;

/// <summary>
/// The MBC3 real-time clock: seconds, minutes, hours and a 9-bit day counter with halt and
/// day-carry flags. The game reads a latched copy of the registers (latched by writing 0 then 1
/// to 0x6000-0x7FFF).
///
/// The clock advances with emulated time, so it stays consistent with pause and fast-forward.
/// When a save is loaded, it catches up on the wall-clock time that passed since it was written.
/// </summary>
public sealed class RealTimeClock
{
    private const int DotsPerSecond = 4194304;

    /// <summary>Size of the VBA-M/BGB style RTC footer appended to the .sav file.</summary>
    public const int SaveFooterLength = 48;

    private int _seconds, _minutes, _hours, _days;
    private bool _halted, _dayCarry;
    private int _subSecondDots;
    private readonly byte[] _latched = new byte[5];

    public int Seconds => _seconds;
    public int Minutes => _minutes;
    public int Hours => _hours;
    public int Days => _days;
    public bool Halted => _halted;
    public bool DayCarry => _dayCarry;

    /// <summary>Saves every register, the latched copy and the time into the current second.</summary>
    internal void Save(StateWriter w)
    {
        w.BeginChunk("RTC ", 1);
        w.Write(_seconds);
        w.Write(_minutes);
        w.Write(_hours);
        w.Write(_days);
        w.Write(_halted);
        w.Write(_dayCarry);
        w.Write(_subSecondDots);
        w.Write(_latched);
        w.EndChunk();
    }

    /// <summary>Restores what <see cref="Save"/> wrote, with no catch-up on wall-clock time.</summary>
    internal void Load(StateReader r)
    {
        r.OpenChunk("RTC ", 1);
        _seconds = r.ReadInt32() & 0x3F;
        _minutes = r.ReadInt32() & 0x3F;
        _hours = r.ReadInt32() & 0x1F;
        _days = r.ReadInt32() & 0x1FF;
        _halted = r.ReadBool();
        _dayCarry = r.ReadBool();
        _subSecondDots = Math.Clamp(r.ReadInt32(), 0, DotsPerSecond - 1);
        r.ReadInto<byte>(_latched);
        r.EndChunk();
    }

    public void Tick(int dots)
    {
        if (_halted) return;
        _subSecondDots += dots;
        while (_subSecondDots >= DotsPerSecond)
        {
            _subSecondDots -= DotsPerSecond;
            IncrementSecond();
        }
    }

    /// <summary>Copies the live registers into the latched registers that the game reads.</summary>
    public void Latch()
    {
        for (int i = 0; i < 5; i++) _latched[i] = LiveRegister(i);
    }

    /// <summary>Reads latched register 0x08-0x0C (passed as index 0-4).</summary>
    public byte Read(int index) => _latched[index];

    /// <summary>Writes register 0x08-0x0C (passed as index 0-4).</summary>
    public void Write(int index, byte value)
    {
        switch (index)
        {
            case 0:
                _seconds = value & 0x3F;
                _subSecondDots = 0; // writing seconds resets the sub-second divider
                break;
            case 1: _minutes = value & 0x3F; break;
            case 2: _hours = value & 0x1F; break;
            case 3: _days = (_days & 0x100) | value; break;
            case 4:
                _days = (_days & 0xFF) | ((value & 0x01) << 8);
                _halted = (value & 0x40) != 0;
                _dayCarry = (value & 0x80) != 0;
                break;
        }
        _latched[index] = LiveRegister(index);
    }

    private byte LiveRegister(int index) => index switch
    {
        0 => (byte)_seconds,
        1 => (byte)_minutes,
        2 => (byte)_hours,
        3 => (byte)_days,
        _ => (byte)(((_days >> 8) & 0x01) | (_halted ? 0x40 : 0) | (_dayCarry ? 0x80 : 0)),
    };

    /// <summary>
    /// Counters wrap at their bit width; only the "real" limit (59/59/23) carries into the next
    /// field, which matches hardware when games write out-of-range values.
    /// </summary>
    private void IncrementSecond()
    {
        int old = _seconds;
        _seconds = (_seconds + 1) & 0x3F;
        if (old != 59) return;
        _seconds = 0;

        old = _minutes;
        _minutes = (_minutes + 1) & 0x3F;
        if (old != 59) return;
        _minutes = 0;

        old = _hours;
        _hours = (_hours + 1) & 0x1F;
        if (old != 23) return;
        _hours = 0;

        IncrementDay();
    }

    private void IncrementDay()
    {
        if (++_days > 0x1FF)
        {
            _days = 0;
            _dayCarry = true;
        }
    }

    /// <summary>Advances the clock by whole seconds (used to catch up after the emulator was closed).</summary>
    public void AdvanceSeconds(long seconds)
    {
        if (_halted || seconds <= 0) return;

        // Step one at a time while any register holds an out-of-range value.
        while (seconds > 0 && (_seconds >= 60 || _minutes >= 60 || _hours >= 24))
        {
            IncrementSecond();
            seconds--;
        }
        if (seconds == 0) return;

        long total = _seconds + 60L * (_minutes + 60L * (_hours + 24L * _days)) + seconds;
        _seconds = (int)(total % 60); total /= 60;
        _minutes = (int)(total % 60); total /= 60;
        _hours = (int)(total % 24); total /= 24;
        if (total > 0x1FF)
        {
            _dayCarry = true;
            total %= 0x200;
        }
        _days = (int)total;
    }

    /// <summary>Writes the 48-byte footer: 5 live registers, 5 latched (uint32 LE each), unix time (int64 LE).</summary>
    public void WriteFooter(Span<byte> destination, DateTimeOffset now)
    {
        for (int i = 0; i < 5; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination[(i * 4)..], LiveRegister(i));
            BinaryPrimitives.WriteUInt32LittleEndian(destination[(20 + i * 4)..], _latched[i]);
        }
        BinaryPrimitives.WriteInt64LittleEndian(destination[40..], now.ToUnixTimeSeconds());
    }

    /// <summary>Reads a 48-byte footer (or the older 44-byte variant with a 32-bit timestamp) and catches up.</summary>
    public void ReadFooter(ReadOnlySpan<byte> footer, DateTimeOffset now)
    {
        for (int i = 0; i < 5; i++)
            Write(i, (byte)BinaryPrimitives.ReadUInt32LittleEndian(footer[(i * 4)..]));
        for (int i = 0; i < 5; i++)
            _latched[i] = (byte)BinaryPrimitives.ReadUInt32LittleEndian(footer[(20 + i * 4)..]);

        long savedAt = footer.Length >= 48
            ? BinaryPrimitives.ReadInt64LittleEndian(footer[40..])
            : BinaryPrimitives.ReadUInt32LittleEndian(footer[40..]);
        AdvanceSeconds(now.ToUnixTimeSeconds() - savedAt);
    }
}
