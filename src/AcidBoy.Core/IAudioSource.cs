namespace AcidBoy.Core;

/// <summary>The sound an emulator made, buffered as interleaved stereo float samples.</summary>
public interface IAudioSource
{
    /// <summary>Samples per second per channel.</summary>
    int SampleRate { get; }

    /// <summary>Number of stereo frames waiting to be read.</summary>
    int AvailableFrames { get; }

    /// <summary>Copies buffered interleaved stereo samples into <paramref name="destination"/> and removes them.</summary>
    /// <returns>The number of samples (not frames) copied.</returns>
    int ReadSamples(Span<float> destination);

    /// <summary>Drops every buffered sample.</summary>
    void DiscardSamples();
}
