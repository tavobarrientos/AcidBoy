using AcidBoy.Core;

namespace AcidBoy.GBA.Audio;

/// <summary>
/// The four Game Boy sound channels as the GBA has them (GBATEK "GBA Sound Channel 1-4", "GBA Sound Control
/// Registers"): SOUND1CNT_L-SOUND4CNT_H (0x060-0x07E), SOUNDCNT_L (0x080), SOUNDCNT_X (0x084) and the wave RAM
/// (0x090-0x09F). SOUNDCNT_H (0x082) belongs to <see cref="DirectSound"/>.
/// <para>
/// Each halfword is the Game Boy's NRxy register bytes side by side (0x062 is NR11 and NR12, 0x064 is NR13 and NR14,
/// ...); a write handles each byte its mask covers, low byte first, so the trigger and length quirks follow the byte
/// written as on the Game Boy. The unused halfwords between them (0x066, 0x06A, 0x06E, 0x076, 0x07A, 0x07E, 0x086)
/// read 0, and so do write-only fields (lengths, frequencies, triggers).
/// </para>
/// <para>
/// No per-cycle tick: the channels catch up to <see cref="Scheduler.Now"/> when sampled or written, and the 512 Hz
/// frame sequencer runs on <see cref="EventId.PsgFrame"/> while SOUNDCNT_X bit 7 powers the PSG. Powering off clears
/// 0x060-0x081 and ignores writes there; the wave RAM stays writable.
/// </para>
/// </summary>
public sealed class Psg
{
    public const uint FirstRegister = 0x060, SoundCntL = 0x080, SoundCntX = 0x084, WaveRam = 0x090;

    /// <summary>The frame sequencer steps every 8192 Game Boy cycles: 512 Hz.</summary>
    public const int FrameSequencerPeriod = 32768;

    private const uint LastRegister = 0x087;
    private const ushort PowerBit = 0x0080;

    // The bits each halfword reads back, by (offset - 0x060) / 2 (GBATEK; write-only fields read 0).
    private static ReadOnlySpan<ushort> ReadMasks =>
    [
        0x007F, 0xFFC0, 0x4000, 0x0000, // SOUND1CNT_L, _H, _X, unused
        0xFFC0, 0x0000, 0x4000, 0x0000, // SOUND2CNT_L, unused, SOUND2CNT_H, unused
        0x00E0, 0xE000, 0x4000, 0x0000, // SOUND3CNT_L, _H, _X, unused
        0xFF00, 0x0000, 0x40FF, 0x0000, // SOUND4CNT_L, unused, SOUND4CNT_H, unused
        0xFF77, 0x0000, 0x0000, 0x0000, // SOUNDCNT_L, (SOUNDCNT_H), SOUNDCNT_X (built from the state), unused
    ];

    private readonly Scheduler _scheduler;
    private readonly PsgSquare _ch1 = new(hasSweep: true);
    private readonly PsgSquare _ch2 = new(hasSweep: false);
    private readonly PsgWave _ch3 = new();
    private readonly PsgNoise _ch4 = new();

    // The bytes last written to 0x060-0x081, by offset - 0x060.
    private readonly byte[] _registers = new byte[SoundCntL + 2 - FirstRegister];

    private bool _powered;
    private int _frameStep;
    private long _updated;

    public Psg(Scheduler scheduler, IoRegisters io)
    {
        _scheduler = scheduler;
        scheduler.Register(EventId.PsgFrame, OnFrame);
        for (uint offset = FirstRegister; offset <= SoundCntL; offset += 2)
        {
            uint at = offset;
            if (ReadMasks[(int)(at - FirstRegister) >> 1] == 0)
                io.Register(at, null, null); // unused: reads 0, writes do nothing
            else
                io.Register(at, () => ReadRegister(at), (v, m) => WriteRegister(at, v, m));
        }
        io.Register(SoundCntX, () => Status, (v, m) => WriteRegister(SoundCntX, v, m));
        io.Register(SoundCntX + 2, null, null);
        for (uint offset = WaveRam; offset < WaveRam + PsgWave.BankSize; offset += 2)
        {
            uint at = offset;
            io.Register(at, () => ReadWave(at), (v, m) => WriteWave(at, v, m));
        }
    }

    /// <summary>SOUNDCNT_X bit 7: the PSG is powered.</summary>
    public bool Powered => _powered;

    /// <summary>SOUNDCNT_X as it reads: bit 7 power, bits 0-3 the channels that play.</summary>
    public ushort Status => (ushort)((_powered ? PowerBit : 0) | (_ch1.Enabled ? 1 : 0) | (_ch2.Enabled ? 2 : 0)
        | (_ch3.Enabled ? 4 : 0) | (_ch4.Enabled ? 8 : 0));

    /// <summary>
    /// The PSG's output now, per side: each channel whose DAC is on contributes its 4-bit level as a signed value
    /// centred on zero (2 x level - 15, so -15..15; a channel stopped by its length or sweep with the DAC still on
    /// gives level 0, so -15), a channel whose DAC is off contributes 0. The contributions are summed over the
    /// channels SOUNDCNT_L enables on that side and multiplied by SOUNDCNT_L's volume + 1 (1-8): -480..480. Zero
    /// while SOUNDCNT_X bit 7 is off. SOUNDCNT_H's PSG volume is the mixer's to apply.
    /// </summary>
    public void Sample(out int left, out int right)
    {
        CatchUp(_scheduler.Now);
        left = 0;
        right = 0;
        if (!_powered) return;
        int enables = _registers[SoundCntL + 1 - FirstRegister];
        int c1 = _ch1.DacEnabled ? 2 * _ch1.Output - 15 : 0;
        int c2 = _ch2.DacEnabled ? 2 * _ch2.Output - 15 : 0;
        int c3 = _ch3.DacEnabled ? 2 * _ch3.Output - 15 : 0;
        int c4 = _ch4.DacEnabled ? 2 * _ch4.Output - 15 : 0;
        if ((enables & 0x01) != 0) right += c1;
        if ((enables & 0x02) != 0) right += c2;
        if ((enables & 0x04) != 0) right += c3;
        if ((enables & 0x08) != 0) right += c4;
        if ((enables & 0x10) != 0) left += c1;
        if ((enables & 0x20) != 0) left += c2;
        if ((enables & 0x40) != 0) left += c3;
        if ((enables & 0x80) != 0) left += c4;
        int volume = _registers[SoundCntL - FirstRegister];
        right *= (volume & 7) + 1;
        left *= ((volume >> 4) & 7) + 1;
    }

    /// <summary>The register bytes, power, the frame sequencer's step, the catch-up point and every channel.</summary>
    internal void SaveState(StateWriter writer)
    {
        writer.BeginChunk("PSG ", 1);
        writer.Write(_registers);
        writer.Write(_powered);
        writer.Write(_frameStep);
        writer.Write(_updated);
        _ch1.SaveState(writer);
        _ch2.SaveState(writer);
        _ch3.SaveState(writer);
        _ch4.SaveState(writer);
        writer.EndChunk();
    }

    internal void LoadState(StateReader reader)
    {
        reader.OpenChunk("PSG ", 1);
        reader.ReadInto<byte>(_registers);
        _powered = reader.ReadBool();
        _frameStep = reader.ReadInt32() & 7;
        _updated = reader.ReadInt64();
        _ch1.LoadState(reader);
        _ch2.LoadState(reader);
        _ch3.LoadState(reader);
        _ch4.LoadState(reader);
        reader.EndChunk();
    }

    /// <summary>Runs the channels up to <paramref name="cycle"/>; never goes back.</summary>
    private void CatchUp(long cycle)
    {
        long cycles = cycle - _updated;
        if (cycles <= 0) return;
        _updated = cycle;
        if (!_powered) return;
        _ch1.Advance(cycles);
        _ch2.Advance(cycles);
        _ch3.Advance(cycles);
        _ch4.Advance(cycles);
    }

    /// <summary>The frame sequencer (512 Hz): length at 256 Hz, sweep at 128 Hz, envelopes at 64 Hz.</summary>
    private void OnFrame(long late)
    {
        long due = _scheduler.Now - late;
        CatchUp(due);
        switch (_frameStep)
        {
            case 0:
            case 4:
                ClockLengths();
                break;
            case 2:
            case 6:
                ClockLengths();
                _ch1.ClockSweep();
                break;
            case 7:
                _ch1.ClockEnvelope();
                _ch2.ClockEnvelope();
                _ch4.ClockEnvelope();
                break;
        }
        _frameStep = (_frameStep + 1) & 7;
        _scheduler.Schedule(EventId.PsgFrame, due + FrameSequencerPeriod);
    }

    private void ClockLengths()
    {
        _ch1.ClockLength();
        _ch2.ClockLength();
        _ch3.ClockLength();
        _ch4.ClockLength();
    }

    private ushort ReadRegister(uint offset)
    {
        int index = (int)(offset - FirstRegister);
        return (ushort)((_registers[index] | (_registers[index + 1] << 8)) & ReadMasks[index >> 1]);
    }

    private void WriteRegister(uint offset, ushort value, ushort mask)
    {
        CatchUp(_scheduler.Now);
        if ((mask & 0x00FF) != 0) WriteByte(offset, (byte)value);
        if ((mask & 0xFF00) != 0) WriteByte(offset + 1, (byte)(value >> 8));
    }

    /// <summary>Writes the byte at <paramref name="offset"/>, the Game Boy register it stands for.</summary>
    private void WriteByte(uint offset, byte value)
    {
        if (offset == SoundCntX)
        {
            SetPower((value & PowerBit) != 0);
            return;
        }
        if (!_powered || offset > SoundCntL + 1) return;
        _registers[offset - FirstRegister] = value;
        bool clocksLength = (_frameStep & 1) == 0;
        switch (offset)
        {
            case 0x060: _ch1.Write(0, value, clocksLength); break; // NR10
            case 0x062: _ch1.Write(1, value, clocksLength); break; // NR11
            case 0x063: _ch1.Write(2, value, clocksLength); break; // NR12
            case 0x064: _ch1.Write(3, value, clocksLength); break; // NR13
            case 0x065: _ch1.Write(4, value, clocksLength); break; // NR14
            case 0x068: _ch2.Write(1, value, clocksLength); break; // NR21
            case 0x069: _ch2.Write(2, value, clocksLength); break; // NR22
            case 0x06C: _ch2.Write(3, value, clocksLength); break; // NR23
            case 0x06D: _ch2.Write(4, value, clocksLength); break; // NR24
            case 0x070: _ch3.Write(0, value, clocksLength); break; // NR30
            case 0x072: _ch3.Write(1, value, clocksLength); break; // NR31
            case 0x073: _ch3.Write(2, value, clocksLength); break; // NR32
            case 0x074: _ch3.Write(3, value, clocksLength); break; // NR33
            case 0x075: _ch3.Write(4, value, clocksLength); break; // NR34
            case 0x078: _ch4.Write(1, value, clocksLength); break; // NR41
            case 0x079: _ch4.Write(2, value, clocksLength); break; // NR42
            case 0x07C: _ch4.Write(3, value, clocksLength); break; // NR43
            case 0x07D: _ch4.Write(4, value, clocksLength); break; // NR44
        }
    }

    private void SetPower(bool on)
    {
        if (on == _powered) return;
        _powered = on;
        if (on)
        {
            _frameStep = 0;
            _scheduler.ScheduleIn(EventId.PsgFrame, FrameSequencerPeriod);
            return;
        }
        _scheduler.Cancel(EventId.PsgFrame);
        Array.Clear(_registers);
        _ch1.PowerOff();
        _ch2.PowerOff();
        _ch3.PowerOff();
        _ch4.PowerOff();
    }

    private ushort ReadWave(uint offset)
    {
        int index = _ch3.CpuBank * PsgWave.BankSize + (int)(offset - WaveRam);
        return (ushort)(_ch3.WaveRam[index] | (_ch3.WaveRam[index + 1] << 8));
    }

    private void WriteWave(uint offset, ushort value, ushort mask)
    {
        CatchUp(_scheduler.Now); // in 64-sample mode the CPU's bank is also played
        int index = _ch3.CpuBank * PsgWave.BankSize + (int)(offset - WaveRam);
        if ((mask & 0x00FF) != 0) _ch3.WaveRam[index] = (byte)value;
        if ((mask & 0xFF00) != 0) _ch3.WaveRam[index + 1] = (byte)(value >> 8);
    }
}
