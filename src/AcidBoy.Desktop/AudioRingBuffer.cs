namespace AcidBoy.Desktop;

/// <summary>
/// Thread-safe ring buffer of interleaved stereo float samples, filled by the emulation thread
/// and drained by the audio device callback.
/// </summary>
internal sealed class AudioRingBuffer
{
    private readonly float[] _data;
    private readonly object _lock = new();
    private int _read;
    private int _count;

    public AudioRingBuffer(int capacitySamples) => _data = new float[capacitySamples];

    /// <summary>Number of stereo frames currently buffered.</summary>
    public int AvailableFrames
    {
        get { lock (_lock) return _count / 2; }
    }

    /// <summary>Appends samples, dropping whatever does not fit.</summary>
    public void Write(ReadOnlySpan<float> samples)
    {
        lock (_lock)
        {
            int free = _data.Length - _count;
            int toWrite = Math.Min(free, samples.Length) & ~1;
            int write = (_read + _count) % _data.Length;
            for (int i = 0; i < toWrite; i++)
            {
                _data[write] = samples[i];
                if (++write == _data.Length) write = 0;
            }
            _count += toWrite;
        }
    }

    /// <summary>Fills <paramref name="destination"/>, padding with silence on underrun.</summary>
    public void Read(Span<float> destination)
    {
        lock (_lock)
        {
            int toRead = Math.Min(_count, destination.Length);
            for (int i = 0; i < toRead; i++)
            {
                destination[i] = _data[_read];
                if (++_read == _data.Length) _read = 0;
            }
            _count -= toRead;
            destination[toRead..].Clear();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _read = 0;
            _count = 0;
        }
    }
}
