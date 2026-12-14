using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>
/// The IO area (0x04000000-0x040003FF) as 16-bit registers. Each component registers the registers it owns; the
/// bus turns 8- and 32-bit accesses into 16-bit ones (a byte write passes a mask of 0x00FF or 0xFF00, with the
/// byte already shifted into place). CONTRACT (phase 3, T0).
/// </summary>
public sealed class IoRegisters
{
    public const int Size = 0x400;

    /// <summary>Writes <paramref name="value"/> under <paramref name="mask"/>: bits outside the mask must stay.</summary>
    public delegate void WriteHandler(ushort value, ushort mask);

    private readonly Func<ushort>?[] _read = new Func<ushort>?[Size / 2];
    private readonly WriteHandler?[] _write = new WriteHandler?[Size / 2];
    private readonly ushort[] _plain = new ushort[Size / 2];
    private readonly bool[] _registered = new bool[Size / 2];

    /// <summary>
    /// Registers the halfword at <paramref name="offset"/> (even, below 0x400). A null <paramref name="read"/> makes it
    /// write-only (reads give 0); a null <paramref name="write"/> makes it read-only.
    /// </summary>
    public void Register(uint offset, Func<ushort>? read, WriteHandler? write)
    {
        if ((offset & 1) != 0 || offset >= Size)
            throw new ArgumentOutOfRangeException(nameof(offset));
        int slot = (int)(offset >> 1);
        if (_registered[slot])
            throw new InvalidOperationException($"IO register 0x{offset:X3} is already registered.");
        _registered[slot] = true;
        _read[slot] = read;
        _write[slot] = write;
    }

    /// <summary>True when a component owns the halfword at <paramref name="offset"/>.</summary>
    public bool IsRegistered(uint offset) => offset < Size && _registered[offset >> 1];

    /// <summary>
    /// Reads the halfword at <paramref name="offset"/> (bit 0 ignored). Unregistered registers read back what was
    /// last written, so unimplemented hardware still behaves like plain memory.
    /// </summary>
    public ushort Read16(uint offset)
    {
        if (offset >= Size) return 0;
        int slot = (int)(offset >> 1);
        if (!_registered[slot]) return _plain[slot];
        return _read[slot]?.Invoke() ?? 0;
    }

    /// <summary>Writes the halfword at <paramref name="offset"/> (bit 0 ignored) under <paramref name="mask"/>.</summary>
    public void Write16(uint offset, ushort value, ushort mask = 0xFFFF)
    {
        if (offset >= Size) return;
        int slot = (int)(offset >> 1);
        if (!_registered[slot])
        {
            _plain[slot] = (ushort)((_plain[slot] & ~mask) | (value & mask));
            return;
        }
        _write[slot]?.Invoke(value, mask);
    }

    /// <summary>The unregistered halfwords, which act as plain memory; registered ones belong to their components' states.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("IO  ", 1);
        writer.Write(_plain);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("IO  ", 1);
        reader.ReadInto<ushort>(_plain);
        reader.EndChunk();
    }

    /// <summary>The plain value stored at <paramref name="offset"/>, whether or not a component owns it now (old states).</summary>
    internal ushort PlainValue(uint offset) => offset < Size ? _plain[offset >> 1] : (ushort)0;

    /// <summary>Merges a masked write into a register's current value: the usual body of a write handler.</summary>
    public static ushort Merge(ushort current, ushort value, ushort mask) => (ushort)((current & ~mask) | (value & mask));
}
