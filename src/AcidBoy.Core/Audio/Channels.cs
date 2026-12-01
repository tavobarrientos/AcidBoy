namespace AcidBoy.Core.Audio;

/// <summary>Shared length-counter handling for all four channels.</summary>
internal abstract class ChannelBase
{
    protected readonly int MaxLength;

    protected ChannelBase(int maxLength) => MaxLength = maxLength;

    public bool Enabled;
    public bool DacEnabled;
    protected int LengthCounter;
    protected bool LengthEnabled;

    public abstract int Output { get; }

    public void ClockLength()
    {
        if (LengthEnabled && LengthCounter > 0 && --LengthCounter == 0)
            Enabled = false;
    }

    /// <summary>
    /// Handles the NRx4 write: length enable, the extra length clock quirk and triggering.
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

    public virtual void PowerOff()
    {
        Enabled = false;
        DacEnabled = false;
        LengthCounter = 0;
        LengthEnabled = false;
    }
}

/// <summary>Volume envelope shared by the square and noise channels.</summary>
internal abstract class EnvelopeChannel : ChannelBase
{
    protected EnvelopeChannel() : base(64) { }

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

/// <summary>Channels 1 and 2: square wave with selectable duty; channel 1 adds a frequency sweep.</summary>
internal sealed class SquareChannel : EnvelopeChannel
{
    private static readonly byte[][] DutyTable =
    [
        [0, 0, 0, 0, 0, 0, 0, 1], // 12.5%
        [1, 0, 0, 0, 0, 0, 0, 1], // 25%
        [1, 0, 0, 0, 0, 1, 1, 1], // 50%
        [0, 1, 1, 1, 1, 1, 1, 0], // 75%
    ];

    private readonly bool _hasSweep;
    private int _duty;
    private int _dutyPosition;
    private int _frequency;
    private int _timer;

    private int _sweepPeriod;
    private bool _sweepNegate;
    private int _sweepShift;
    private int _sweepTimer;
    private int _shadowFrequency;
    private bool _sweepEnabled;
    private bool _negateUsed;

    public SquareChannel(bool hasSweep) => _hasSweep = hasSweep;

    public override int Output =>
        Enabled && DacEnabled ? DutyTable[_duty][_dutyPosition] * Volume : 0;

    public void Tick(int cycles)
    {
        _timer -= cycles;
        while (_timer <= 0)
        {
            _timer += (2048 - _frequency) * 4;
            _dutyPosition = (_dutyPosition + 1) & 7;
        }
    }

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
        _timer = (2048 - _frequency) * 4;
        TriggerEnvelope();

        if (!_hasSweep) return;
        _shadowFrequency = _frequency;
        _sweepTimer = _sweepPeriod == 0 ? 8 : _sweepPeriod;
        _sweepEnabled = _sweepPeriod != 0 || _sweepShift != 0;
        _negateUsed = false;
        if (_sweepShift != 0) CalculateSweep();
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

/// <summary>Channel 3: plays 32 4-bit samples from wave RAM.</summary>
internal sealed class WaveChannel : ChannelBase
{
    public readonly byte[] WaveRam = new byte[16];

    private int _volumeCode;
    private int _frequency;
    private int _timer;
    private int _position;
    private int _sample;

    public WaveChannel() : base(256) { }

    public override int Output
    {
        get
        {
            if (!Enabled || !DacEnabled || _volumeCode == 0) return 0;
            return _sample >> (_volumeCode - 1);
        }
    }

    public void Tick(int cycles)
    {
        _timer -= cycles;
        while (_timer <= 0)
        {
            _timer += (2048 - _frequency) * 2;
            _position = (_position + 1) & 31;
            int b = WaveRam[_position >> 1];
            _sample = (_position & 1) == 0 ? b >> 4 : b & 0x0F;
        }
    }

    public void Write(int register, byte value, bool nextStepClocksLength)
    {
        switch (register)
        {
            case 0:
                DacEnabled = (value & 0x80) != 0;
                if (!DacEnabled) Enabled = false;
                break;
            case 1:
                LengthCounter = MaxLength - value;
                break;
            case 2:
                _volumeCode = (value >> 5) & 0x03;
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
        _timer = (2048 - _frequency) * 2 + 6;
        _position = 0;
    }

    public override void PowerOff()
    {
        base.PowerOff();
        _volumeCode = 0;
        _frequency = 0;
        _position = 0;
        _sample = 0;
    }
}

/// <summary>Channel 4: pseudo-random noise from a 15-bit (or 7-bit) LFSR.</summary>
internal sealed class NoiseChannel : EnvelopeChannel
{
    private static readonly int[] Divisors = [8, 16, 32, 48, 64, 80, 96, 112];

    private int _clockShift;
    private bool _shortMode;
    private int _divisorCode;
    private int _timer;
    private int _lfsr = 0x7FFF;

    public override int Output => Enabled && DacEnabled && (_lfsr & 1) == 0 ? Volume : 0;

    private int Period => Divisors[_divisorCode] << _clockShift;

    public void Tick(int cycles)
    {
        _timer -= cycles;
        while (_timer <= 0)
        {
            _timer += Period;
            int xor = (_lfsr & 1) ^ ((_lfsr >> 1) & 1);
            _lfsr = (_lfsr >> 1) | (xor << 14);
            if (_shortMode) _lfsr = (_lfsr & ~0x40) | (xor << 6);
        }
    }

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

    protected override void Trigger()
    {
        Enabled = DacEnabled;
        _timer = Period;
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
