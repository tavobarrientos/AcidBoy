using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>The serial port's mode, from RCNT bits 14-15 and SIOCNT bits 12-13 (GBATEK "SIO Control Registers Summary").</summary>
public enum SioMode
{
    Normal8,
    Normal32,
    Multiplayer,
    Uart,
    GeneralPurpose,
    JoyBus,
}

/// <summary>
/// The serial port (GBATEK "GBA Communication Ports"): SIODATA32/SIOMULTI0-3 (0x120-0x126), SIOCNT (0x128),
/// SIOMLT_SEND/SIODATA8 (0x12A) and RCNT (0x134), and the console's end of the link cable.
/// <para>
/// <b>Normal mode</b> ("SIO Normal Mode"), 8 or 32 bits. With the internal clock this console is the master: setting
/// the start bit sends its data to the cable (<see cref="ILinkCable.TransferStarted"/>) and the partner's word
/// arrives through <see cref="SetReply"/>; the transfer ends after 8 or 32 bits at 256 KHz (64 cycles a bit) or 2 MHz
/// (8 cycles). With the external clock the start bit only arms the port (<see cref="Listening"/>) until the partner
/// clocks a word in through <see cref="Receive"/>; that transfer ends 8 or 32 bits at 256 KHz later, the rate GBATEK
/// says links between two GBAs use. Completion clears the start bit, fills the data register and requests the
/// serial IRQ if bit 14 is set.
/// </para>
/// <para>
/// <b>Multiplayer mode</b> ("SIO Multi-Player Mode"), two players on the cable. The parent
/// (<see cref="PlayerId"/> 0) reads SI low, a child high; SD reads high while a cable is plugged. Only the parent's
/// start bit works: it sends SIOMLT_SEND to the cable, sets busy and resets SIOMULTI0-3 to 0xFFFF; a child gets
/// busy when the parent's word reaches it. At the end every unit holds the parent's word in SIOMULTI0, the child's
/// in SIOMULTI1 and 0xFFFF for the absent units 2 and 3, its ID in bits 4-5, busy cleared and the IRQ. The time
/// comes from GBATEK's "Transmission Time": 18 bits per unit (start bit, 16 data bits, stop bit) at the baud rate,
/// so 36 bits for two units. The delay between units and the final timeout, which GBATEK calls unknown, are not
/// counted.
/// </para>
/// <para>
/// Completion, the busy bit clearing and the IRQ all happen in <see cref="EventId.Serial"/>, so the CPU's idle-loop
/// skip sees them as an event. A master whose bits run out before the reply sets <see cref="WaitingForLink"/> and
/// the console stops (<see cref="GameBoyAdvance.RunCycles"/>) until <see cref="SetReply"/> or
/// <see cref="Disconnect"/>; the transfer then completes at the next event check.
/// </para>
/// <para>
/// <b>No cable</b> is a console with nothing plugged in: SI reads high (so a Multiplayer console is a child and its
/// start bit is ignored), SD low, an internal-clock Normal transfer shifts in ones and an external-clock one never
/// ends. <b>UART, General Purpose and JOY Bus</b> keep their register values but move no data; choosing UART or
/// JOY Bus logs once. The JOY Bus registers (0x140-0x15A) stay plain IO storage.
/// </para>
/// <para>
/// The cable can't see the partner's mode, so SD ("all ready") is high whenever a cable is plugged and Normal mode's
/// SI (the partner's SO) reads low. A partner not in a matching mode answers all ones.
/// </para>
/// </summary>
public sealed class Sio
{
    public const uint MultiOffset = 0x120, ControlOffset = 0x128, SendOffset = 0x12A, RcntOffset = 0x134;

    private const ushort InternalClock = 0x0001, FastClock = 0x0002, Start = 0x0080, IrqEnable = 0x4000;
    // SIOCNT bits a write keeps: everything but SI, SD, the ID, the error bit, busy (Multiplayer) and bit 15.
    private const ushort NormalWritable = 0x7F8B, MultiWritable = 0x7F03, StoredMask = 0x7FFF;
    // RCNT: bits 9-13 always read 0 (GBATEK "SIO Normal Mode").
    private const ushort RcntMask = 0xC1FF;

    /// <summary>Cycles per bit at 256 KHz and 2 MHz (GBATEK "SIO Normal Mode", "Transfer Rates").</summary>
    private const int SlowBit = GameBoyAdvance.ClockRate / 262_144, FastBit = GameBoyAdvance.ClockRate / 2_097_152;

    /// <summary>SIOCNT bits 0-1 in Multiplayer mode.</summary>
    private static readonly int[] BaudRates = [9600, 38400, 57600, 115200];

    /// <summary>Bits on the wire for two units: 18 each (GBATEK "SIO Multi-Player Mode", "Transmission Time").</summary>
    private const int MultiBits = 36;

    private enum Transfer : byte { None, Master, Slave }

    private readonly Scheduler _scheduler;
    private readonly InterruptController _interrupts;
    private readonly IoRegisters _io;

    private readonly ushort[] _multi = new ushort[4];
    private ushort _send, _control, _rcnt;
    private byte _id;
    private Transfer _transfer;
    private byte _bits;
    private uint _outgoing, _incoming;
    private bool _hasReply;
    private uint _reply;
    private bool _reportedUart, _reportedJoyBus;

    public Sio(Scheduler scheduler, IoRegisters io, InterruptController interrupts)
    {
        _scheduler = scheduler;
        _interrupts = interrupts;
        _io = io;
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            io.Register(MultiOffset + (uint)(2 * i), () => _multi[index],
                (v, m) => _multi[index] = IoRegisters.Merge(_multi[index], v, m));
        }
        io.Register(ControlOffset, () => Control, WriteControl);
        io.Register(SendOffset, () => _send, (v, m) => _send = IoRegisters.Merge(_send, v, m));
        io.Register(RcntOffset, () => _rcnt, (v, m) =>
        {
            _rcnt = (ushort)(IoRegisters.Merge(_rcnt, v, m) & RcntMask);
            ReportMode();
        });
        scheduler.Register(EventId.Serial, OnSerialEvent);
    }

    /// <summary>The cable plugged in, or null.</summary>
    public ILinkCable? Cable { get; set; }

    /// <summary>0 for the parent, 1 for the child (set by the cable).</summary>
    public int PlayerId { get; set; }

    /// <summary>True while a transfer this console clocks has run out of bits and the partner's word has not arrived.</summary>
    public bool WaitingForLink { get; private set; }

    /// <summary>How many transfers the game has started or armed, and how often it entered Multiplayer mode.</summary>
    public long TransferRequests { get; private set; }

    public SioMode Mode => (_rcnt & 0x8000) != 0
        ? (_rcnt & 0x4000) != 0 ? SioMode.JoyBus : SioMode.GeneralPurpose
        : (SioMode)((_control >> 12) & 3);

    /// <summary>True while the partner can clock a word in: an armed external-clock Normal port, or a Multiplayer child.</summary>
    public bool Listening => Mode switch
    {
        SioMode.Normal8 or SioMode.Normal32 => (_control & (Start | InternalClock)) == Start && _transfer == Transfer.None,
        SioMode.Multiplayer => Cable is not null && PlayerId != 0,
        _ => false,
    };

    /// <summary>True while the start (or busy) bit is set in Normal or Multiplayer mode.</summary>
    public bool TransferRequested => Mode is SioMode.Normal8 or SioMode.Normal32 or SioMode.Multiplayer && (_control & Start) != 0;

    /// <summary>SIOCNT as the game reads it.</summary>
    public ushort Control
    {
        get
        {
            switch ((_control >> 12) & 3)
            {
                case 0 or 1:
                    return (ushort)((_control & NormalWritable) | (Cable is null ? 0x0004 : 0));
                case 2:
                    int si = Cable is null || PlayerId != 0 ? 0x0004 : 0, sd = Cable is not null ? 0x0008 : 0;
                    return (ushort)((_control & (MultiWritable | Start)) | si | sd | (_id << 4));
                default:
                    return _control;
            }
        }
    }

    /// <summary>RCNT.</summary>
    public ushort Rcnt => _rcnt;

    /// <summary>
    /// The partner clocked <paramref name="fromParent"/> in. Returns this console's word: SIOMLT_SEND for a Multiplayer
    /// console, the data register for an armed external-clock Normal port of the same length, all ones otherwise.
    /// </summary>
    public LinkWord Receive(LinkWord fromParent)
    {
        SioMode mode = Mode;
        if (mode == SioMode.Multiplayer && fromParent.Bits == 16 && _transfer != Transfer.Master)
        {
            if (_transfer == Transfer.Slave) CompleteSlave(); // the next word came before this one ended
            _outgoing = _send;
            _incoming = fromParent.Data & 0xFFFF;
            _control |= Start;
            Array.Fill(_multi, (ushort)0xFFFF);
            BeginSlave(16, MultiCycles());
            return new LinkWord(_outgoing, 16);
        }
        byte bits = mode == SioMode.Normal32 ? (byte)32 : (byte)8;
        if (mode is SioMode.Normal8 or SioMode.Normal32 && fromParent.Bits == bits
            && (_control & (Start | InternalClock)) == Start && _transfer == Transfer.None)
        {
            _outgoing = NormalData(bits);
            _incoming = fromParent.Data;
            BeginSlave(bits, bits * SlowBit);
            return new LinkWord(_outgoing, bits);
        }
        return LinkWord.Idle(fromParent.Bits);
    }

    /// <summary>The partner's word for the transfer this console started; it may come before or after the bits run out.</summary>
    public void SetReply(LinkWord reply)
    {
        if (_transfer != Transfer.Master) return;
        _hasReply = true;
        _reply = reply.Data;
        if (WaitingForLink)
        {
            WaitingForLink = false;
            _scheduler.Schedule(EventId.Serial, _scheduler.Now); // completes at the next event check
        }
    }

    /// <summary>Unplugs <paramref name="cable"/> if it is the one plugged in; a transfer waiting for it ends as with no cable.</summary>
    public void Disconnect(ILinkCable cable)
    {
        if (!ReferenceEquals(Cable, cable)) return;
        Cable = null;
        if (WaitingForLink)
        {
            WaitingForLink = false;
            _scheduler.Schedule(EventId.Serial, _scheduler.Now);
        }
    }

    private void WriteControl(ushort value, ushort mask)
    {
        SioMode oldMode = Mode;
        ushort old = _control;
        ushort merged = (ushort)(IoRegisters.Merge(_control, value, mask) & StoredMask);
        SioMode mode = (_rcnt & 0x8000) != 0 ? oldMode : (SioMode)((merged >> 12) & 3);
        bool startWritten = (merged & Start) != 0;

        if (mode == SioMode.Multiplayer)
        {
            // Busy is read-only, except that the parent's write of 1 starts a transfer. Coming from another mode, the
            // start bit there (a Normal transfer, armed or running) is not a Multiplayer busy bit.
            bool entering = oldMode != SioMode.Multiplayer;
            if (entering && _transfer == Transfer.Master) CancelMaster();
            ushort busy = entering ? (ushort)0 : (ushort)(old & Start);
            _control = (ushort)((merged & ~Start) | busy);
            if (entering) TransferRequests++;
            if (startWritten && busy == 0 && Cable is not null && PlayerId == 0)
            {
                TransferRequests++;
                StartMaster();
            }
            ReportMode();
            return;
        }

        _control = merged;
        ReportMode();
        if (mode is not (SioMode.Normal8 or SioMode.Normal32)) return;
        if (!startWritten)
        {
            if (_transfer == Transfer.Master) CancelMaster(); // clearing the start bit stops our own transfer
            return;
        }
        if ((old & Start) != 0 && _transfer != Transfer.None) return; // already running
        if ((old & Start) == 0) TransferRequests++;
        if ((merged & InternalClock) != 0) StartMaster();
    }

    /// <summary>This console clocks a transfer: Normal mode's internal clock, or the Multiplayer parent.</summary>
    private void StartMaster()
    {
        int cycles;
        if (Mode == SioMode.Multiplayer)
        {
            _bits = 16;
            _outgoing = _send;
            Array.Fill(_multi, (ushort)0xFFFF);
            _control |= Start;
            cycles = MultiCycles();
        }
        else
        {
            _bits = Mode == SioMode.Normal32 ? (byte)32 : (byte)8;
            _outgoing = NormalData(_bits);
            cycles = _bits * ((_control & FastClock) != 0 ? FastBit : SlowBit);
        }
        _transfer = Transfer.Master;
        _hasReply = false;
        WaitingForLink = false;
        _scheduler.ScheduleIn(EventId.Serial, cycles);
        // Last: the cable may answer (SetReply) before TransferStarted returns.
        Cable?.TransferStarted(new LinkWord(_outgoing, _bits));
    }

    private void CancelMaster()
    {
        _transfer = Transfer.None;
        _hasReply = false;
        WaitingForLink = false;
        _scheduler.Cancel(EventId.Serial);
    }

    private void BeginSlave(byte bits, int cycles)
    {
        _bits = bits;
        _transfer = Transfer.Slave;
        _scheduler.ScheduleIn(EventId.Serial, cycles);
    }

    private void OnSerialEvent(long late)
    {
        switch (_transfer)
        {
            case Transfer.Master:
                if (!_hasReply && Cable is not null)
                {
                    WaitingForLink = true;
                    return;
                }
                uint reply = _hasReply ? _reply : LinkWord.Idle(_bits).Data;
                _transfer = Transfer.None;
                _hasReply = false;
                if (_bits == 16) FinishMulti(_outgoing, reply, 0);
                else FinishNormal(reply);
                break;
            case Transfer.Slave:
                CompleteSlave();
                break;
        }
    }

    private void CompleteSlave()
    {
        _scheduler.Cancel(EventId.Serial);
        _transfer = Transfer.None;
        if (_bits == 16) FinishMulti(_incoming, _outgoing, (byte)Math.Clamp(PlayerId, 1, 3));
        else FinishNormal(_incoming);
    }

    /// <summary>Every unit ends with the same SIOMULTI0-3: the parent's word, the child's, and 0xFFFF for absent units.</summary>
    private void FinishMulti(uint parent, uint child, byte id)
    {
        _multi[0] = (ushort)parent;
        _multi[1] = (ushort)child;
        _multi[2] = 0xFFFF;
        _multi[3] = 0xFFFF;
        _id = id;
        Finish();
    }

    private void FinishNormal(uint data)
    {
        if (_bits == 32)
        {
            _multi[0] = (ushort)data;
            _multi[1] = (ushort)(data >> 16);
        }
        else _send = (ushort)((_send & 0xFF00u) | (data & 0xFFu));
        Finish();
    }

    private void Finish()
    {
        _control &= unchecked((ushort)~Start);
        if ((_control & IrqEnable) != 0) _interrupts.Request(GbaInterrupt.Serial);
    }

    /// <summary>SIODATA8 or SIODATA32.</summary>
    private uint NormalData(byte bits) => bits == 32 ? (uint)(_multi[0] | _multi[1] << 16) : (uint)(_send & 0xFF);

    private int MultiCycles() => (int)((long)MultiBits * GameBoyAdvance.ClockRate / BaudRates[_control & 3]);

    private void ReportMode()
    {
        SioMode mode = Mode;
        if (mode == SioMode.Uart && !_reportedUart)
        {
            _reportedUart = true;
            Console.Error.WriteLine("GBA serial: UART mode is not emulated; its registers only keep their values.");
        }
        else if (mode == SioMode.JoyBus && !_reportedJoyBus)
        {
            _reportedJoyBus = true;
            Console.Error.WriteLine("GBA serial: JOY Bus mode is not emulated; its registers only keep their values.");
        }
    }

    /// <summary>
    /// The registers and the transfer in progress; its end is in the scheduler's state. Version 2 adds the partner's
    /// reply to a master's word under way: a local cable answers as the word starts, so a mirrored link's copy of a
    /// master needs it to end the word as the original does. A wait for a reply not there yet isn't saved: such a
    /// transfer ends as with nothing plugged in.
    /// </summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("SIO ", 2);
        writer.Write(_multi);
        writer.Write(_send);
        writer.Write(_control);
        writer.Write(_rcnt);
        writer.Write(_id);
        writer.Write((byte)_transfer);
        writer.Write(_bits);
        writer.Write(_outgoing);
        writer.Write(_incoming);
        writer.Write(TransferRequests);
        writer.Write(_hasReply);
        writer.Write(_hasReply ? _reply : 0u);
        writer.EndChunk();
    }

    /// <summary>
    /// Loads the chunk, or, for a state made before the serial port existed, takes the registers from the plain IO
    /// values the game last wrote there (the <c>IO  </c> chunk, loaded first).
    /// </summary>
    internal void LoadState(StateReader reader)
    {
        _hasReply = false;
        WaitingForLink = false;
        ushort? version = reader.TryOpenChunk("SIO ", 2);
        if (version is null)
        {
            for (int i = 0; i < 4; i++) _multi[i] = _io.PlainValue(MultiOffset + (uint)(2 * i));
            _control = (ushort)(_io.PlainValue(ControlOffset) & StoredMask);
            _send = _io.PlainValue(SendOffset);
            _rcnt = (ushort)(_io.PlainValue(RcntOffset) & RcntMask);
            _id = 0;
            _transfer = Transfer.None;
            _bits = 0;
            _outgoing = _incoming = 0;
            TransferRequests = 0;
            if (((_control >> 12) & 3) == 2) _control &= unchecked((ushort)~Start); // Multiplayer busy never ended
            return;
        }
        reader.ReadInto<ushort>(_multi);
        _send = reader.ReadUInt16();
        _control = (ushort)(reader.ReadUInt16() & StoredMask);
        _rcnt = (ushort)(reader.ReadUInt16() & RcntMask);
        _id = (byte)(reader.ReadByte() & 3);
        byte transfer = reader.ReadByte();
        _transfer = transfer <= (byte)Transfer.Slave ? (Transfer)transfer : Transfer.None;
        _bits = reader.ReadByte();
        if (_bits is not (0 or 8 or 16 or 32)) _bits = 0;
        if (_bits == 0) _transfer = Transfer.None; // 0 until the first transfer
        _outgoing = reader.ReadUInt32();
        _incoming = reader.ReadUInt32();
        TransferRequests = reader.ReadInt64();
        if (version >= 2)
        {
            _hasReply = reader.ReadBool() && _transfer == Transfer.Master;
            _reply = reader.ReadUInt32();
        }
        reader.EndChunk();
        // A master saved while it waited for the partner has no event left: it ends at once, as with no cable.
        if (_transfer != Transfer.None && !_scheduler.IsScheduled(EventId.Serial))
            _scheduler.Schedule(EventId.Serial, _scheduler.Now);
    }
}
