using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>The interrupt sources (IE and IF bits).</summary>
[Flags]
public enum GbaInterrupt : ushort
{
    None = 0,
    VBlank = 1 << 0,
    HBlank = 1 << 1,
    VCount = 1 << 2,
    Timer0 = 1 << 3,
    Timer1 = 1 << 4,
    Timer2 = 1 << 5,
    Timer3 = 1 << 6,
    Serial = 1 << 7,
    Dma0 = 1 << 8,
    Dma1 = 1 << 9,
    Dma2 = 1 << 10,
    Dma3 = 1 << 11,
    Keypad = 1 << 12,
    GamePak = 1 << 13,
}

/// <summary>
/// IE (0x200), IF (0x202, write 1 to clear), IME (0x208) and HALTCNT (the high byte of 0x300). CONTRACT (phase 3, T0):
/// components call <see cref="Request"/>; the bus answers <see cref="IArmBus.IrqLine"/> and
/// <see cref="IArmBus.WakeLine"/> from <see cref="IrqLine"/> and <see cref="WakeLine"/>.
/// </summary>
public sealed class InterruptController
{
    public const uint IeOffset = 0x200, IfOffset = 0x202, ImeOffset = 0x208, HaltCntOffset = 0x300;

    private ushort _ie, _if;
    private bool _ime;
    private bool _irqLine; // IME and IE & IF, kept current by every change: the CPU reads it before each instruction
    private byte _postFlag;

    /// <summary>Raised by a write to HALTCNT: false halts the CPU, true stops it (both until an interrupt).</summary>
    public event Action<bool>? HaltRequested;

    public ushort Enable
    {
        get => _ie;
        set
        {
            _ie = (ushort)(value & 0x3FFF);
            Update();
        }
    }

    public ushort Flags => _if;

    public bool MasterEnable
    {
        get => _ime;
        set
        {
            _ime = value;
            Update();
        }
    }

    /// <summary>POSTFLG (0x300, low byte): 1 once the BIOS has booted.</summary>
    public byte PostFlag { get => _postFlag; set => _postFlag = value; }

    public bool IrqLine => _irqLine;
    public bool WakeLine => (_ie & _if) != 0;

    public void Request(GbaInterrupt interrupt)
    {
        _if |= (ushort)interrupt;
        Update();
    }

    private void Update() => _irqLine = _ime && (_ie & _if) != 0;

    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("IRQ ", 1);
        writer.Write(_ie);
        writer.Write(_if);
        writer.Write(_ime);
        writer.Write(_postFlag);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("IRQ ", 1);
        _ie = (ushort)(reader.ReadUInt16() & 0x3FFF);
        _if = reader.ReadUInt16();
        _ime = reader.ReadBool();
        _postFlag = reader.ReadByte();
        reader.EndChunk();
        Update(); // the cached IRQ line the CPU reads
    }

    /// <summary>Registers IE, IF, IME and POSTFLG/HALTCNT.</summary>
    public void Attach(IoRegisters io)
    {
        io.Register(IeOffset, () => _ie, (v, m) => Enable = IoRegisters.Merge(_ie, v, m));
        io.Register(IfOffset, () => _if, (v, m) =>
        {
            _if &= (ushort)~(v & m);
            Update();
        });
        io.Register(ImeOffset, () => (ushort)(_ime ? 1 : 0), (v, m) => { if ((m & 1) != 0) MasterEnable = (v & 1) != 0; });
        io.Register(ImeOffset + 2, () => 0, null);
        io.Register(HaltCntOffset, () => _postFlag, (v, m) =>
        {
            if ((m & 0x00FF) != 0) _postFlag = (byte)(v & 1);
            if ((m & 0xFF00) != 0) HaltRequested?.Invoke((v & 0x8000) != 0);
        });
    }
}
