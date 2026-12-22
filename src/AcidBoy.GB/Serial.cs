using AcidBoy.Core;
using AcidBoy.GB.Hardware;

namespace AcidBoy.GB;

/// <summary>
/// Serial port (SB 0xFF01, SC 0xFF02) and the console's end of the link cable.
/// <para>
/// With no cable (<see cref="Link"/> null), transfers driven by the internal clock complete after
/// 8 bits and shift in 0xFF; transfers waiting for an external clock never complete.
/// </para>
/// <para>
/// With a cable, the console that starts a transfer with its internal clock is the master: its
/// byte is sent to the partner when the transfer starts (<see cref="ILinkCable.TransferStarted"/>, an 8-bit <see cref="LinkWord"/>)
/// and the partner's byte is shifted in when the 8 bits are done. The partner (slave) receives the
/// byte through <see cref="ReceiveFromMaster"/>, which completes its transfer if it was waiting
/// for an external clock. If the reply has not arrived when the master's transfer ends (network
/// play), <see cref="WaitingForLink"/> is set and the console pauses until <see cref="SetReply"/>.
/// </para>
/// Every outgoing byte is also reported via <see cref="ByteTransferred"/>, which is how test ROMs
/// (e.g. Blargg's) print their results.
/// </summary>
public sealed class Serial
{
    private readonly Interrupts _interrupts;
    private readonly bool _fastSerial;
    private byte _data;
    private byte _control;
    private int _remaining;
    private bool _transferring;
    private byte? _reply;

    public Serial(Interrupts interrupts, HardwareModel model)
    {
        _interrupts = interrupts;
        _fastSerial = model.Supports(HardwareFeatures.FastSerial);
    }

    public event Action<byte>? ByteTransferred;

    /// <summary>The cable's other end, or null when nothing is plugged in.</summary>
    public ILinkCable? Link { get; set; }

    /// <summary>
    /// True while a master transfer has finished shifting but the partner's byte has not arrived.
    /// <see cref="GameBoy.RunFrame"/> and <see cref="GameBoy.RunDots"/> stop until it does.
    /// </summary>
    public bool WaitingForLink { get; private set; }

    /// <summary>True while this console is armed to receive a transfer clocked by the partner.</summary>
    public bool WaitingForExternalClock => (_control & 0x81) == 0x80;

    /// <summary>True while a transfer is requested (SC bit 7), with either clock.</summary>
    public bool TransferRequested => (_control & 0x80) != 0;

    /// <summary>How many times the game has requested a transfer (written SC with bit 7 set), even briefly.</summary>
    public long TransferRequests { get; private set; }

    /// <summary>
    /// The registers, the transfer under way and (version 2) the partner's byte for it if it already came: a cable in
    /// the same process answers as the transfer starts, so a console loaded from a state taken during one must finish
    /// it with that byte, as the original does (a mirrored link's copy).
    /// </summary>
    internal void Save(StateWriter w)
    {
        w.BeginChunk("SER ", 2);
        w.Write(_data);
        w.Write(_control);
        w.Write(_remaining);
        w.Write(_transferring);
        w.Write(TransferRequests);
        w.Write(_reply.HasValue);
        w.Write(_reply ?? 0);
        w.EndChunk();
    }

    /// <summary>
    /// A transfer in progress keeps its remaining time and the reply it already got. A wait for the partner is
    /// dropped: with no cable the transfer completes as if nothing were plugged in, with one it waits again.
    /// </summary>
    internal void Load(StateReader r)
    {
        ushort version = r.OpenChunk("SER ", 2);
        _data = r.ReadByte();
        _control = r.ReadByte();
        _remaining = r.ReadInt32();
        _transferring = r.ReadBool();
        TransferRequests = r.ReadInt64();
        _reply = null;
        if (version >= 2)
        {
            bool hasReply = r.ReadBool();
            byte reply = r.ReadByte();
            if (hasReply && _transferring) _reply = reply;
        }
        WaitingForLink = false;
        r.EndChunk();
    }

    public void Tick(int cycles)
    {
        if (!_transferring || WaitingForLink) return;
        _remaining -= cycles;
        if (_remaining > 0) return;

        if (Link is not null && _reply is null)
        {
            WaitingForLink = true;
            return;
        }
        Complete(_reply ?? 0xFF);
    }

    /// <summary>The partner's byte for the current master transfer (may arrive before or after it ends).</summary>
    public void SetReply(byte data)
    {
        if (!_transferring) return;
        _reply = data;
        if (WaitingForLink) Complete(data);
    }

    /// <summary>
    /// The partner (as master) clocked a byte into this console. Returns the byte this console
    /// shifted out. If this console was armed for an external clock, its transfer completes with
    /// <paramref name="data"/>; otherwise its registers are left alone.
    /// </summary>
    public byte ReceiveFromMaster(byte data)
    {
        byte outgoing = _data;
        if (!WaitingForExternalClock) return outgoing;

        ByteTransferred?.Invoke(outgoing);
        _data = data;
        _control &= 0x7F;
        _interrupts.Request(InterruptFlags.Serial);
        return outgoing;
    }

    /// <summary>
    /// Unplugs <paramref name="link"/> if it is the attached cable. A master transfer waiting for
    /// a reply completes as if nothing were connected (0xFF).
    /// </summary>
    public void Disconnect(ILinkCable link)
    {
        if (!ReferenceEquals(Link, link)) return;
        Link = null;
        if (WaitingForLink) Complete(0xFF);
    }

    public byte Read(ushort address) => address switch
    {
        0xFF01 => _data,
        0xFF02 => (byte)(_control | (_fastSerial ? 0x7C : 0x7E)),
        _ => 0xFF,
    };

    public void Write(ushort address, byte value)
    {
        if (address == 0xFF01)
        {
            _data = value;
            return;
        }

        _control = (byte)(value & (_fastSerial ? 0x83 : 0x81));
        if ((_control & 0x80) != 0) TransferRequests++;
        if ((_control & 0x81) != 0x81)
        {
            // Stopping a transfer (or switching to the external clock) cancels our own one.
            _transferring = false;
            WaitingForLink = false;
            return;
        }

        ByteTransferred?.Invoke(_data);
        // 8192 Hz shift clock -> 512 CPU clocks per bit (fast serial mode: 32x faster).
        int perBit = _fastSerial && (_control & 0x02) != 0 ? 16 : 512;
        _remaining = perBit * 8;
        _transferring = true;
        WaitingForLink = false;
        _reply = null;
        Link?.TransferStarted(new LinkWord(_data, 8));
    }

    private void Complete(byte incoming)
    {
        _transferring = false;
        WaitingForLink = false;
        _reply = null;
        _data = incoming;
        _control &= 0x7F;
        _interrupts.Request(InterruptFlags.Serial);
    }
}
