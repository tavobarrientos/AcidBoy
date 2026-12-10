using AcidBoy.Core;

namespace AcidBoy.GBA.Audio;

/// <summary>
/// The GBA's sound output (GBATEK "GBA Sound Control Registers", "Sound PWM Control"): mixes the <see cref="Psg"/>
/// and Direct Sound A/B, adds SOUNDBIAS, clamps to 10 bits and resamples to the host rate as interleaved stereo
/// floats. CONTRACT (phase 5, T0): agent B fills it in; the stub is the old silence, at the right rate so the hosts
/// pace emulation by audio. The console calls <see cref="Produce"/> after each frame.
/// </summary>
public sealed class GbaAudio : IAudioSource
{
    public const uint SoundBias = 0x088;

    private readonly Lock _lock = new();
    private readonly double _perFrame;
    private readonly int _sampleRate;
    private double _pending;

    public GbaAudio(Scheduler scheduler, IoRegisters io, Psg psg, DirectSound directSound, int sampleRate, double framesPerSecond)
    {
        _sampleRate = sampleRate;
        _perFrame = sampleRate / framesPerSecond;
    }

    public int SampleRate => _sampleRate;

    public int AvailableFrames
    {
        get { lock (_lock) return (int)_pending; }
    }

    /// <summary>The frame is done: makes its samples available.</summary>
    public void Produce()
    {
        lock (_lock) _pending = Math.Min(_pending + _perFrame, _sampleRate);
    }

    public int ReadSamples(Span<float> destination)
    {
        int frames;
        lock (_lock)
        {
            frames = Math.Min(destination.Length / 2, (int)_pending);
            _pending -= frames;
        }
        destination[..(frames * 2)].Clear();
        return frames * 2;
    }

    public void DiscardSamples()
    {
        lock (_lock) _pending = 0;
    }
}
