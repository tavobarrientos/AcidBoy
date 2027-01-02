using AcidBoy.Core;

namespace AcidBoy.GB.Cartridges;

/// <summary>
/// MBC3 memory bank controller (cartridge types 0x0F-0x13; 0x0F and 0x10 include the RTC).
///
/// Registers (write-only, selected by address):
///   0x0000-0x1FFF  RAM/RTC enable - 0x0A in the low nibble enables RAM and RTC access.
///   0x2000-0x3FFF  ROM bank       - 7 bits (8 bits on MBC30-sized ROMs); 0 is translated to 1.
///   0x4000-0x5FFF  RAM bank / RTC - 0x00-0x07 select a RAM bank, 0x08-0x0C an RTC register.
///   0x6000-0x7FFF  Latch clock    - writing 0x00 then 0x01 latches the RTC registers.
/// 0x0000-0x3FFF always maps ROM bank 0.
///
/// Battery saves use the common layout: RAM followed by a 48-byte RTC footer.
/// </summary>
public sealed class Mbc3Cartridge : Cartridge
{
    private readonly RealTimeClock? _rtc;
    private readonly TimeProvider _timeProvider;
    private readonly int _romBankBits;

    private bool _ramEnabled;
    private int _romBank = 1;
    private int _select;
    private int _lastLatchWrite = 0xFF;

    public Mbc3Cartridge(byte[] rom, CartridgeHeader header, TimeProvider? timeProvider = null) : base(rom, header)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        if (header.CartridgeType is 0x0F or 0x10)
            _rtc = new RealTimeClock();
        // MBC30 (e.g. Japanese Pokémon Crystal) uses all 8 bits for 4 MiB ROMs.
        _romBankBits = Rom.Length > 0x200000 ? 0xFF : 0x7F;
    }

    /// <summary>The cartridge's real-time clock, or null if it has none.</summary>
    public RealTimeClock? Clock => _rtc;

    public override bool HasBattery => Header.HasBattery && (Ram.Length > 0 || _rtc is not null);
    public override bool RequiresTick => _rtc is not null;

    internal int CurrentRomBank => _romBank & RomBankMask;

    public override void Tick(int dots) => _rtc?.Tick(dots);

    public override byte Read(ushort address)
    {
        if (address < 0x4000)
            return Rom[address];

        if (address < 0x8000)
            return Rom[CurrentRomBank * RomBankSize + (address - 0x4000)];

        if (address is >= 0xA000 and < 0xC000 && _ramEnabled)
        {
            if (_select <= 0x07)
                return Ram.Length > 0 ? Ram[RamOffset(address)] : (byte)0xFF;
            if (_rtc is not null && _select <= 0x0C)
                return _rtc.Read(_select - 0x08);
        }

        return 0xFF;
    }

    public override void Write(ushort address, byte value)
    {
        switch (address >> 13)
        {
            case 0: // 0x0000-0x1FFF
                _ramEnabled = (value & 0x0F) == 0x0A;
                break;
            case 1: // 0x2000-0x3FFF
                _romBank = value & _romBankBits;
                if (_romBank == 0) _romBank = 1;
                break;
            case 2: // 0x4000-0x5FFF
                _select = value & 0x0F;
                break;
            case 3: // 0x6000-0x7FFF
                if (_lastLatchWrite == 0x00 && value == 0x01) _rtc?.Latch();
                _lastLatchWrite = value;
                break;
            case 5: // 0xA000-0xBFFF
                if (!_ramEnabled) return;
                if (_select <= 0x07 && Ram.Length > 0)
                {
                    Ram[RamOffset(address)] = value;
                    RamDirty = true;
                }
                else if (_rtc is not null && _select is >= 0x08 and <= 0x0C)
                {
                    _rtc.Write(_select - 0x08, value);
                    RamDirty = true;
                }
                break;
        }
    }

    private protected override void SaveMapper(StateWriter w)
    {
        w.Write(_ramEnabled);
        w.Write(_romBank);
        w.Write(_select);
        w.Write(_lastLatchWrite);
        w.Write(_rtc is not null);
        _rtc?.Save(w);
    }

    /// <summary>The clock comes back exactly as saved: unlike a battery save, a state never catches up on
    /// wall-clock time here. The apps do that after a load (<see cref="ICatchUpClock"/>).</summary>
    private protected override void LoadMapper(StateReader r)
    {
        _ramEnabled = r.ReadBool();
        _romBank = Math.Max(1, r.ReadInt32() & _romBankBits);
        _select = r.ReadInt32() & 0x0F;
        _lastLatchWrite = r.ReadInt32();
        bool hasRtc = r.ReadBool();
        if (hasRtc != _rtc is not null)
            throw new StateException("This state is for another game.");
        _rtc?.Load(r);
    }

    public override void Reset()
    {
        _ramEnabled = false;
        _romBank = 1;
        _select = 0;
        _lastLatchWrite = 0xFF;
    }

    public override byte[] ExportSaveData()
    {
        if (_rtc is null) return base.ExportSaveData();

        var data = new byte[Ram.Length + RealTimeClock.SaveFooterLength];
        Ram.CopyTo(data, 0);
        _rtc.WriteFooter(data.AsSpan(Ram.Length), _timeProvider.GetUtcNow());
        return data;
    }

    public override void ImportSaveData(ReadOnlySpan<byte> data)
    {
        base.ImportSaveData(data);
        if (_rtc is not null && data.Length >= Ram.Length + 44)
            _rtc.ReadFooter(data[Ram.Length..], _timeProvider.GetUtcNow());
    }

    private int RamOffset(ushort address) =>
        ((_select & 0x07) * RamBankSize + (address - 0xA000)) % Ram.Length;
}
