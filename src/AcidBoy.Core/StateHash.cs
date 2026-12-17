namespace AcidBoy.Core;

/// <summary>
/// A 64-bit hash of a console's whole state, to check that two copies of a console (one per device in a mirrored
/// link) are still identical. Two consoles in the same state hash the same; it is no defence against tampering.
/// </summary>
public static class StateHash
{
    private const ulong Offset = 14695981039346656037; // FNV-1a 64-bit
    private const ulong Prime = 1099511628211;

    /// <summary>
    /// Hashes the state <see cref="ISaveStates.SaveState"/> writes, without the host's sound output
    /// (<see cref="StateWriter.ForHash"/>), so the same game hashes the same at any sample rate. Call it between frames.
    /// </summary>
    public static ulong Of(ISaveStates console)
    {
        ArgumentNullException.ThrowIfNull(console);
        var writer = new StateWriter { ForHash = true };
        console.SaveState(writer);
        return Of(writer.Written);
    }

    /// <summary>FNV-1a over <paramref name="bytes"/>.</summary>
    public static ulong Of(ReadOnlySpan<byte> bytes)
    {
        ulong hash = Offset;
        foreach (byte b in bytes) hash = (hash ^ b) * Prime;
        return hash;
    }
}
