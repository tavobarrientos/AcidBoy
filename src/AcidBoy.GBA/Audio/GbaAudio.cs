using AcidBoy.Core;

namespace AcidBoy.GBA.Audio;

/// <summary>
/// The GBA's sound output (GBATEK "GBA Sound Control Registers", "Sound PWM Control (SOUNDBIAS)", "GBA Sound Channel A
/// and B - DMA Sound"): mixes the <see cref="Psg"/> and Direct Sound A/B, adds SOUNDBIAS, clamps to 10 bits and
/// resamples to the host rate as interleaved stereo floats.
/// <para>
/// The mixer takes a sample every 512 cycles (32768 Hz, <see cref="EventId.AudioSample"/>), the rate of SOUNDBIAS's
/// default resolution; the resolution bits are kept and read back but don't change the rate. Per side:
/// <list type="bullet">
/// <item>PSG: <see cref="Psg.Sample"/> (-480..480) shifted right by 3, 2 or 1 for SOUNDCNT_H's 25%, 50% and 100%. The
/// prohibited setting 3 plays at 100%. This is mGBA's balance (<c>src/gba/audio.c</c>, <c>GBAAudioSample</c>: PSG
/// channels 0..15 x 8 x (master + 1), shifted right by 4 - volume, against Direct Sound x 4), halved like the Direct
/// Sound scale below: at 100% the PSG's full swing (-240..240) is about the same as a Direct Sound channel's.</item>
/// <item>Direct Sound A and B: the FIFO's current sample x 2 at 100%, x 1 at 50%, on the sides SOUNDCNT_H enables.</item>
/// <item>The sum, plus SOUNDBIAS's level, clamped to 0..0x3FF, minus the level again: -0x200..0x1FF with the usual
/// bias of 0x200.</item>
/// </list>
/// SOUNDCNT_X bit 7 off silences everything. The result is scaled by 1/512, so the full 10-bit swing around the usual
/// bias (-512..511) maps to [-1, 1) and a full-scale Direct Sound channel to +-0.5. The high-pass filter comes after
/// that clamp and can overshoot it (a jump from one clamp limit to the other, once the filter has settled on the
/// first, reaches about 2), so its output is clamped to -1..1 as well; music doesn't come near it.
/// </para>
/// <para>
/// Each 32768 Hz sample is resampled to <see cref="SampleRate"/> by linear interpolation, then a DC-blocking
/// high-pass (the Game Boy core's, with the same time constant) removes the bias steps, and the result goes into a
/// one-second buffer. When the buffer is full the newest samples are dropped, as in the Game Boy core: a host that
/// stops reading loses the present, not what it already queued. Nothing allocates per sample.
/// </para>
/// </summary>
public sealed class GbaAudio : IAudioSource
{
    public const uint SoundBias = 0x088;

    /// <summary>Cycles between two mixer samples: 32768 Hz.</summary>
    public const int CyclesPerSample = 512;

    /// <summary>The mixer's own rate, before resampling.</summary>
    public const int MixerRate = GameBoyAdvance.ClockRate / CyclesPerSample;

    /// <summary>The float a 10-bit mixer step is worth.</summary>
    public const float Scale = 1f / 512;

    // SOUNDBIAS: bits 1-9 the bias level, 14-15 the resolution; the rest read 0.
    private const ushort BiasReadable = 0xC3FE, BiasLevel = 0x03FE;

    private readonly Scheduler _scheduler;
    private readonly Psg _psg;
    private readonly DirectSound _directSound;
    private readonly int _sampleRate;
    private readonly double _step;
    private readonly float _highPassCharge;
    private readonly float[] _buffer;
    private ushort _bias;

    private int _head, _count; // in floats: the ring buffer holds _count floats starting at _head
    private float _previousLeft, _previousRight;
    private double _phase; // where the next output sample falls between the previous mixer sample (0) and the next (1)
    private float _capacitorLeft, _capacitorRight;

    public GbaAudio(Scheduler scheduler, IoRegisters io, Psg psg, DirectSound directSound, int sampleRate, double framesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        _scheduler = scheduler;
        _psg = psg;
        _directSound = directSound;
        _sampleRate = sampleRate;
        _step = (double)MixerRate / sampleRate;
        // The Game Boy core's capacitor charge factor per 4 MHz clock, applied once per output sample.
        _highPassCharge = (float)Math.Pow(0.999958, 4_194_304.0 / sampleRate);
        _buffer = new float[sampleRate * 2]; // one second of stereo samples

        io.Register(SoundBias, () => _bias, (v, m) => _bias = (ushort)(IoRegisters.Merge(_bias, v, m) & BiasReadable));
        io.Register(SoundBias + 2, () => 0, null);
        scheduler.Register(EventId.AudioSample, OnSample);
        scheduler.ScheduleIn(EventId.AudioSample, CyclesPerSample);
    }

    public int SampleRate => _sampleRate;

    public int AvailableFrames => _count / 2;

    /// <summary>
    /// The frame is done. Samples are made at each mixer event, so there is nothing to flush; the console calls it
    /// after each frame so an output stage that batches has its place.
    /// </summary>
    public void Produce()
    {
    }

    public int ReadSamples(Span<float> destination)
    {
        int count = Math.Min(destination.Length & ~1, _count);
        int first = Math.Min(count, _buffer.Length - _head);
        _buffer.AsSpan(_head, first).CopyTo(destination);
        _buffer.AsSpan(0, count - first).CopyTo(destination[first..]);
        _head = (_head + count) % _buffer.Length;
        _count -= count;
        return count;
    }

    public void DiscardSamples()
    {
        _head = 0;
        _count = 0;
    }

    /// <summary>
    /// SOUNDBIAS and the resampler and high-pass filter's state; the samples not yet read aren't saved. For a hash
    /// (<see cref="StateWriter.ForHash"/>) only SOUNDBIAS and the last mixer sample: the resampler's phase and the
    /// filter depend on the host's sample rate.
    /// </summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("MIX ", 1);
        writer.Write(_bias);
        if (writer.ForHash)
        {
            writer.Write(_previousLeft);
            writer.Write(_previousRight);
            writer.EndChunk();
            return;
        }
        writer.Write(_phase);
        writer.Write(_previousLeft);
        writer.Write(_previousRight);
        writer.Write(_capacitorLeft);
        writer.Write(_capacitorRight);
        writer.EndChunk();
    }

    /// <summary>Loads the state and drops the samples waiting for the host, which belong to the time left behind.</summary>
    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("MIX ", 1);
        _bias = (ushort)(reader.ReadUInt16() & BiasReadable);
        _phase = reader.ReadDouble();
        _previousLeft = reader.ReadSingle();
        _previousRight = reader.ReadSingle();
        _capacitorLeft = reader.ReadSingle();
        _capacitorRight = reader.ReadSingle();
        reader.EndChunk();
        if (!(_phase >= 0 && _phase < 1 + _step)) _phase = 0; // a damaged value must not stall the resampler
        DiscardSamples();
    }

    private void OnSample(long late)
    {
        _scheduler.Schedule(EventId.AudioSample, _scheduler.Now - late + CyclesPerSample);
        Mix(out int left, out int right);
        float l = left * Scale, r = right * Scale;

        // Linear interpolation from the previous mixer sample to this one, for every output sample in between.
        while (_phase < 1)
        {
            float t = (float)_phase;
            Output(_previousLeft + (l - _previousLeft) * t, _previousRight + (r - _previousRight) * t);
            _phase += _step;
        }
        _phase -= 1;
        _previousLeft = l;
        _previousRight = r;
    }

    /// <summary>The mixer's 10-bit output per side, bias removed: -0x400..0x3FF (-0x200..0x1FF at the usual bias).</summary>
    internal void Mix(out int left, out int right)
    {
        left = right = 0;
        if (!_psg.Powered) return; // SOUNDCNT_X bit 7

        _psg.Sample(out int psgLeft, out int psgRight);
        int volume = _directSound.PsgVolume;
        left = ScalePsg(psgLeft, volume);
        right = ScalePsg(psgRight, volume);

        _directSound.Mix(ref left, ref right);

        int bias = _bias & BiasLevel;
        left = Math.Clamp(left + bias, 0, 0x3FF) - bias;
        right = Math.Clamp(right + bias, 0, 0x3FF) - bias;
    }

    /// <summary>
    /// A <see cref="Psg.Sample"/> side at SOUNDCNT_H's PSG <paramref name="volume"/>: 25%, 50% and 100% shift it right
    /// by 3, 2 and 1; 3 (prohibited) plays at 100%.
    /// </summary>
    internal static int ScalePsg(int sample, int volume) => sample >> (volume switch { 0 => 3, 1 => 2, _ => 1 });

    private void Output(float left, float right)
    {
        left = Math.Clamp(HighPass(left, ref _capacitorLeft), -1f, 1f);
        right = Math.Clamp(HighPass(right, ref _capacitorRight), -1f, 1f);
        if (_count + 2 > _buffer.Length) return; // full: the newest samples are dropped
        int tail = _head + _count; // even, as _head and _count are
        if (tail >= _buffer.Length) tail -= _buffer.Length;
        _buffer[tail] = left;
        _buffer[tail + 1] = right;
        _count += 2;
    }

    private float HighPass(float input, ref float capacitor)
    {
        float output = input - capacitor;
        capacitor = input - output * _highPassCharge;
        return output;
    }
}
