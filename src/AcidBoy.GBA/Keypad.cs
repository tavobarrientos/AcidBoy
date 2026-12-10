using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>KEYINPUT (0x130, active low) and KEYCNT (0x132). GBATEK "GBA Keypad Input".</summary>
public sealed class Keypad
{
    public const uint KeyInputOffset = 0x130, KeyControlOffset = 0x132;

    private const ushort AllKeys = 0x03FF, IrqEnable = 0x4000, IrqAnd = 0x8000, ControlMask = 0xC3FF;

    /// <summary>KEYINPUT bit per <see cref="Button"/> ordinal (Right, Left, Up, Down, A, B, Select, Start, L, R).</summary>
    private static readonly ushort[] Bits = [1 << 4, 1 << 5, 1 << 6, 1 << 7, 1 << 0, 1 << 1, 1 << 2, 1 << 3, 1 << 9, 1 << 8];

    private readonly InterruptController _interrupts;
    private ushort _pressed;
    private ushort _control;

    public Keypad(IoRegisters io, InterruptController interrupts)
    {
        _interrupts = interrupts;
        io.Register(KeyInputOffset, () => KeyInput, null);
        io.Register(KeyControlOffset, () => _control, (v, m) =>
        {
            _control = (ushort)(IoRegisters.Merge(_control, v, m) & ControlMask);
            CheckIrq();
        });
    }

    /// <summary>KEYINPUT: a 0 bit is a pressed key.</summary>
    public ushort KeyInput => (ushort)(~_pressed & AllKeys);

    public ushort Control => _control;

    public void SetButton(Button button, bool pressed)
    {
        int index = (int)button;
        if ((uint)index >= (uint)Bits.Length) return;
        ushort old = _pressed;
        _pressed = pressed ? (ushort)(_pressed | Bits[index]) : (ushort)(_pressed & ~Bits[index]);
        if (_pressed != old) CheckIrq();
    }

    /// <summary>KEYCNT only: the buttons held are the host's, not part of a state.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("KEYS", 1);
        writer.Write(_control);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("KEYS", 1);
        _control = (ushort)(reader.ReadUInt16() & ControlMask);
        reader.EndChunk();
    }

    private void CheckIrq()
    {
        if ((_control & IrqEnable) == 0) return;
        int selected = _control & AllKeys;
        if (selected == 0) return;
        int held = _pressed & selected;
        bool condition = (_control & IrqAnd) != 0 ? held == selected : held != 0;
        if (condition) _interrupts.Request(GbaInterrupt.Keypad);
    }
}
