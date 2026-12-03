using AcidBoy.Client;

namespace AcidBoy.Mobile.Game;

/// <summary>Plays the samples an <see cref="EmulatorHost"/> queues; the platform's audio device pulls them.</summary>
public interface IAudioSink : IDisposable
{
    void Start(AudioRingBuffer source);

    /// <summary>0 to 1.</summary>
    float Volume { set; }

    /// <summary>Stops the device while the game is paused or in the background, to save battery.</summary>
    bool Paused { set; }
}

public static class AudioSinks
{
    public const int SampleRate = 48000;

    /// <summary>The platform's audio output, or null if it could not be opened (the game then runs silent).</summary>
    public static IAudioSink? Create()
    {
        try
        {
#if ANDROID
            return new Droid.AndroidAudioSink(SampleRate);
#elif IOS
            return new Apple.IosAudioSink(SampleRate);
#else
            return null;
#endif
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: audio unavailable: {ex}");
            return null;
        }
    }
}
