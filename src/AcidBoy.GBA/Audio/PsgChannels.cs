using AcidBoy.Core;

namespace AcidBoy.GBA.Audio;

// The four Game Boy sound channels, adapted from the Game Boy core's (AcidBoy.GB/Audio/Channels.cs) for the GBA
// (GBATEK "GBA Sound Channel 1 - Tone & Sweep" to "... 4 - Noise"). Each channel runs lazily: Advance(cycles)
// catches it up by that many GBA cycles (16.78 MHz, four per Game Boy 4.19 MHz cycle). Registers are written as the
// Game Boy's NRxy bytes; Psg maps the GBA halfwords onto them. The channels are sealed and Output is not virtual,
// so the mixer's calls per sample are direct.

/// <summary>Shared length-counter handling for all four channels.</summary>
internal abstract class PsgChannel
{
    protected readonly int MaxLength;

    protected PsgChannel(int maxLength) => MaxLength = maxLength;

    /// <summary>The channel plays (SOUNDCNT_X bits 0-3).</summary>
    public bool Enabled;

    /// <summary>The channel's DAC is on: it contributes to the mix even while stopped.</summary>
    public bool DacEnabled;

    protected int LengthCounter;
    protected bool LengthEnabled;

    public void ClockLength()
    {
        if (LengthEnabled && LengthCounter > 0 && --LengthCounter == 0)
            Enabled = false;
    }

    /// <summary>
    /// Handles the NRx4 byte: length enable, the extra length clock quirk and triggering.
    /// <paramref name="nextStepClocksLength"/> is true when the next frame-sequencer step clocks length.
    /// </summary>
    protected void WriteControl(byte value, bool nextStepClocksLength)
    {
        bool wasLengthEnabled = LengthEnabled;
        LengthEnabled = (value & 0x40) != 0;

        // Enabling length during the first half of a length period clocks it once more.
        if (!nextStepClocksLength && !wasLengthEnabled && LengthEnabled && LengthCounter > 0)
        {
            if (--LengthCounter == 0 && (value & 0x80) == 0)
                Enabled = false;
        }

        if ((value & 0x80) != 0)
        {
            if (LengthCounter == 0)
            {
                LengthCounter = MaxLength;
                if (LengthEnabled && !nextStepClocksLength) LengthCounter--;
            }
            Trigger();
        }
    }

    protected abstract void Trigger();

    /// <summary>Writes the channel's state; each class level adds its own fields after its base's.</summary>
    public virtual void SaveState(StateWriter writer)
    {
        writer.Write(Enabled);
        writer.Write(DacEnabled);
        writer.Write(LengthCounter);
        writer.Write(LengthEnabled);
    }

    public virtual void LoadState(StateReader reader)
    {
        Enabled = reader.ReadBool();
        DacEnabled = reader.ReadBool();
        LengthCounter = Math.Clamp(reader.ReadInt32(), 0, MaxLength);
        LengthEnabled = reader.ReadBool();
    }

    public virtual void PowerOff()
    {
        Enabled = false;
        DacEnabled = false;
        LengthCounter = 0;
        LengthEnabled = false;
    }
}

/// <summary>Volume envelope shared by the square and noise channels.</summary>
internal abstract class PsgEnvelopeChannel : PsgChannel
{
    protected PsgEnvelopeChannel() : base(64) { }

    private int _initialVolume;
    private bool _increase;
    private int _period;
    private int _timer;
    protected int Volume;

    protected void WriteEnvelope(byte value)
    {
        _initialVolume = value >> 4;
        _increase = (value & 0x08) != 0;
        _period = value & 0x07;
        DacEnabled = (value & 0xF8) != 0;
        if (!DacEnabled) Enabled = false;
    }

    protected void TriggerEnvelope()
    {
        Volume = _initialVolume;
        _timer = _period == 0 ? 8 : _period;
    }

    public override void SaveState(StateWriter writer)
    {
        base.SaveState(writer);
        writer.Write(_initialVolume);
        writer.Write(_increase);
        writer.Write(_period);
        writer.Write(_timer);
        writer.Write(Volume);
    }

    public override void LoadState(StateReader reader)
    {
        base.LoadState(reader);
        _initialVolume = reader.ReadInt32() & 0xF;
        _increase = reader.ReadBool();
        _period = reader.ReadInt32() & 7;
        _timer = reader.ReadInt32();
        Volume = reader.ReadInt32() & 0xF;
    }

    public void ClockEnvelope()
    {
        if (_period == 0 || --_timer > 0) return;
        _timer = _period;
        if (_increase && Volume < 15) Volume++;
        else if (!_increase && Volume > 0) Volume--;
    }

    public override void PowerOff()
    {
        base.PowerOff();
        _initialVolume = 0;
        _increase = false;
        _period = 0;
        Volume = 0;
    }
}

/// <summary>Channels 1 and 2: a square wave with a selectable duty; channel 1 adds a frequency sweep.</summary>
internal sealed class PsgSquare : PsgEnvelopeChannel
{
    // One duty step lasts (2048 - frequency) x 4 Game Boy cycles: 131072 / (2048 - f) Hz for the 8 steps.
    private const int CyclesPerUnit = 16;

    // Duty bits per step, a byte per duty (12.5%, 25%, 50%, 75%), step 0 in bit 0.
    private static ReadOnlySpan<byte> DutyBits => [0b1000_0000, 0b1000_0001, 0b1110_0001, 0b0111_1110];

    private readonly bool _hasSweep;
    private int _duty;
    private int _dutyPosition;
    private int _frequency;
    private long _timer;

    private int _sweepPeriod;
    private bool _sweepNegate;
    private int _sweepShift;
    private int _sweepTimer;
    private int _shadowFrequency;
    private bool _sweepEnabled;
    private bool _negateUsed;

    public PsgSquare(bool hasSweep) => _hasSweep = hasSweep;

    public int Frequency => _frequency;

    /// <summary>The 4-bit level the channel outputs now (0 while stopped).</summary>
    public int Output => Enabled && ((DutyBits[_duty] >> _dutyPosition) & 1) != 0 ? Volume : 0;

    public void Advance(long cycles)
    {
        if (!Enabled) return;
        _timer -= cycles;
        if (_timer > 0) return;
        long period = (2048 - _frequency) * CyclesPerUnit;
        long steps = 1 + -_timer / period;
        _timer += steps * period;
        _dutyPosition = (int)((_dutyPosition + steps) & 7);
    }

    /// <summary>Writes NRx0-NRx4 (<paramref name="register"/> 0-4; 0 is the sweep, channel 1 only).</summary>
    public void Write(int register, byte value, bool nextStepClocksLength)
    {
        switch (register)
        {
            case 0:
                if (!_hasSweep) return;
                _sweepPeriod = (value >> 4) & 0x07;
                _sweepShift = value & 0x07;
                bool negate = (value & 0x08) != 0;
                // Clearing negate after a negated calculation disables the channel.
                if (_sweepNegate && !negate && _negateUsed) Enabled = false;
                _sweepNegate = negate;
                break;
            case 1:
                _duty = value >> 6;
                LengthCounter = MaxLength - (value & 0x3F);
                break;
            case 2:
                WriteEnvelope(value);
                break;
            case 3:
                _frequency = (_frequency & 0x700) | value;
                break;
            case 4:
                _frequency = (_frequency & 0xFF) | ((value & 0x07) << 8);
                WriteControl(value, nextStepClocksLength);
                break;
        }
    }

    protected override void Trigger()
    {
        Enabled = DacEnabled;
        _timer = (2048 - _frequency) * CyclesPerUnit;
        TriggerEnvelope();

        if (!_hasSweep) return;
        _shadowFrequency = _frequency;
        _sweepTimer = _sweepPeriod == 0 ? 8 : _sweepPeriod;
        _sweepEnabled = _sweepPeriod != 0 || _sweepShift != 0;
        _negateUsed = false;
        if (_sweepShift != 0) CalculateSweep();
    }

    public override void SaveState(StateWriter writer)
    {
        base.SaveState(writer);
        writer.Write(_duty);
        writer.Write(_dutyPosition);
        writer.Write(_frequency);
        writer.Write(_timer);
        writer.Write(_sweepPeriod);
        writer.Write(_sweepNegate);
        writer.Write(_sweepShift);
        writer.Write(_sweepTimer);
        writer.Write(_shadowFrequency);
        writer.Write(_sweepEnabled);
        writer.Write(_negateUsed);
    }

    public override void LoadState(StateReader reader)
    {
        base.LoadState(reader);
        _duty = reader.ReadInt32() & 3;
        _dutyPosition = reader.ReadInt32() & 7;
        _frequency = reader.ReadInt32() & 0x7FF;
        _timer = reader.ReadInt64();
        _sweepPeriod = reader.ReadInt32() & 7;
        _sweepNegate = reader.ReadBool();
        _sweepShift = reader.ReadInt32() & 7;
        _sweepTimer = reader.ReadInt32();
        _shadowFrequency = reader.ReadInt32() & 0xFFF;
        _sweepEnabled = reader.ReadBool();
        _negateUsed = reader.ReadBool();
    }

    public void ClockSweep()
    {
        if (!_hasSweep || --_sweepTimer > 0) return;
        _sweepTimer = _sweepPeriod == 0 ? 8 : _sweepPeriod;

        if (!_sweepEnabled || _sweepPeriod == 0) return;
        int newFrequency = CalculateSweep();
        if (newFrequency <= 2047 && _sweepShift != 0)
        {
            _frequency = newFrequency;
            _shadowFrequency = newFrequency;
            CalculateSweep(); // second overflow check
        }
    }

    private int CalculateSweep()
    {
        int delta = _shadowFrequency >> _sweepShift;
        int result;
        if (_sweepNegate)
        {
            result = _shadowFrequency - delta;
            _negateUsed = true;
        }
        else
        {
            result = _shadowFrequency + delta;
        }
        if (result > 2047) Enabled = false;
        return result;
    }

    public override void PowerOff()
    {
        base.PowerOff();
        _duty = 0;
        _dutyPosition = 0;
        _frequency = 0;
        _sweepPeriod = 0;
        _sweepNegate = false;
        _sweepShift = 0;
        _sweepEnabled = false;
    }
}

/// <summary>
/// Channel 3: plays 4-bit samples from wave RAM (GBATEK "GBA Sound Channel 3 - Wave Output"). The GBA has two banks
/// of 32 samples: SOUND3CNT_L bit 6 picks the bank played, and the CPU reads and writes the other one; with bit 5
/// set, the channel plays all 64 samples, starting with the selected bank.
/// </summary>
internal sealed class PsgWave : PsgChannel
{
    public const int BankSize = 16;

    // One sample lasts (2048 - frequency) x 2 Game Boy cycles: 2097152 / (2048 - f) samples per second.
    private const int CyclesPerUnit = 8;

    /// <summary>Both banks, bank 0 first; two samples per byte, the high nibble first.</summary>
    public readonly byte[] WaveRam = new byte[2 * BankSize];

    private bool _twoBanks;
    private int _bank;
    private int _volumeCode;
    private bool _force75;
    private int _frequency;
    private long _timer;
    private int _position;
    private int _sample;

    public PsgWave() : base(256) { }

    /// <summary>The bank the CPU reads and writes: the one not played.</summary>
    public int CpuBank => _bank ^ 1;

    /// <summary>The 4-bit level the channel outputs now (0 while stopped).</summary>
    public int Output
    {
        get
        {
            if (!Enabled) return 0;
            if (_force75) return (_sample * 3) >> 2;
            return _volumeCode == 0 ? 0 : _sample >> (_volumeCode - 1);
        }
    }

    public void Advance(long cycles)
    {
        if (!Enabled) return;
        _timer -= cycles;
        if (_timer > 0) return;
        long period = (2048 - _frequency) * CyclesPerUnit;
        long steps = 1 + -_timer / period;
        _timer += steps * period;
        _position = (int)((_position + steps) & (_twoBanks ? 63 : 31));
        // In 64-sample mode the second half of the positions plays the other bank.
        int bank = (_bank + (_position >> 5)) & 1;
        int b = WaveRam[bank * BankSize + ((_position & 31) >> 1)];
        _sample = (_position & 1) == 0 ? b >> 4 : b & 0x0F;
    }

    /// <summary>Writes NR30-NR34 (<paramref name="register"/> 0-4), with the GBA's bits in NR30 and NR32.</summary>
    public void Write(int register, byte value, bool nextStepClocksLength)
    {
        switch (register)
        {
            case 0:
                _twoBanks = (value & 0x20) != 0;
                _bank = (value >> 6) & 1;
                DacEnabled = (value & 0x80) != 0;
                if (!DacEnabled) Enabled = false;
                break;
            case 1:
                LengthCounter = MaxLength - value;
                break;
            case 2:
                _volumeCode = (value >> 5) & 0x03;
                _force75 = (value & 0x80) != 0;
                break;
            case 3:
                _frequency = (_frequency & 0x700) | value;
                break;
            case 4:
                _frequency = (_frequency & 0xFF) | ((value & 0x07) << 8);
                WriteControl(value, nextStepClocksLength);
                break;
        }
    }

    protected override void Trigger()
    {
        Enabled = DacEnabled;
        _timer = (2048 - _frequency) * CyclesPerUnit;
        _position = 0;
    }

    public override void SaveState(StateWriter writer)
    {
        base.SaveState(writer);
        writer.Write(WaveRam);
        writer.Write(_twoBanks);
        writer.Write(_bank);
        writer.Write(_volumeCode);
        writer.Write(_force75);
        writer.Write(_frequency);
        writer.Write(_timer);
        writer.Write(_position);
        writer.Write(_sample);
    }

    public override void LoadState(StateReader reader)
    {
        base.LoadState(reader);
        reader.ReadInto<byte>(WaveRam);
        _twoBanks = reader.ReadBool();
        _bank = reader.ReadInt32() & 1;
        _volumeCode = reader.ReadInt32() & 3;
        _force75 = reader.ReadBool();
        _frequency = reader.ReadInt32() & 0x7FF;
        _timer = reader.ReadInt64();
        _position = reader.ReadInt32() & 63;
        _sample = reader.ReadInt32() & 0xF;
    }

    public override void PowerOff()
    {
        base.PowerOff();
        _twoBanks = false;
        _bank = 0;
        _volumeCode = 0;
        _force75 = false;
        _frequency = 0;
        _position = 0;
        _sample = 0;
    }
}

/// <summary>Channel 4: pseudo-random noise from a 15-bit (or 7-bit) LFSR.</summary>
internal sealed class PsgNoise : PsgEnvelopeChannel
{
    // The LFSR shifts every (divisor << shift) Game Boy cycles, divisor 8 for code 0 and 16 x code otherwise.
    private const int CyclesPerUnit = 4;

    private int _clockShift;
    private bool _shortMode;
    private int _divisorCode;
    private long _timer;
    private int _lfsr = 0x7FFF;

    /// <summary>The 4-bit level the channel outputs now (0 while stopped).</summary>
    public int Output => Enabled && (_lfsr & 1) == 0 ? Volume : 0;

    private int Period => (_divisorCode == 0 ? 8 : 16 * _divisorCode) << _clockShift;

    public void Advance(long cycles)
    {
        if (!Enabled) return;
        _timer -= cycles;
        if (_timer > 0) return;
        long period = (long)Period * CyclesPerUnit;
        long steps = 1 + -_timer / period;
        _timer += steps * period;
        int lfsr = _lfsr;
        if (_shortMode)
        {
            for (; steps > 0; steps--)
            {
                int xor = (lfsr & 1) ^ ((lfsr >> 1) & 1);
                lfsr = (lfsr >> 1) | (xor << 14);
                lfsr = (lfsr & ~0x40) | (xor << 6);
            }
        }
        else
        {
            // Up to 14 steps at once: step j feeds back bits j and j + 1 of the register as it was (the bits shifted
            // in reach bit 1 only after 14 steps), landing at bit 15 - k + j after k steps.
            while (steps > 0)
            {
                int k = (int)Math.Min(steps, 14);
                int feedback = (lfsr ^ (lfsr >> 1)) & ((1 << k) - 1);
                lfsr = (lfsr >> k) | (feedback << (15 - k));
                steps -= k;
            }
        }
        _lfsr = lfsr;
    }

    /// <summary>Writes NR41-NR44 (<paramref name="register"/> 1-4).</summary>
    public void Write(int register, byte value, bool nextStepClocksLength)
    {
        switch (register)
        {
            case 1:
                LengthCounter = MaxLength - (value & 0x3F);
                break;
            case 2:
                WriteEnvelope(value);
                break;
            case 3:
                _clockShift = value >> 4;
                _shortMode = (value & 0x08) != 0;
                _divisorCode = value & 0x07;
                break;
            case 4:
                WriteControl(value, nextStepClocksLength);
                break;
        }
    }

    public override void SaveState(StateWriter writer)
    {
        base.SaveState(writer);
        writer.Write(_clockShift);
        writer.Write(_shortMode);
        writer.Write(_divisorCode);
        writer.Write(_timer);
        writer.Write(_lfsr);
    }

    public override void LoadState(StateReader reader)
    {
        base.LoadState(reader);
        _clockShift = reader.ReadInt32() & 0xF;
        _shortMode = reader.ReadBool();
        _divisorCode = reader.ReadInt32() & 7;
        _timer = reader.ReadInt64();
        _lfsr = reader.ReadInt32() & 0x7FFF;
    }

    protected override void Trigger()
    {
        Enabled = DacEnabled;
        _timer = (long)Period * CyclesPerUnit;
        _lfsr = 0x7FFF;
        TriggerEnvelope();
    }

    public override void PowerOff()
    {
        base.PowerOff();
        _clockShift = 0;
        _shortMode = false;
        _divisorCode = 0;
    }
}
