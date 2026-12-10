using AcidBoy.Core;

namespace AcidBoy.GB;

[Flags]
public enum InterruptFlags : byte
{
    None = 0,
    VBlank = 1 << 0,
    LcdStat = 1 << 1,
    Timer = 1 << 2,
    Serial = 1 << 3,
    Joypad = 1 << 4,
}

/// <summary>The IF (0xFF0F) and IE (0xFFFF) registers.</summary>
public sealed class Interrupts
{
    private byte _flags;

    /// <summary>IF: pending interrupt requests (upper 3 bits always read as 1).</summary>
    public byte Flags
    {
        get => (byte)(_flags | 0xE0);
        set => _flags = (byte)(value & 0x1F);
    }

    /// <summary>IE: interrupt enable mask (all 8 bits are readable/writable).</summary>
    public byte Enable { get; set; }

    /// <summary>Interrupts that are both requested and enabled.</summary>
    public int Pending => _flags & Enable & 0x1F;

    internal void Save(StateWriter w)
    {
        w.BeginChunk("INT ", 1);
        w.Write(_flags);
        w.Write(Enable);
        w.EndChunk();
    }

    internal void Load(StateReader r)
    {
        r.OpenChunk("INT ", 1);
        _flags = (byte)(r.ReadByte() & 0x1F);
        Enable = r.ReadByte();
        r.EndChunk();
    }

    public void Request(InterruptFlags flag) => _flags |= (byte)flag;

    public void Clear(int bit) => _flags &= (byte)~(1 << bit);
}
