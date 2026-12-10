using AcidBoy.Core;

namespace AcidBoy.GB.Sgb;

/// <summary>
/// Decodes Super Game Boy command packets from writes to the P1 select bits.
///
/// Protocol: P14 and P15 both low (0x00) is a reset pulse that starts a packet. Then 128 data bits
/// follow, least significant bit first: 0x20 (P15 high, P14 low) sends a 0 and 0x10 sends a 1, and
/// each bit is followed by 0x30. A final 0 bit ends the packet. The first byte of the first packet
/// holds <c>command &lt;&lt; 3 | packetCount</c>; a command spans 1-7 packets of 16 bytes.
/// </summary>
public sealed class SgbPacketReceiver
{
    public const int PacketSize = 16;
    public const int MaxPackets = 7;

    private readonly byte[] _packet = new byte[PacketSize];
    private readonly byte[] _command = new byte[PacketSize * MaxPackets];
    private bool _receiving;
    private bool _readyForBit;
    private int _bitIndex;
    private int _packetsExpected;
    private int _packetsReceived;

    public delegate void CommandHandler(SgbCommand command, ReadOnlySpan<byte> data);

    /// <summary>Raised once all packets of a command arrived. <c>data</c> includes the header byte.</summary>
    public event CommandHandler? CommandReceived;

    internal void Save(StateWriter w)
    {
        w.BeginChunk("SGBP", 1);
        w.Write(_packet);
        w.Write(_command);
        w.Write(_receiving);
        w.Write(_readyForBit);
        w.Write(_bitIndex);
        w.Write(_packetsExpected);
        w.Write(_packetsReceived);
        w.EndChunk();
    }

    internal void Load(StateReader r)
    {
        r.OpenChunk("SGBP", 1);
        r.ReadInto<byte>(_packet);
        r.ReadInto<byte>(_command);
        _receiving = r.ReadBool();
        _readyForBit = r.ReadBool();
        _bitIndex = Math.Clamp(r.ReadInt32(), 0, PacketSize * 8);
        _packetsExpected = Math.Clamp(r.ReadInt32(), 0, MaxPackets);
        _packetsReceived = Math.Clamp(r.ReadInt32(), 0, Math.Max(0, _packetsExpected - 1));
        r.EndChunk();
    }

    /// <summary>Feeds the P14/P15 select bits (value &amp; 0x30) of a P1 write.</summary>
    public void OnSelectWrite(int select)
    {
        switch (select & 0x30)
        {
            case 0x00: // reset pulse
                _receiving = true;
                _readyForBit = false;
                _bitIndex = 0;
                Array.Clear(_packet);
                break;

            case 0x30:
                if (_receiving) _readyForBit = true;
                break;

            default:
                if (!_receiving || !_readyForBit) return;
                _readyForBit = false;
                int bit = select == 0x10 ? 1 : 0;

                if (_bitIndex < PacketSize * 8)
                {
                    _packet[_bitIndex >> 3] |= (byte)(bit << (_bitIndex & 7));
                    _bitIndex++;
                }
                else
                {
                    // Stop bit: must be 0, otherwise the packet is discarded.
                    _receiving = false;
                    if (bit == 0) PacketComplete();
                }
                break;
        }
    }

    private void PacketComplete()
    {
        if (_packetsReceived == 0)
            _packetsExpected = Math.Max(1, _packet[0] & 0x07);

        _packet.CopyTo(_command, _packetsReceived * PacketSize);
        if (++_packetsReceived < _packetsExpected) return;

        _packetsReceived = 0;
        var command = (SgbCommand)(_command[0] >> 3);
        CommandReceived?.Invoke(command, _command.AsSpan(0, _packetsExpected * PacketSize));
    }
}
