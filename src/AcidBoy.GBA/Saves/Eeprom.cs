using AcidBoy.Core;

namespace AcidBoy.GBA.Saves;

/// <summary>
/// A 512-byte or 8 KB serial EEPROM (GBATEK "GBA Cart Backup EEPROM"), driven one bit per halfword through DMA3:
/// <list type="bullet">
/// <item>read request: "11", the address (MSB first), "0"; then 68 bits are read: 4 dummy bits and 64 data bits;</item>
/// <item>write request: "10", the address, 64 data bits (MSB first), "0"; writing is immediate, so the ready bit
/// (bit 0 of a read) is always 1.</item>
/// </list>
/// The chip doesn't say its size: the address is 6 bits wide (512 bytes) or 14 bits (8 KB, of which the lower
/// 10 count). It is told by DMA3's latched count at the first request: 9 or 73 units mean 6 bits, 17 or 81 mean 14.
/// An imported .sav also tells it (512 bytes or less: 6 bits; more: 14) until the game's first request says otherwise.
/// <para>
/// .sav layout: the raw chip, 512 bytes or 8 KB, as mGBA, VBA-M and NanoBoyAdvance write it. While the size is still
/// unknown (nothing imported, no request the DMA count explains) and nothing was written, <see cref="Export"/> gives
/// nothing, so no file is created and a later 512-byte save isn't turned into 8 KB.
/// </para>
/// </summary>
public sealed class Eeprom : ISaveChip
{
    public const int SmallSize = 0x200, LargeSize = 0x2000;
    private const int ReadLength = 68, DummyBits = 4;
    private const int ReadRequest = 3, WriteRequest = 2;

    private readonly byte[] _data = new byte[LargeSize];
    private int _addressBits; // 0 until known
    private bool _sizeFromGame; // told by the DMA count, which overrides an imported file's size
    private bool _written;

    // The request being shifted in.
    private int _bitCount, _command, _width;
    private uint _address;
    private ulong _value;

    // The read being shifted out.
    private int _readBlock, _readPos = ReadLength;

    /// <summary>An EEPROM no game has written yet: every byte reads 0xFF.</summary>
    public Eeprom() => _data.AsSpan().Fill(0xFF);

    /// <summary>DMA3's latched unit count, asked at the first request to tell the address width.</summary>
    public Func<int>? DmaCount { get; set; }

    public SaveType Type => SaveType.Eeprom;
    public bool Dirty { get; set; }

    /// <summary>6 (512 bytes) or 14 (8 KB) once known, otherwise 0.</summary>
    public int AddressBits => _addressBits;

    /// <summary>True while a request is being shifted in (for tests).</summary>
    internal bool InRequest => _bitCount > 0;

    /// <summary>True while a read is being shifted out (for tests).</summary>
    internal bool Reading => _readPos < ReadLength;

    /// <summary>The size the chip turned out to be; 8 KB while it isn't known (the most it can hold).</summary>
    public int Size => _addressBits == 6 ? SmallSize : LargeSize;

    public byte Read(uint address)
    {
        byte bit = Peek(address);
        if (_readPos < ReadLength) _readPos++;
        return bit;
    }

    public byte Peek(uint address)
    {
        if (_readPos >= ReadLength) return 1; // ready
        if (_readPos < DummyBits) return 0;
        int bit = _readPos - DummyBits;
        return (byte)((_data[_readBlock * 8 + (bit >> 3)] >> (7 - (bit & 7))) & 1);
    }

    public void Write(uint address, byte value)
    {
        int bit = value & 1;
        int index = _bitCount++;
        if (index < 2)
        {
            _command = _command << 1 | bit;
            if (index == 1) StartRequest();
            return;
        }

        int addressEnd = 2 + _width;
        if (index < addressEnd)
        {
            _address = _address << 1 | (uint)bit;
            return;
        }

        if (_command == ReadRequest)
        {
            // index == addressEnd: the closing "0".
            _readBlock = (int)(_address & BlockMask());
            _readPos = 0;
            EndRequest();
            return;
        }

        if (index < addressEnd + 64)
        {
            _value = _value << 1 | (uint)bit;
            return;
        }

        int offset = (int)(_address & BlockMask()) * 8;
        _written = true;
        for (int i = 0; i < 8; i++)
        {
            byte b = (byte)(_value >> (56 - 8 * i));
            if (_data[offset + i] == b) continue;
            _data[offset + i] = b;
            Dirty = true;
        }
        EndRequest();
    }

    private void StartRequest()
    {
        if (_command is not (ReadRequest or WriteRequest))
        {
            EndRequest();
            return;
        }
        _readPos = ReadLength; // a new request ends any read in progress
        if (!_sizeFromGame)
        {
            int bits = (DmaCount?.Invoke() ?? 0) switch
            {
                9 or 73 => 6,
                17 or 81 => 14,
                _ => 0,
            };
            if (bits != 0)
            {
                _addressBits = bits;
                _sizeFromGame = true;
            }
        }
        _width = _addressBits == 0 ? 14 : _addressBits;
    }

    private void EndRequest()
    {
        _bitCount = 0;
        _command = 0;
        _address = 0;
        _value = 0;
    }

    private uint BlockMask() => _width == 6 ? 0x3Fu : 0x3FFu;

    /// <summary>Drops a half-sent request and any read in progress (a new console), keeping the data and size.</summary>
    public void ResetState()
    {
        EndRequest();
        _readPos = ReadLength;
    }

    /// <summary>The data, the size it learnt and the request or read in progress; loading marks the data dirty.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("EEPR", 1);
        writer.Write(_data);
        writer.Write(_addressBits);
        writer.Write(_sizeFromGame);
        writer.Write(_written);
        writer.Write(_bitCount);
        writer.Write(_command);
        writer.Write(_width);
        writer.Write(_address);
        writer.Write(_value);
        writer.Write(_readBlock);
        writer.Write(_readPos);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("EEPR", 1);
        reader.ReadInto<byte>(_data);
        int bits = reader.ReadInt32();
        _addressBits = bits is 6 or 14 ? bits : 0;
        _sizeFromGame = reader.ReadBool();
        _written = reader.ReadBool();
        _bitCount = Math.Max(reader.ReadInt32(), 0);
        _command = reader.ReadInt32();
        int width = reader.ReadInt32();
        _width = width is 0 or 6 or 14 ? width : 14; // 0 until the first request
        _address = reader.ReadUInt32();
        _value = reader.ReadUInt64();
        _readBlock = reader.ReadInt32() & 0x3FF;
        _readPos = Math.Clamp(reader.ReadInt32(), 0, ReadLength);
        reader.EndChunk();
        Dirty = true;
    }

    /// <summary>A copy of the chip at its size; empty while the size is unknown and nothing was written.</summary>
    public byte[] Export() => _addressBits == 0 && !_written ? [] : _data.AsSpan(0, Size).ToArray();

    /// <summary>
    /// Loads a .sav image: shorter images fill the start, longer ones are cut at 8 KB. Unless the game already told
    /// the size, 512 bytes or less make a 512-byte chip and more an 8 KB one.
    /// </summary>
    public void Import(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return;
        if (!_sizeFromGame) _addressBits = data.Length <= SmallSize ? 6 : 14;
        data[..Math.Min(data.Length, LargeSize)].CopyTo(_data);
    }
}
