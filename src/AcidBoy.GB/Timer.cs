using AcidBoy.Core;

namespace AcidBoy.GB;

/// <summary>
/// DIV/TIMA/TMA/TAC timer. DIV is the upper byte of a 16-bit counter that increments every
/// CPU clock; TIMA increments on the falling edge of a counter bit selected by TAC, which
/// reproduces the well known DIV-write and TAC-write glitches.
/// </summary>
public sealed class Timer
{
    private static readonly int[] TacBits = [1 << 9, 1 << 3, 1 << 5, 1 << 7];

    private readonly Interrupts _interrupts;
    private ushort _counter;
    private byte _tima;
    private byte _tma;
    private byte _tac;
    private int _reloadDelay;

    public Timer(Interrupts interrupts) => _interrupts = interrupts;

    internal ushort Counter { get => _counter; set => _counter = value; }

    internal void Save(StateWriter w)
    {
        w.BeginChunk("TIMR", 1);
        w.Write(_counter);
        w.Write(_tima);
        w.Write(_tma);
        w.Write(_tac);
        w.Write(_reloadDelay);
        w.EndChunk();
    }

    internal void Load(StateReader r)
    {
        r.OpenChunk("TIMR", 1);
        _counter = r.ReadUInt16();
        _tima = r.ReadByte();
        _tma = r.ReadByte();
        _tac = (byte)(r.ReadByte() & 0x07);
        _reloadDelay = r.ReadInt32();
        r.EndChunk();
    }

    /// <summary>Advances the timer by the given number of CPU clocks (T-cycles).</summary>
    public void Tick(int cycles)
    {
        for (int i = 0; i < cycles; i++)
        {
            if (_reloadDelay > 0 && --_reloadDelay == 0)
            {
                _tima = _tma;
                _interrupts.Request(InterruptFlags.Timer);
            }

            bool before = Signal();
            _counter++;
            if (before && !Signal()) IncrementTima();
        }
    }

    public byte Read(ushort address) => address switch
    {
        0xFF04 => (byte)(_counter >> 8),
        0xFF05 => _tima,
        0xFF06 => _tma,
        0xFF07 => (byte)(_tac | 0xF8),
        _ => 0xFF,
    };

    public void Write(ushort address, byte value)
    {
        switch (address)
        {
            case 0xFF04:
                ResetDivider();
                break;
            case 0xFF05:
                // Writing TIMA during the overflow delay cancels the pending reload.
                _reloadDelay = 0;
                _tima = value;
                break;
            case 0xFF06:
                _tma = value;
                break;
            case 0xFF07:
            {
                bool before = Signal();
                _tac = (byte)(value & 0x07);
                if (before && !Signal()) IncrementTima();
                break;
            }
        }
    }

    public void ResetDivider()
    {
        bool before = Signal();
        _counter = 0;
        if (before) IncrementTima();
    }

    private bool Signal() => (_tac & 0x04) != 0 && (_counter & TacBits[_tac & 0x03]) != 0;

    private void IncrementTima()
    {
        _tima++;
        if (_tima == 0) _reloadDelay = 4;
    }
}
