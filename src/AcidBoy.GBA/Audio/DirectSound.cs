using AcidBoy.Core;

namespace AcidBoy.GBA.Audio;

/// <summary>
/// The Direct Sound FIFOs A and B (GBATEK "GBA Sound Channel A and B - DMA Sound"): FIFO_A (0x0A0-0x0A2) and FIFO_B
/// (0x0A4-0x0A6) queue up to 32 signed 8-bit samples each. On each overflow of the timer SOUNDCNT_H (0x082) selects for
/// it (bit 10 for A, bit 14 for B), a FIFO plays its oldest sample; when 16 bytes or fewer are left it asks
/// DMA1/DMA2 for 16 more. The samples go nowhere until there is sound output; this keeps the games' sound drivers,
/// which wait on those DMAs, running.
/// </summary>
public sealed class DirectSound
{
    public const uint SoundCntH = 0x082, FifoA = 0x0A0, FifoB = 0x0A4;

    /// <summary>The FIFOs' addresses, as sound DMAs name them as their destination.</summary>
    public const uint FifoAAddress = 0x0400_0000 + FifoA, FifoBAddress = 0x0400_0000 + FifoB;

    public const int FifoSize = 32;

    /// <summary>A FIFO holding this many bytes or fewer asks for a DMA.</summary>
    public const int RefillLevel = 16;

    // SOUNDCNT_H: bits 11 and 15 reset the FIFOs and read 0; bits 4-7 don't exist.
    private const ushort Readable = 0x770F, ResetA = 0x0800, ResetB = 0x8000, TimerA = 0x0400, TimerB = 0x4000;

    private readonly Dma _dma;
    private readonly Fifo _a = new(), _b = new();
    private ushort _control;

    public DirectSound(IoRegisters io, Timers timers, Dma dma)
    {
        _dma = dma;
        io.Register(SoundCntH, () => _control, (v, m) => WriteControl(IoRegisters.Merge(_control, v, m), (ushort)(v & m)));
        io.Register(FifoA, null, (v, m) => _a.Write(v, m));
        io.Register(FifoA + 2, null, (v, m) => _a.Write(v, m));
        io.Register(FifoB, null, (v, m) => _b.Write(v, m));
        io.Register(FifoB + 2, null, (v, m) => _b.Write(v, m));
        timers.Overflow += OnTimerOverflow;
    }

    /// <summary>SOUNDCNT_H as it reads.</summary>
    public ushort Control => _control;

    /// <summary>SOUNDCNT_H bits 0-1: the PSG's volume, 0 = 25%, 1 = 50%, 2 = 100% (3 is prohibited).</summary>
    public int PsgVolume => _control & 3;

    /// <summary>SOUNDCNT_H bit 2 (A) or 3 (B): true for 100% volume, false for 50%.</summary>
    public bool FullVolume(int channel) => (_control & (channel == 0 ? 0x0004 : 0x0008)) != 0;

    /// <summary>SOUNDCNT_H bit 8 (A) or 12 (B): the channel plays on the right speaker.</summary>
    public bool RightEnabled(int channel) => (_control & (channel == 0 ? 0x0100 : 0x1000)) != 0;

    /// <summary>SOUNDCNT_H bit 9 (A) or 13 (B): the channel plays on the left speaker.</summary>
    public bool LeftEnabled(int channel) => (_control & (channel == 0 ? 0x0200 : 0x2000)) != 0;

    /// <summary>The bytes queued in FIFO A (channel 0) or B (channel 1).</summary>
    public int Count(int channel) => (channel == 0 ? _a : _b).Count;

    /// <summary>The sample FIFO A (channel 0) or B (channel 1) played last.</summary>
    public sbyte Sample(int channel) => (channel == 0 ? _a : _b).Current;

    /// <summary>
    /// Adds both channels' current samples to the sides SOUNDCNT_H enables: x 2 at 100% volume, x 1 at 50%. The same
    /// as <see cref="Sample"/>, <see cref="FullVolume"/>, <see cref="LeftEnabled"/> and <see cref="RightEnabled"/>,
    /// once per mixer sample.
    /// </summary>
    internal void Mix(ref int left, ref int right)
    {
        int control = _control;
        int a = _a.Current * ((control & 0x0004) != 0 ? 2 : 1);
        int b = _b.Current * ((control & 0x0008) != 0 ? 2 : 1);
        if ((control & 0x0200) != 0) left += a;
        if ((control & 0x0100) != 0) right += a;
        if ((control & 0x2000) != 0) left += b;
        if ((control & 0x1000) != 0) right += b;
    }

    /// <summary>SOUNDCNT_H and both FIFOs.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("DSND", 1);
        writer.Write(_control);
        _a.SaveState(writer);
        _b.SaveState(writer);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("DSND", 1);
        _control = (ushort)(reader.ReadUInt16() & Readable);
        _a.LoadState(reader);
        _b.LoadState(reader);
        reader.EndChunk();
    }

    private void WriteControl(ushort value, ushort written)
    {
        _control = (ushort)(value & Readable);
        if ((written & ResetA) != 0) _a.Clear();
        if ((written & ResetB) != 0) _b.Clear();
    }

    private void OnTimerOverflow(int timer)
    {
        if (timer > 1) return;
        if (((_control & TimerA) != 0 ? 1 : 0) == timer && _a.Play()) _dma.RequestFifo(FifoAAddress);
        if (((_control & TimerB) != 0 ? 1 : 0) == timer && _b.Play()) _dma.RequestFifo(FifoBAddress);
    }

    /// <summary>A 32-byte queue, filled by halfword (or byte) writes, low byte first.</summary>
    private sealed class Fifo
    {
        private readonly sbyte[] _bytes = new sbyte[FifoSize];
        private int _head;

        public int Count { get; private set; }
        public sbyte Current { get; private set; }

        public void Write(ushort value, ushort mask)
        {
            if ((mask & 0x00FF) != 0) Push((byte)value);
            if ((mask & 0xFF00) != 0) Push((byte)(value >> 8));
        }

        private void Push(byte value)
        {
            if (Count == FifoSize) return; // full: the byte is lost
            _bytes[(_head + Count) % FifoSize] = (sbyte)value;
            Count++;
        }

        /// <summary>Plays the next sample, if any; true when the FIFO wants a refill.</summary>
        public bool Play()
        {
            if (Count > 0)
            {
                Current = _bytes[_head];
                _head = (_head + 1) % FifoSize;
                Count--;
            }
            return Count <= RefillLevel;
        }

        public void SaveState(StateWriter writer)
        {
            writer.Write(_bytes);
            writer.Write(_head);
            writer.Write(Count);
            writer.Write(Current);
        }

        public void LoadState(StateReader reader)
        {
            reader.ReadInto<sbyte>(_bytes);
            _head = reader.ReadInt32() & (FifoSize - 1);
            Count = Math.Clamp(reader.ReadInt32(), 0, FifoSize);
            Current = reader.ReadSByte();
        }

        public void Clear()
        {
            _head = 0;
            Count = 0;
        }
    }
}
