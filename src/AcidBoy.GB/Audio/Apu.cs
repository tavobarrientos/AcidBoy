using AcidBoy.Core;

namespace AcidBoy.GB.Audio;

/// <summary>
/// Audio processing unit (0xFF10-0xFF3F). Produces interleaved stereo float samples at the
/// requested sample rate. Each output sample is the average of the mixer output over the
/// emulated time it covers (a cheap box filter that removes most aliasing), followed by a
/// high-pass filter that models the output capacitor.
/// </summary>
public sealed class Apu : IAudioSource
{
    public const int ClockRate = 4194304;
    private const int FrameSequencerPeriod = ClockRate / 512;

    // Bits that always read back as 1, indexed by address - 0xFF10.
    private static readonly byte[] ReadMasks =
    [
        0x80, 0x3F, 0x00, 0xFF, 0xBF, // NR10-NR14
        0xFF, 0x3F, 0x00, 0xFF, 0xBF, // (unused), NR21-NR24
        0x7F, 0xFF, 0x9F, 0xFF, 0xBF, // NR30-NR34
        0xFF, 0xFF, 0x00, 0x00, 0xBF, // (unused), NR41-NR44
        0x00, 0x00, 0x70,             // NR50-NR52
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, // 0xFF27-0xFF2F
    ];

    private readonly SquareChannel _ch1 = new(hasSweep: true);
    private readonly SquareChannel _ch2 = new(hasSweep: false);
    private readonly WaveChannel _ch3 = new();
    private readonly NoiseChannel _ch4 = new();
    private readonly byte[] _registers = new byte[0x20];

    private bool _powered;
    private int _frameSequencerTimer;
    private int _frameSequencerStep;

    private readonly double _cyclesPerSample;
    private readonly float _highPassCharge;
    private double _sampleTimer;
    private float _accumulatorLeft, _accumulatorRight;
    private int _accumulatedCycles;
    private float _capacitorLeft, _capacitorRight;

    private readonly float[] _buffer;
    private int _bufferCount;

    /// <param name="sampleRate">Output sample rate in Hz.</param>
    /// <param name="clockRate">Emulated master clock; models with a faster clock produce higher pitch.</param>
    public Apu(int sampleRate = 48000, int clockRate = ClockRate)
    {
        SampleRate = sampleRate;
        _cyclesPerSample = (double)clockRate / sampleRate;
        _highPassCharge = (float)Math.Pow(0.999958, _cyclesPerSample);
        _buffer = new float[sampleRate * 2]; // up to 1 second of stereo audio
    }

    public int SampleRate { get; }

    /// <summary>Number of stereo frames waiting to be read.</summary>
    public int AvailableFrames => _bufferCount / 2;

    /// <summary>Copies buffered interleaved stereo samples into <paramref name="destination"/> and removes them.</summary>
    public int ReadSamples(Span<float> destination)
    {
        int count = Math.Min(destination.Length & ~1, _bufferCount);
        _buffer.AsSpan(0, count).CopyTo(destination);
        _buffer.AsSpan(count, _bufferCount - count).CopyTo(_buffer);
        _bufferCount -= count;
        return count;
    }

    public void DiscardSamples() => _bufferCount = 0;

    /// <summary>
    /// Saves the registers, the four channels, the frame sequencer and the mixer; buffered samples are output, not
    /// state. For a hash (<see cref="StateWriter.ForHash"/>) the mixer is left out: it follows the host's sample rate.
    /// </summary>
    internal void Save(StateWriter w)
    {
        w.BeginChunk("APU ", 1);
        w.Write(_registers);
        w.Write(_powered);
        w.Write(_frameSequencerTimer);
        w.Write(_frameSequencerStep);
        if (!w.ForHash)
        {
            w.Write(_sampleTimer);
            w.Write(_accumulatorLeft);
            w.Write(_accumulatorRight);
            w.Write(_accumulatedCycles);
            w.Write(_capacitorLeft);
            w.Write(_capacitorRight);
        }
        _ch1.Save(w, "SQ1 ");
        _ch2.Save(w, "SQ2 ");
        _ch3.Save(w, "WAVE");
        _ch4.Save(w, "NOIS");
        w.EndChunk();
    }

    /// <summary>Loads a state and drops the samples not read yet.</summary>
    internal void Load(StateReader r)
    {
        r.OpenChunk("APU ", 1);
        r.ReadInto<byte>(_registers);
        _powered = r.ReadBool();
        _frameSequencerTimer = r.ReadInt32();
        _frameSequencerStep = r.ReadInt32() & 7;
        _sampleTimer = r.ReadDouble();
        _accumulatorLeft = r.ReadSingle();
        _accumulatorRight = r.ReadSingle();
        _accumulatedCycles = r.ReadInt32();
        _capacitorLeft = r.ReadSingle();
        _capacitorRight = r.ReadSingle();
        _ch1.Load(r, "SQ1 ");
        _ch2.Load(r, "SQ2 ");
        _ch3.Load(r, "WAVE");
        _ch4.Load(r, "NOIS");
        r.EndChunk();
        _bufferCount = 0;
    }

    internal void InitializePostBoot()
    {
        Write(0xFF26, 0x80);
        Write(0xFF24, 0x77);
        Write(0xFF25, 0xF3);
        Write(0xFF10, 0x80);
        Write(0xFF11, 0xBF);
        Write(0xFF12, 0xF3);
        Write(0xFF16, 0x3F);
        Write(0xFF1A, 0x7F);
        Write(0xFF1B, 0xFF);
        Write(0xFF1C, 0x9F);
        Write(0xFF20, 0xFF);
    }

    /// <summary>Advances the APU by the given number of 4 MHz clocks.</summary>
    public void Tick(int cycles)
    {
        if (_powered)
        {
            _ch1.Tick(cycles);
            _ch2.Tick(cycles);
            _ch3.Tick(cycles);
            _ch4.Tick(cycles);

            _frameSequencerTimer -= cycles;
            if (_frameSequencerTimer <= 0)
            {
                _frameSequencerTimer += FrameSequencerPeriod;
                ClockFrameSequencer();
            }
        }

        Mix(cycles);
    }

    private void ClockFrameSequencer()
    {
        switch (_frameSequencerStep)
        {
            case 0:
            case 4:
                ClockLengths();
                break;
            case 2:
            case 6:
                ClockLengths();
                _ch1.ClockSweep();
                break;
            case 7:
                _ch1.ClockEnvelope();
                _ch2.ClockEnvelope();
                _ch4.ClockEnvelope();
                break;
        }
        _frameSequencerStep = (_frameSequencerStep + 1) & 7;
    }

    private void ClockLengths()
    {
        _ch1.ClockLength();
        _ch2.ClockLength();
        _ch3.ClockLength();
        _ch4.ClockLength();
    }

    private bool NextStepClocksLength => (_frameSequencerStep & 1) == 0;

    private void Mix(int cycles)
    {
        float left = 0, right = 0;
        if (_powered)
        {
            int panning = _registers[0x15];
            Span<int> outputs = [_ch1.Output, _ch2.Output, _ch3.Output, _ch4.Output];
            for (int i = 0; i < 4; i++)
            {
                float sample = outputs[i] / 15f;
                if ((panning & (0x10 << i)) != 0) left += sample;
                if ((panning & (0x01 << i)) != 0) right += sample;
            }

            int volume = _registers[0x14];
            left *= (((volume >> 4) & 0x07) + 1) / 8f;
            right *= ((volume & 0x07) + 1) / 8f;
        }

        _accumulatorLeft += left * cycles;
        _accumulatorRight += right * cycles;
        _accumulatedCycles += cycles;

        _sampleTimer += cycles;
        if (_sampleTimer < _cyclesPerSample) return;
        _sampleTimer -= _cyclesPerSample;

        float outLeft = HighPass(_accumulatorLeft / _accumulatedCycles / 4f, ref _capacitorLeft);
        float outRight = HighPass(_accumulatorRight / _accumulatedCycles / 4f, ref _capacitorRight);
        _accumulatorLeft = _accumulatorRight = 0;
        _accumulatedCycles = 0;

        if (_bufferCount + 2 <= _buffer.Length)
        {
            _buffer[_bufferCount++] = outLeft;
            _buffer[_bufferCount++] = outRight;
        }
    }

    private float HighPass(float input, ref float capacitor)
    {
        float output = input - capacitor;
        capacitor = input - output * _highPassCharge;
        return output;
    }

    public byte Read(ushort address)
    {
        if (address >= 0xFF30)
            return _ch3.WaveRam[address - 0xFF30];

        int index = address - 0xFF10;
        if (address == 0xFF26)
        {
            int status = 0x70 | (_powered ? 0x80 : 0);
            if (_ch1.Enabled) status |= 0x01;
            if (_ch2.Enabled) status |= 0x02;
            if (_ch3.Enabled) status |= 0x04;
            if (_ch4.Enabled) status |= 0x08;
            return (byte)status;
        }
        return (byte)(_registers[index] | ReadMasks[index]);
    }

    public void Write(ushort address, byte value)
    {
        if (address >= 0xFF30)
        {
            _ch3.WaveRam[address - 0xFF30] = value;
            return;
        }

        if (address == 0xFF26)
        {
            bool power = (value & 0x80) != 0;
            if (_powered && !power) PowerOff();
            else if (!_powered && power)
            {
                _frameSequencerStep = 0;
                _frameSequencerTimer = FrameSequencerPeriod;
            }
            _powered = power;
            return;
        }

        if (!_powered) return;

        int index = address - 0xFF10;
        _registers[index] = value;
        bool clocksLength = NextStepClocksLength;

        switch (address)
        {
            case >= 0xFF10 and <= 0xFF14: _ch1.Write(index, value, clocksLength); break;
            case >= 0xFF16 and <= 0xFF19: _ch2.Write(address - 0xFF15, value, clocksLength); break;
            case >= 0xFF1A and <= 0xFF1E: _ch3.Write(address - 0xFF1A, value, clocksLength); break;
            case >= 0xFF20 and <= 0xFF23: _ch4.Write(address - 0xFF1F, value, clocksLength); break;
        }
    }

    private void PowerOff()
    {
        Array.Clear(_registers);
        _ch1.PowerOff();
        _ch2.PowerOff();
        _ch3.PowerOff();
        _ch4.PowerOff();
    }
}
