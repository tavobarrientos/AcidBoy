namespace AcidBoy.Desktop.Video;

/// <summary>
/// Interframe blending: shows the average of the last two emulated frames. The original LCDs
/// respond slowly, and some games rely on that, flickering sprites every other frame to fake
/// transparency or to show more sprites than the hardware allows.
/// </summary>
internal sealed class FrameBlender
{
    private uint[] _previous = [];
    private uint[] _output = [];
    private bool _hasPrevious;

    public ReadOnlySpan<uint> Output => _output;

    /// <summary>Adds a new frame (RGBA pixels) and updates <see cref="Output"/>.</summary>
    public void Push(ReadOnlySpan<uint> frame)
    {
        if (_previous.Length != frame.Length)
        {
            _previous = new uint[frame.Length];
            _output = new uint[frame.Length];
            _hasPrevious = false;
        }

        if (!_hasPrevious)
        {
            frame.CopyTo(_output);
        }
        else
        {
            for (int i = 0; i < frame.Length; i++)
                _output[i] = Average(_previous[i], frame[i]);
        }

        frame.CopyTo(_previous);
        _hasPrevious = true;
    }

    /// <summary>Forgets the previous frame (new game, reset, frame size change).</summary>
    public void Reset() => _hasPrevious = false;

    /// <summary>Per-channel average of two packed 8-bit-per-channel pixels, rounding up.</summary>
    internal static uint Average(uint a, uint b) =>
        ((a >> 1) & 0x7F7F7F7Fu) + ((b >> 1) & 0x7F7F7F7Fu) + ((a | b) & 0x01010101u);
}
