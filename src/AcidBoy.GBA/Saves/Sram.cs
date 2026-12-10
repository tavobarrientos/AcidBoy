using AcidBoy.Core;

namespace AcidBoy.GBA.Saves;

/// <summary>
/// 32 KB of battery-backed SRAM, or FRAM, which works the same (GBATEK "GBA Cart Backup SRAM/FRAM"). It is mapped at
/// 0x0E000000-0x0E007FFF and mirrored through the 64 KB window the bus passes.
/// </summary>
public sealed class Sram : ISaveChip
{
    public const int Size = 0x8000;

    private readonly byte[] _data = new byte[Size];

    /// <summary>An SRAM no game has written yet: every byte reads 0xFF.</summary>
    public Sram() => _data.AsSpan().Fill(0xFF);

    public SaveType Type => SaveType.Sram;
    public bool Dirty { get; set; }

    public byte Read(uint address) => _data[address & (Size - 1)];

    public byte Peek(uint address) => _data[address & (Size - 1)];

    public void Write(uint address, byte value)
    {
        ref byte cell = ref _data[address & (Size - 1)];
        if (cell == value) return;
        cell = value;
        Dirty = true;
    }

    /// <summary>The data; loading marks it dirty, so the apps write the .sav the state brought back.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("SRAM", 1);
        writer.Write(_data);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("SRAM", 1);
        reader.ReadInto<byte>(_data);
        reader.EndChunk();
        Dirty = true;
    }

    public byte[] Export() => (byte[])_data.Clone();

    /// <summary>Loads a .sav image: shorter images fill the start, longer ones are cut at 32 KB.</summary>
    public void Import(ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, Size)].CopyTo(_data);
}
