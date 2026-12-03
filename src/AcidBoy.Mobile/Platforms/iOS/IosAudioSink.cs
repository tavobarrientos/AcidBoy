using AcidBoy.Client;
using AcidBoy.Mobile.Game;
using AudioToolbox;
using AVFoundation;

namespace AcidBoy.Mobile.Apple;

/// <summary>An <see cref="AVAudioEngine"/> whose source node pulls from the ring buffer on the audio thread.</summary>
public sealed class IosAudioSink : IAudioSink
{
    private readonly AVAudioEngine _engine = new();
    private readonly AVAudioSourceNode _node;
    private float[] _interleaved = new float[4096];
    private AudioRingBuffer? _source;

    public IosAudioSink(int sampleRate)
    {
        // Ambient: mixes with other apps' audio and follows the silent switch, like most games.
        AVAudioSession.SharedInstance().SetCategory(AVAudioSessionCategory.Ambient);
        AVAudioSession.SharedInstance().SetActive(true);

        // The standard format: 32-bit float, one buffer per channel.
        var format = new AVAudioFormat(sampleRate, 2);
        _node = new AVAudioSourceNode(format, Render);
        _engine.AttachNode(_node);
        _engine.Connect(_node, _engine.MainMixerNode, format);
    }

    public float Volume
    {
        set => _engine.MainMixerNode.OutputVolume = value;
    }

    public bool Paused
    {
        set
        {
            if (value) _engine.Pause();
            else _engine.StartAndReturnError(out _);
        }
    }

    public void Start(AudioRingBuffer source)
    {
        _source = source;
        _engine.Prepare();
        _engine.StartAndReturnError(out _);
    }

    private unsafe int Render(ref bool isSilence, ref AudioTimeStamp timestamp, uint frameCount, AudioBuffers outputData)
    {
        int frames = (int)frameCount;
        if (_interleaved.Length < frames * 2) _interleaved = new float[frames * 2];
        var samples = _interleaved.AsSpan(0, frames * 2);
        if (_source is { } source) source.Read(samples);
        else samples.Clear();

        float* left = (float*)outputData[0].Data;
        float* right = (float*)outputData[1].Data;
        for (int i = 0; i < frames; i++)
        {
            left[i] = samples[2 * i];
            right[i] = samples[2 * i + 1];
        }
        return 0;
    }

    public void Dispose()
    {
        _engine.Stop();
        _node.Dispose();
        _engine.Dispose();
    }
}
