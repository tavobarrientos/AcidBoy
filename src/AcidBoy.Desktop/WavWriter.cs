using System.Buffers.Binary;

namespace AcidBoy.Desktop;

/// <summary>
/// Writes interleaved stereo float samples as a 16-bit PCM stereo WAV file (<c>--wav</c>). The header's sizes are
/// filled in when the writer is disposed. Samples beyond -1..1 are clamped and counted.
/// </summary>
internal sealed class WavWriter : IDisposable
{
    private const int HeaderSize = 44;

    private readonly Stream _stream;
    private readonly int _sampleRate;
    private readonly byte[] _scratch = new byte[8192];
    private long _samples;
    private double _sumOfSquares;
    private bool _disposed;

    public WavWriter(Stream stream, int sampleRate)
    {
        _stream = stream;
        _sampleRate = sampleRate;
        _stream.Write(new byte[HeaderSize]); // written for real at the end
    }

    public WavWriter(string path, int sampleRate) : this(File.Create(path), sampleRate)
    {
    }

    /// <summary>Stereo frames written so far.</summary>
    public long Frames => _samples / 2;

    /// <summary>The largest absolute sample written, before clamping.</summary>
    public float Peak { get; private set; }

    /// <summary>The root mean square of the samples written.</summary>
    public double Rms => _samples == 0 ? 0 : Math.Sqrt(_sumOfSquares / _samples);

    /// <summary>Samples beyond -1..1 that were clamped.</summary>
    public long Clipped { get; private set; }

    /// <summary>Appends interleaved stereo samples (an even count).</summary>
    public void Write(ReadOnlySpan<float> samples)
    {
        while (samples.Length > 0)
        {
            int count = Math.Min(samples.Length, _scratch.Length / 2);
            for (int i = 0; i < count; i++)
            {
                float sample = samples[i];
                float magnitude = Math.Abs(sample);
                if (magnitude > Peak) Peak = magnitude;
                if (magnitude > 1) Clipped++;
                _sumOfSquares += (double)sample * sample;
                short value = (short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(_scratch.AsSpan(2 * i), value);
            }
            _stream.Write(_scratch, 0, 2 * count);
            _samples += count;
            samples = samples[count..];
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        long dataSize = _samples * 2;
        Span<byte> header = stackalloc byte[HeaderSize];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)(36 + dataSize));
        "WAVE"u8.CopyTo(header[8..]);
        "fmt "u8.CopyTo(header[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..], 2); // stereo
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)_sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], (uint)(_sampleRate * 4)); // bytes per second
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], 4); // bytes per frame
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 16); // bits per sample
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..], (uint)dataSize);
        _stream.Position = 0;
        _stream.Write(header);
        _stream.Dispose();
    }
}
