using AcidBoy.Core;

namespace AcidBoy.GBA;

// Save states (between frames only): the registers of every bank, the pipeline and the halt flag. Nothing here runs
// in the step loop.
public sealed partial class Arm7Tdmi
{
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("CPU ", 1);
        writer.Write(_r);
        writer.Write(_cpsr);
        writer.Write(_bankedHigh);
        writer.Write(_bankedSpLr);
        writer.Write(_spsr);
        writer.Write(_pipe0);
        writer.Write(_pipe1);
        writer.Write((int)_fetchAccess);
        writer.Write(_halted);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("CPU ", 1);
        reader.ReadInto<uint>(_r); // R and _r are the same array: copied into, never replaced
        _cpsr = reader.ReadUInt32(); // directly: the Cpsr setter would switch banks
        reader.ReadInto<uint>(_bankedHigh);
        reader.ReadInto<uint>(_bankedSpLr);
        reader.ReadInto<uint>(_spsr);
        _pipe0 = reader.ReadUInt32();
        _pipe1 = reader.ReadUInt32();
        _fetchAccess = (Access)reader.ReadInt32();
        _halted = reader.ReadBool();
        reader.EndChunk();

        _flushed = false;
        // The idle-loop detector starts over: skipping is exact, so where it was doesn't change the result.
        _loopTarget = 1;
        _loopRegistersValid = false;
        _stateChanges++;
    }
}
