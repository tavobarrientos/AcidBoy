using AcidBoy.Core;

namespace AcidBoy.GBA.Saves;

/// <summary>
/// A 64 KB or 128 KB flash chip (GBATEK "GBA Cart Backup Flash ROM"): commands are written as 0xAA to 0x5555 and
/// 0x55 to 0x2AAA, then the command byte. It handles the ID mode, chip and 4 KB sector erase, byte program and,
/// on the 128 KB chip, the bank switch. Erasing and programming finish at once, so the games' polling loops see
/// the result on their first read. It identifies as a Panasonic chip (0x1B32) at 64 KB and a Sanyo chip (0x1362)
/// at 128 KB, IDs the games' flash libraries accept (Pokemon Ruby, Sapphire and Emerald probe for the Sanyo one).
/// </summary>
public sealed class Flash : ISaveChip
{
    public const int BankSize = 0x10000, SectorSize = 0x1000;

    /// <summary>Panasonic MN63F805MNP: device 0x1B, manufacturer 0x32.</summary>
    public const ushort Id64 = 0x1B32;

    /// <summary>Sanyo LE26FV10N1TS: device 0x13, manufacturer 0x62.</summary>
    public const ushort Id128 = 0x1362;

    private enum Phase { Ready, GotAa, Got55 }

    private readonly byte[] _data;
    private readonly ushort _id;
    private Phase _phase;
    private bool _idMode, _erasePrepared, _programNext, _bankNext;
    private int _bankBase;

    /// <param name="banks">1 for 64 KB, 2 for 128 KB.</param>
    public Flash(int banks)
    {
        if (banks is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(banks));
        _data = new byte[banks * BankSize];
        _data.AsSpan().Fill(0xFF);
        _id = banks == 2 ? Id128 : Id64;
    }

    public SaveType Type => _data.Length > BankSize ? SaveType.Flash128 : SaveType.Flash64;
    public bool Dirty { get; set; }

    /// <summary>The bank reads and writes go to (0 or 1).</summary>
    public int Bank => _bankBase / BankSize;

    /// <summary>True between the 0x90 (enter ID mode) and 0xF0 (leave it) commands.</summary>
    public bool IdMode => _idMode;

    public byte Read(uint address) => Peek(address);

    public byte Peek(uint address)
    {
        address &= BankSize - 1;
        if (_idMode && address < 2) return (byte)(address == 0 ? _id : _id >> 8);
        return _data[_bankBase + (int)address];
    }

    public void Write(uint address, byte value)
    {
        address &= BankSize - 1;
        if (_programNext)
        {
            _programNext = false;
            Store(_bankBase + (int)address, value);
            return;
        }
        if (_bankNext)
        {
            _bankNext = false;
            if (address == 0) _bankBase = (value & 1) * BankSize;
            return;
        }

        switch (_phase)
        {
            case Phase.Ready:
                if (address == 0x5555 && value == 0xAA) _phase = Phase.GotAa;
                else if (value == 0xF0) _idMode = false; // GBATEK: a lone 0xF0 ends a command (Macronix); libraries also send it after leaving ID mode
                return;
            case Phase.GotAa:
                _phase = address == 0x2AAA && value == 0x55 ? Phase.Got55 : Phase.Ready;
                return;
        }

        _phase = Phase.Ready;
        if (_erasePrepared)
        {
            _erasePrepared = false;
            if (address == 0x5555 && value == 0x10) Erase(0, _data.Length);
            else if (value == 0x30) Erase(_bankBase + (int)(address & ~(uint)(SectorSize - 1)), SectorSize);
            return;
        }
        if (address != 0x5555) return;
        switch (value)
        {
            case 0x90: _idMode = true; break;
            case 0xF0: _idMode = false; break;
            case 0x80: _erasePrepared = true; break;
            case 0xA0: _programNext = true; break;
            case 0xB0: _bankNext = _data.Length > BankSize; break;
        }
    }

    /// <summary>Drops any half-written command, the ID mode and the bank (a new console), keeping the data.</summary>
    public void ResetState()
    {
        _phase = Phase.Ready;
        _idMode = _erasePrepared = _programNext = _bankNext = false;
        _bankBase = 0;
    }

    /// <summary>The data and the command in progress; loading marks the data dirty.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("FLSH", 1);
        writer.Write(_data);
        writer.Write((int)_phase);
        writer.Write(_idMode);
        writer.Write(_erasePrepared);
        writer.Write(_programNext);
        writer.Write(_bankNext);
        writer.Write(_bankBase);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("FLSH", 1);
        reader.ReadInto<byte>(_data);
        int phase = reader.ReadInt32();
        _phase = phase is >= (int)Phase.Ready and <= (int)Phase.Got55 ? (Phase)phase : Phase.Ready;
        _idMode = reader.ReadBool();
        _erasePrepared = reader.ReadBool();
        _programNext = reader.ReadBool();
        _bankNext = reader.ReadBool();
        int bankBase = reader.ReadInt32();
        _bankBase = bankBase == BankSize && _data.Length > BankSize ? BankSize : 0;
        reader.EndChunk();
        Dirty = true;
    }

    private void Store(int offset, byte value)
    {
        if (_data[offset] == value) return;
        _data[offset] = value;
        Dirty = true;
    }

    private void Erase(int offset, int length)
    {
        var area = _data.AsSpan(offset, length);
        if (!area.ContainsAnyExcept((byte)0xFF)) return; // already erased: nothing changed
        area.Fill(0xFF);
        Dirty = true;
    }

    /// <summary>A copy of the whole chip (64 or 128 KB), so a host writing it never sees a half-done erase or program.</summary>
    public byte[] Export() => (byte[])_data.Clone();

    /// <summary>Loads a .sav image: shorter images fill the start, longer ones are cut at the chip's size.</summary>
    public void Import(ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, _data.Length)].CopyTo(_data);
}
