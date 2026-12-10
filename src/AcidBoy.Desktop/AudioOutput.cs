using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AcidBoy.Core;
using Raylib_cs;

namespace AcidBoy.Desktop;

/// <summary>
/// Audio device output. Emulated samples go into a ring buffer that the device callback drains on
/// the audio thread; the amount buffered drives emulation pacing.
/// </summary>
internal static unsafe class AudioOutput
{
    public const int SampleRate = 48000;

    private static AudioRingBuffer? s_ring;
    private static AudioStream s_stream;
    private static readonly float[] s_scratch = new float[8192];
    private static volatile bool s_silenced;
    private static volatile float s_volume = 1f;

    public static bool Enabled { get; private set; }

    /// <summary>Output volume, 0-1. Applied on the audio thread.</summary>
    public static float Volume
    {
        get => s_volume;
        set => s_volume = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>While true the device plays silence (menu open, paused).</summary>
    public static bool Silenced
    {
        get => s_silenced;
        set => s_silenced = value;
    }

    public static int BufferedFrames => s_ring?.AvailableFrames ?? 0;

    public static bool Initialize()
    {
        Raylib.InitAudioDevice();
        if (!Raylib.IsAudioDeviceReady())
        {
            Console.Error.WriteLine("Audio device unavailable; running without sound.");
            return false;
        }

        s_ring = new AudioRingBuffer(SampleRate); // 0.5 s of stereo samples
        Raylib.SetAudioStreamBufferSizeDefault(1024);
        s_stream = Raylib.LoadAudioStream(SampleRate, 32, 2);
        Raylib.SetAudioStreamCallback(s_stream, &Callback);
        Raylib.PlayAudioStream(s_stream);
        Enabled = true;
        return true;
    }

    public static void Shutdown()
    {
        if (!Enabled) return;
        Raylib.StopAudioStream(s_stream);
        Raylib.UnloadAudioStream(s_stream);
        Raylib.CloseAudioDevice();
        Enabled = false;
    }

    /// <summary>Moves the samples the emulator produced into the device buffer.</summary>
    public static void Push(IAudioSource audio)
    {
        int count;
        while ((count = audio.ReadSamples(s_scratch)) > 0)
            s_ring?.Write(s_scratch.AsSpan(0, count));
    }

    public static void Clear() => s_ring?.Clear();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Callback(void* buffer, uint frames)
    {
        var destination = new Span<float>(buffer, (int)frames * 2);
        if (s_ring is null || s_silenced)
        {
            destination.Clear();
            return;
        }

        s_ring.Read(destination);
        float volume = s_volume;
        if (volume < 1f)
        {
            for (int i = 0; i < destination.Length; i++) destination[i] *= volume;
        }
    }
}
