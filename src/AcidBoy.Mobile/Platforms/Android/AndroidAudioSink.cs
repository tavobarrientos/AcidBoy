using AcidBoy.Client;
using AcidBoy.Mobile.Game;
using Android.Media;
using AudioEncoding = Android.Media.Encoding;

namespace AcidBoy.Mobile.Droid;

/// <summary>A streaming float <see cref="AudioTrack"/>, fed from the ring buffer by a thread whose blocking writes keep pace with the device.</summary>
public sealed class AndroidAudioSink : IAudioSink
{
    private const int ChunkFrames = 512; // ~10.7 ms per write
    private readonly AudioTrack _track;
    private Thread? _thread;
    private readonly ManualResetEventSlim _playing = new(true);
    private volatile bool _running;

    public AndroidAudioSink(int sampleRate)
    {
        int minimum = AudioTrack.GetMinBufferSize(sampleRate, ChannelOut.Stereo, AudioEncoding.PcmFloat);
        var builder = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Game)!
                .SetContentType(AudioContentType.Music)!
                .Build()!)
            .SetAudioFormat(new AudioFormat.Builder()
                .SetEncoding(AudioEncoding.PcmFloat)!
                .SetSampleRate(sampleRate)!
                .SetChannelMask(ChannelOut.Stereo)!
                .Build()!)
            .SetBufferSizeInBytes(Math.Max(minimum, ChunkFrames * 2 * sizeof(float) * 4))
            .SetTransferMode(AudioTrackMode.Stream)
            .SetPerformanceMode(AudioTrackPerformanceMode.LowLatency);
        _track = builder.Build();
    }

    public float Volume
    {
        set => _track.SetVolume(value);
    }

    public bool Paused
    {
        set
        {
            if (value)
            {
                _playing.Reset();
                _track.Pause();
                _track.Flush();
            }
            else
            {
                _track.Play();
                _playing.Set();
            }
        }
    }

    public void Start(AudioRingBuffer source)
    {
        _running = true;
        _track.Play();
        _thread = new Thread(() =>
        {
            var chunk = new float[ChunkFrames * 2];
            while (_running)
            {
                _playing.Wait();
                if (!_running) break;
                source.Read(chunk); // silence when the emulation is behind or paused
                _track.Write(chunk, 0, chunk.Length, WriteMode.Blocking);
            }
        }) { IsBackground = true, Name = "AcidBoy audio", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Dispose()
    {
        _running = false;
        _playing.Set();
        _thread?.Join(TimeSpan.FromSeconds(1));
        _track.Stop();
        _track.Release();
        _track.Dispose();
        _playing.Dispose();
    }
}
