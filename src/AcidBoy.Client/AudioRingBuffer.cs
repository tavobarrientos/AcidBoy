namespace AcidBoy.Client;

/// <summary>
/// Thread-safe ring buffer of interleaved stereo float samples, filled by the emulation thread
/// and drained by the audio device callback.
/// </summary>
public sealed class AudioRingBuffer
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
            int write = _read + _count;
            if (write >= _data.Length) write -= _data.Length;
            int first = Math.Min(toWrite, _data.Length - write); // up to the end, then the rest from the start
            samples[..first].CopyTo(_data.AsSpan(write));
            samples[first..toWrite].CopyTo(_data);
            _count += toWrite;
        }
    }

    /// <summary>Fills <paramref name="destination"/>, padding with silence on underrun.</summary>
    public void Read(Span<float> destination)
    {
        lock (_lock)
        {
            int toRead = Math.Min(_count, destination.Length);
            int first = Math.Min(toRead, _data.Length - _read);
            _data.AsSpan(_read, first).CopyTo(destination);
            _data.AsSpan(0, toRead - first).CopyTo(destination[first..]);
            _read += toRead;
            if (_read >= _data.Length) _read -= _data.Length;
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
