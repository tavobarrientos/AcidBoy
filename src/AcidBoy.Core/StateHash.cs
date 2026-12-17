namespace AcidBoy.Core;

/// <summary>
/// A 64-bit hash of a console's whole state, to check that two copies of a console (one per device in a mirrored
/// link) are still identical. Two consoles in the same state hash the same; it is no defence against tampering.
/// </summary>
public static class StateHash
{
    /// <summary>Hashes the state <see cref="ISaveStates.SaveState"/> writes. Call it between frames.</summary>
    public static ulong Of(ISaveStates console) => throw new NotImplementedException("Phase 10, commit 3");
}
