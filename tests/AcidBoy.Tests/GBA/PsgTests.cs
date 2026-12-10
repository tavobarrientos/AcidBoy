using AcidBoy.GBA;
using AcidBoy.GBA.Audio;

namespace AcidBoy.Tests.GBA;

public class PsgTests
{
    private const int Frame = Psg.FrameSequencerPeriod;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly Psg _psg;

    public PsgTests()
    {
        _psg = new Psg(_scheduler, _io);
    }

    /// <summary>Powers the PSG on at cycle 0 (so the frame sequencer steps at 32768 x n) with SOUNDCNT_L.</summary>
    private void PowerOn(ushort soundCntL)
    {
        _io.Write16(Psg.SoundCntX, 0x0080);
        _io.Write16(Psg.SoundCntL, soundCntL);
    }

    private int Right()
    {
        _psg.Sample(out _, out int right);
        return right;
    }

    private void RunUntil(long cycle) => _scheduler.Advance((int)(cycle - _scheduler.Now));

    /// <summary>The right side's level every <paramref name="step"/> cycles, <paramref name="count"/> times.</summary>
    private int[] Record(int step, int count)
    {
        var levels = new int[count];
        for (int i = 0; i < count; i++)
        {
            _scheduler.Advance(step);
            levels[i] = Right();
        }
        return levels;
    }

    private static int RisingEdges(int[] levels)
    {
        int edges = 0;
        for (int i = 1; i < levels.Length; i++)
            if (levels[i] > levels[i - 1]) edges++;
        return edges;
    }

    /// <summary>The average cycles between rising edges in <paramref name="levels"/>, sampled every <paramref name="step"/>.</summary>
    private static double EdgePeriod(int[] levels, int step)
    {
        int first = -1, last = -1, edges = 0;
        for (int i = 1; i < levels.Length; i++)
        {
            if (levels[i] <= levels[i - 1]) continue;
            if (first < 0) first = i;
            last = i;
            edges++;
        }
        return (double)(last - first) * step / (edges - 1);
    }

    /// <summary>Channel 2 at full volume, no envelope step: SOUND2CNT_L then SOUND2CNT_H with the trigger.</summary>
    private void PlaySquare2(int duty, int frequency)
    {
        _io.Write16(0x068, (ushort)(0xF000 | (duty << 6)));
        _io.Write16(0x06C, (ushort)(0x8000 | frequency));
    }

    /// <summary>Writes 32 bytes to the bank the CPU sees (the one not played).</summary>
    private void WriteWaveBank(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < 16; i += 2)
            _io.Write16(Psg.WaveRam + (uint)i, (ushort)(bytes[i] | (bytes[i + 1] << 8)));
    }

    // NR30: bit 5 two banks, bit 6 bank played, bit 7 DAC.
    private const ushort WaveDac = 0x80, PlayBank1 = 0x40, TwoBanks = 0x20;

    /// <summary>Fills bank 0 and bank 1, leaving bank 0 selected for playing with the DAC on.</summary>
    private void FillBanks(ReadOnlySpan<byte> bank0, ReadOnlySpan<byte> bank1)
    {
        _io.Write16(0x070, PlayBank1);
        WriteWaveBank(bank0);
        _io.Write16(0x070, 0);
        WriteWaveBank(bank1);
    }

    /// <summary>Wave channel: 128 cycles per sample (frequency 2032), triggered now.</summary>
    private void PlayWave(ushort nr30, ushort sound3CntH)
    {
        _io.Write16(0x070, nr30);
        _io.Write16(0x072, sound3CntH);
        _io.Write16(0x074, 0x8000 | 2032);
    }

    [Fact]
    public void Square_frequency_is_131072_over_2048_minus_f_hertz()
    {
        PowerOn(0x0200); // channel 2 on the right, volume 1
        PlaySquare2(duty: 2, frequency: 1792); // 512 Hz: a wave every 32768 cycles

        int[] levels = Record(64, 32768 * 16 / 64);

        Assert.InRange(RisingEdges(levels), 15, 16);
        Assert.Equal(32768, EdgePeriod(levels, 64), 1.0);
        Assert.Equal(15, levels.Max());
        Assert.Equal(-15, levels.Min());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 6)]
    public void Square_duty_sets_the_high_part_of_the_wave(int duty, int eighths)
    {
        PowerOn(0x0200);
        PlaySquare2(duty, frequency: 1792);

        // 8 whole waves, sampled in the middle of each duty step (4096 cycles).
        _scheduler.Advance(2048);
        int[] levels = Record(4096, 64);

        Assert.Equal(8 * eighths, levels.Count(l => l == 15));
        Assert.Equal(64 - 8 * eighths, levels.Count(l => l == -15));
    }

    [Fact]
    public void Envelope_steps_the_volume_at_64_hertz()
    {
        PowerOn(0x0100); // channel 1 on the right
        _io.Write16(0x062, 0xF1C0); // 75% duty; volume 15, decreasing every 1/64 s
        _io.Write16(0x064, 0x8000 | 1792);

        // The envelope steps on frame step 7, at 8 x 32768 cycles, then every 8 steps.
        Assert.Equal(15, Record(256, 8 * Frame / 256 - 1).Max());
        RunUntil(8 * Frame + 1);
        Assert.Equal(13, Record(256, 8 * Frame / 256 - 4).Max()); // volume 14
        RunUntil(16 * Frame + 1);
        Assert.Equal(11, Record(256, 8 * Frame / 256 - 4).Max()); // volume 13
    }

    [Fact]
    public void Envelope_can_increase_and_stops_at_15()
    {
        PowerOn(0x0100);
        _io.Write16(0x062, 0xE9C0); // volume 14, increasing every 1/64 s
        _io.Write16(0x064, 0x8000 | 1792);

        RunUntil(8 * Frame + 1);
        Assert.Equal(15, Record(256, 100).Max());
        RunUntil(16 * Frame + 1);
        Assert.Equal(15, Record(256, 100).Max());
    }

    [Fact]
    public void Sweep_lowers_the_frequency_at_128_hertz()
    {
        PowerOn(0x0100);
        _io.Write16(0x060, 0x001B); // period 1, decrease, shift 3
        _io.Write16(0x062, 0xF080); // 50% duty, volume 15
        _io.Write16(0x064, 0x8000 | 2000);

        // 2000 until frame step 2 (3 x 32768), then 1750, then 1532 after step 6 (7 x 32768).
        Assert.Equal((2048 - 2000) * 128, EdgePeriod(Record(16, 3 * Frame / 16 - 1), 16), 16.0);
        RunUntil(3 * Frame + 16);
        Assert.Equal((2048 - 1750) * 128, EdgePeriod(Record(16, 4 * Frame / 16 - 2), 16), 16.0);
        RunUntil(7 * Frame + 16);
        Assert.Equal((2048 - 1532) * 128, EdgePeriod(Record(16, 4 * Frame / 16 - 2), 16), 16.0);
    }

    [Fact]
    public void Sweep_overflow_stops_channel_1()
    {
        PowerOn(0x0100);
        _io.Write16(0x060, 0x0011); // period 1, increase, shift 1: 1024 -> 1536, whose next step overflows
        _io.Write16(0x062, 0xF080);
        _io.Write16(0x064, 0x8000 | 1024);

        RunUntil(3 * Frame - 1);
        Assert.Equal(1, _psg.Status & 1);
        RunUntil(3 * Frame);
        Assert.Equal(0, _psg.Status & 1);
        Assert.Equal(-15, Right()); // the DAC stays on: level 0
    }

    [Fact]
    public void Length_counter_stops_the_channel()
    {
        PowerOn(0x0200);
        _io.Write16(0x068, 0xF03E); // length 64 - 62 = 2
        _io.Write16(0x06C, 0xC000 | 1792); // trigger, length enabled

        // Length clocks on frame steps 0, 2, 4 and 6: at 1 and 3 x 32768 cycles.
        RunUntil(3 * Frame - 1);
        Assert.Equal(2, _psg.Status & 2);
        RunUntil(3 * Frame);
        Assert.Equal(0, _psg.Status & 2);
    }

    [Fact]
    public void Length_counter_is_ignored_while_disabled()
    {
        PowerOn(0x0200);
        _io.Write16(0x068, 0xF03F); // length 1
        _io.Write16(0x06C, 0x8000 | 1792); // no length flag

        RunUntil(20 * Frame);
        Assert.Equal(2, _psg.Status & 2);
    }

    [Fact]
    public void Wave_length_counts_256()
    {
        PowerOn(0x0400);
        _io.Write16(0x070, WaveDac);
        _io.Write16(0x072, 0x20FE); // length 256 - 254 = 2
        _io.Write16(0x074, 0xC000 | 2032);

        RunUntil(3 * Frame - 1);
        Assert.Equal(4, _psg.Status & 4);
        RunUntil(3 * Frame);
        Assert.Equal(0, _psg.Status & 4);
    }

    /// <summary>Whether the noise channel's output is high, once per LFSR step (sampled mid-step).</summary>
    private bool[] NoiseBits(int stepCycles, int count)
    {
        _scheduler.Advance(stepCycles / 2);
        var bits = new bool[count];
        for (int i = 0; i < count; i++)
        {
            bits[i] = Right() > 0;
            _scheduler.Advance(stepCycles);
        }
        return bits;
    }

    private static bool HasPeriod(bool[] bits, int period)
    {
        for (int i = 0; i + period < bits.Length; i++)
            if (bits[i] != bits[i + period]) return false;
        return true;
    }

    [Theory]
    [InlineData(0x00, 32)] // divisor 8: 8 Game Boy cycles per step
    [InlineData(0x12, 256)] // divisor 32, shift 1: 64 Game Boy cycles
    public void Noise_7_bit_mode_repeats_every_127_steps(int nr43, int cycles)
    {
        PowerOn(0x0800);
        _io.Write16(0x078, 0xF000);
        _io.Write16(0x07C, (ushort)(0x8000 | 0x08 | nr43));

        bool[] bits = NoiseBits(cycles, 3 * 127);

        Assert.True(HasPeriod(bits, 127));
        Assert.Contains(true, bits);
        Assert.Contains(false, bits);
        Assert.Equal(63, bits.Take(127).Count(b => b)); // an m-sequence: 64 ones of the LFSR's bit 0, 63 zeros
    }

    [Fact]
    public void Noise_15_bit_mode_repeats_every_32767_steps()
    {
        PowerOn(0x0800);
        _io.Write16(0x078, 0xF000);
        _io.Write16(0x07C, 0x8000);

        bool[] bits = NoiseBits(32, 2 * 32767 + 10);

        Assert.True(HasPeriod(bits, 32767));
        Assert.False(HasPeriod(bits, 127));
        Assert.False(HasPeriod(bits, 32767 / 7));
        Assert.False(HasPeriod(bits, 32767 / 31));
        Assert.False(HasPeriod(bits, 32767 / 151));
        Assert.Equal(16383, bits.Take(32767).Count(b => b));
    }

    [Theory]
    [InlineData(0x00)] // 15-bit
    [InlineData(0x08)] // 7-bit
    public void Noise_caught_up_many_steps_at_once_matches_one_step_at_a_time(int mode)
    {
        const int Jump = 29; // two batches of 14 steps and one more
        PowerOn(0x0800);
        _io.Write16(0x078, 0xF000);
        _io.Write16(0x07C, (ushort)(0x8000 | mode));
        bool[] bits = NoiseBits(32, 100 * Jump);

        var scheduler = new Scheduler();
        var io = new IoRegisters();
        var psg = new Psg(scheduler, io);
        io.Write16(Psg.SoundCntX, 0x0080);
        io.Write16(Psg.SoundCntL, 0x0800);
        io.Write16(0x078, 0xF000);
        io.Write16(0x07C, (ushort)(0x8000 | mode));
        scheduler.Advance(16);
        for (int i = 0; i < 100; i++)
        {
            psg.Sample(out _, out int right);
            Assert.Equal(bits[i * Jump], right > 0);
            scheduler.Advance(32 * Jump);
        }
    }

    private static byte[] Ramp(int start, int step)
    {
        var bytes = new byte[16];
        for (int i = 0; i < 16; i++)
        {
            int hi = (start + step * 2 * i) & 15, lo = (start + step * (2 * i + 1)) & 15;
            bytes[i] = (byte)(hi << 4 | lo);
        }
        return bytes;
    }

    /// <summary>The sample at <paramref name="position"/> of the 32 nibbles in <paramref name="bank"/>, high nibble first.</summary>
    private static int Nibble(byte[] bank, int position) =>
        (position & 1) == 0 ? bank[position >> 1] >> 4 : bank[position >> 1] & 15;

    [Fact]
    public void Wave_plays_32_samples_of_the_selected_bank()
    {
        byte[] bank0 = Ramp(0, 1), bank1 = Ramp(15, -1);
        PowerOn(0x0400);
        FillBanks(bank0, bank1);
        PlayWave(WaveDac, 0x2000); // bank 0, 100%

        // The sample buffer reads position 1 after the first sample period (128 cycles).
        _scheduler.Advance(64);
        int[] levels = Record(128, 64);

        for (int k = 0; k < 64; k++)
            Assert.Equal(2 * Nibble(bank0, (k + 1) & 31) - 15, levels[k]);
    }

    [Fact]
    public void Wave_bank_select_plays_bank_1()
    {
        byte[] bank0 = Ramp(0, 1), bank1 = Ramp(3, 5);
        PowerOn(0x0400);
        FillBanks(bank0, bank1);
        PlayWave(WaveDac | PlayBank1, 0x2000);

        _scheduler.Advance(64);
        int[] levels = Record(128, 32);

        for (int k = 0; k < 32; k++)
            Assert.Equal(2 * Nibble(bank1, (k + 1) & 31) - 15, levels[k]);
    }

    [Fact]
    public void Wave_64_sample_mode_plays_the_selected_bank_then_the_other()
    {
        byte[] bank0 = Ramp(0, 1), bank1 = Ramp(7, 3);
        PowerOn(0x0400);
        FillBanks(bank0, bank1);
        PlayWave(WaveDac | TwoBanks | PlayBank1, 0x2000);

        _scheduler.Advance(64);
        int[] levels = Record(128, 128);

        for (int k = 0; k < 128; k++)
        {
            int position = (k + 1) & 63;
            byte[] bank = position < 32 ? bank1 : bank0;
            Assert.Equal(2 * Nibble(bank, position & 31) - 15, levels[k]);
        }
    }

    [Fact]
    public void The_cpu_reads_and_writes_the_bank_not_played()
    {
        PowerOn(0);
        _io.Write16(0x070, 0); // playing bank 0: the CPU sees bank 1
        _io.Write16(Psg.WaveRam, 0x1234);
        _io.Write16(0x070, PlayBank1); // the CPU sees bank 0
        Assert.Equal(0, _io.Read16(Psg.WaveRam));
        _io.Write16(Psg.WaveRam + 0xE, 0xABCD);
        _io.Write16(0x070, 0);
        Assert.Equal(0x1234, _io.Read16(Psg.WaveRam));
        Assert.Equal(0, _io.Read16(Psg.WaveRam + 0xE));
        _io.Write16(0x070, PlayBank1);
        Assert.Equal(0xABCD, _io.Read16(Psg.WaveRam + 0xE));
    }

    [Fact]
    public void Wave_ram_byte_writes_keep_the_other_byte()
    {
        _io.Write16(Psg.WaveRam + 2, 0x1234);
        _io.Write16(Psg.WaveRam + 2, 0xAB00, 0xFF00);
        Assert.Equal(0xAB34, _io.Read16(Psg.WaveRam + 2));
    }

    [Theory]
    [InlineData(0x0000, -15)] // mute: level 0
    [InlineData(0x2000, 15)] // 100%
    [InlineData(0x4000, -1)] // 50%: 7
    [InlineData(0x6000, -9)] // 25%: 3
    [InlineData(0x8000, 7)] // forced 75%: 11
    [InlineData(0xE000, 7)] // forced 75% beats the volume code
    public void Wave_volume_codes(int sound3CntH, int level)
    {
        PowerOn(0x0400);
        var full = new byte[16];
        Array.Fill(full, (byte)0xFF);
        FillBanks(full, full);
        PlayWave(WaveDac, (ushort)sound3CntH);

        _scheduler.Advance(64 + 128);
        Assert.Equal(level, Right());
    }

    [Fact]
    public void Soundcnt_l_enables_each_side_and_scales_it_by_its_volume()
    {
        var full = new byte[16];
        Array.Fill(full, (byte)0xFF);
        PowerOn(0x4073); // channel 3 on the left only; right volume 3, left volume 7
        FillBanks(full, full);
        PlayWave(WaveDac, 0x2000);
        _scheduler.Advance(64 + 128);

        _psg.Sample(out int left, out int right);
        Assert.Equal(15 * 8, left);
        Assert.Equal(0, right);

        _io.Write16(Psg.SoundCntL, 0x4473); // and on the right
        _psg.Sample(out left, out right);
        Assert.Equal(15 * 8, left);
        Assert.Equal(15 * 4, right);
    }

    [Fact]
    public void Channels_add_up_and_a_dac_that_is_off_contributes_nothing()
    {
        PowerOn(0xFF00); // every channel on both sides, volume 1
        _io.Write16(0x062, 0x0800); // channel 1: DAC on (volume 0, increase), not triggered: -15
        Assert.Equal(-15, Right());
        _io.Write16(0x078, 0x0800); // channel 4 too
        Assert.Equal(-30, Right());
        _io.Write16(0x078, 0x0000); // DAC off again
        Assert.Equal(-15, Right());
    }

    [Fact]
    public void Power_off_silences_clears_and_ignores_the_registers()
    {
        PowerOn(0xFF77);
        PlaySquare2(duty: 2, frequency: 1792);
        Assert.Equal(0x0082, _io.Read16(Psg.SoundCntX));

        _io.Write16(Psg.SoundCntX, 0);

        Assert.False(_psg.Powered);
        Assert.Equal(0, _io.Read16(Psg.SoundCntX));
        Assert.Equal(0, _io.Read16(0x068));
        Assert.Equal(0, _io.Read16(Psg.SoundCntL));
        Assert.False(_scheduler.IsScheduled(EventId.PsgFrame));
        _psg.Sample(out int left, out int right);
        Assert.Equal((0, 0), (left, right));

        _io.Write16(0x068, 0xF0C0);
        _io.Write16(Psg.SoundCntL, 0xFF77);
        Assert.Equal(0, _io.Read16(0x068));
        Assert.Equal(0, _io.Read16(Psg.SoundCntL));
        _io.Write16(Psg.WaveRam, 0x5678); // the wave RAM stays writable
        Assert.Equal(0x5678, _io.Read16(Psg.WaveRam));
    }

    [Fact]
    public void Power_on_restarts_the_frame_sequencer()
    {
        _scheduler.Advance(1000);
        Assert.False(_scheduler.IsScheduled(EventId.PsgFrame));
        _io.Write16(Psg.SoundCntX, 0x0080);
        Assert.True(_psg.Powered);
        Assert.Equal(0x0080, _io.Read16(Psg.SoundCntX));
        Assert.True(_scheduler.IsScheduled(EventId.PsgFrame));

        // Length clocks one sequencer period after power-on.
        _io.Write16(0x068, 0xF03F);
        _io.Write16(0x06C, 0xC000 | 1792);
        RunUntil(1000 + Frame - 1);
        Assert.Equal(2, _psg.Status & 2);
        RunUntil(1000 + Frame);
        Assert.Equal(0, _psg.Status & 2);
    }

    [Fact]
    public void Registers_read_back_only_their_readable_bits()
    {
        PowerOn(0);
        (uint Offset, ushort Mask)[] masks =
        [
            (0x060, 0x007F), (0x062, 0xFFC0), (0x064, 0x4000), (0x066, 0),
            (0x068, 0xFFC0), (0x06A, 0), (0x06C, 0x4000), (0x06E, 0),
            (0x070, 0x00E0), (0x072, 0xE000), (0x074, 0x4000), (0x076, 0),
            (0x078, 0xFF00), (0x07A, 0), (0x07C, 0x40FF), (0x07E, 0),
            (0x080, 0xFF77), (0x086, 0),
        ];
        foreach (var (offset, _) in masks)
            _io.Write16(offset, 0xFFFF);
        foreach (var (offset, mask) in masks)
            Assert.Equal(mask, _io.Read16(offset));
    }

    [Fact]
    public void Soundcnt_x_reads_power_and_the_channels_that_play()
    {
        PowerOn(0);
        _io.Write16(Psg.SoundCntX, 0xFFFF); // bits 0-3 are read-only
        Assert.Equal(0x0080, _io.Read16(Psg.SoundCntX));
        _io.Write16(0x062, 0xF000);
        _io.Write16(0x064, 0x8000);
        _io.Write16(0x078, 0xF000);
        _io.Write16(0x07C, 0x8000);
        Assert.Equal(0x0089, _io.Read16(Psg.SoundCntX));
    }

    [Fact]
    public void A_byte_write_to_the_high_byte_of_soundcnt_x_leaves_the_power()
    {
        PowerOn(0);
        _io.Write16(Psg.SoundCntX, 0x0000, 0xFF00);
        Assert.True(_psg.Powered);
    }

    [Fact]
    public void Only_a_write_to_the_trigger_byte_starts_a_channel()
    {
        PowerOn(0);
        _io.Write16(0x062, 0xF000);
        _io.Write16(0x064, 0x8000 | 0x00FF, 0x00FF); // NR13 alone: frequency low byte
        Assert.Equal(0, _psg.Status & 1);
        _io.Write16(0x064, 0x8700, 0xFF00); // NR14: trigger
        Assert.Equal(1, _psg.Status & 1);
    }

    [Fact]
    public void Turning_the_dac_off_stops_the_channel()
    {
        PowerOn(0);
        _io.Write16(0x068, 0xF000);
        _io.Write16(0x06C, 0x8000);
        Assert.Equal(2, _psg.Status & 2);
        _io.Write16(0x068, 0x0700, 0xFF00); // volume 0, decreasing: DAC off
        Assert.Equal(0, _psg.Status & 2);
    }

    [Fact]
    public void Register_ram_reset_writes_leave_a_quiet_powered_off_psg()
    {
        PowerOn(0xFF77);
        PlaySquare2(duty: 2, frequency: 1792);
        _io.Write16(0x078, 0xF000);
        _io.Write16(0x07C, 0x8000);
        _scheduler.Advance(5000);

        // SWI 01h's sound bit: zeros to 0x060-0x09E in ascending order, through the IO table.
        for (uint offset = 0x060; offset <= 0x09E; offset += 2)
            _io.Write16(offset, 0);

        Assert.False(_psg.Powered);
        Assert.Equal(0, _io.Read16(Psg.SoundCntX));
        Assert.False(_scheduler.IsScheduled(EventId.PsgFrame));
        _psg.Sample(out int left, out int right);
        Assert.Equal((0, 0), (left, right));
    }
}
