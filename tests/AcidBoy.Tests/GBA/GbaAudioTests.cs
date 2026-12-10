using AcidBoy.GBA;
using AcidBoy.GBA.Audio;
using AcidBoy.GBA.Bios;

namespace AcidBoy.Tests.GBA;

public class GbaAudioTests
{
    private const Access N = Access.NonSequential;
    private const uint SoundCntH = 0x082, SoundCntX = 0x084, SoundBias = 0x088;
    private const ushort Power = 0x0080;
    // SOUNDCNT_H: A at 100% on both sides, B at 100% on both sides, B on timer 0 like A.
    private const ushort AFull = 0x0004, ABoth = 0x0300, BFull = 0x0008, BBoth = 0x3000;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly GbaBus _bus;
    private readonly Timers _timers;
    private readonly DirectSound _sound;
    private readonly Psg _psg;
    private readonly GbaAudio _audio;

    public GbaAudioTests()
    {
        _interrupts.Attach(_io);
        _bus = new GbaBus(_scheduler, _io, _interrupts, CartridgeTests.Rom(), GbaBios.BuildHleImage());
        _timers = new Timers(_scheduler, _io, _interrupts);
        var dma = new Dma(_scheduler, _io, _interrupts, _bus);
        _sound = new DirectSound(_io, _timers, dma);
        _psg = new Psg(_scheduler, _io);
        _audio = new GbaAudio(_scheduler, _io, _psg, _sound, 48000, 59.7275);
        _io.Write16(SoundBias, 0x0200);
    }

    /// <summary>Queues <paramref name="a"/> in FIFO A and <paramref name="b"/> in FIFO B and plays them (timer 0 overflows once).</summary>
    private void Play(sbyte a, sbyte b)
    {
        _io.Write16(SoundCntH, (ushort)(_sound.Control | 0x8800)); // empty both FIFOs
        _bus.Write8(0x040000A0, (byte)a, N);
        _bus.Write8(0x040000A4, (byte)b, N);
        _io.Write16(0x100, 0xFF00); // overflows every 256 cycles; replays keep the last sample
        _io.Write16(0x102, 0x0080);
        _scheduler.Advance(300);
        _io.Write16(0x102, 0);
        Assert.Equal(a, _sound.Sample(0));
        Assert.Equal(b, _sound.Sample(1));
    }

    private (int Left, int Right) Mix()
    {
        _audio.Mix(out int left, out int right);
        return (left, right);
    }

    [Fact]
    public void SoundBias_Keeps_The_Level_And_Resolution_Bits_And_The_Next_Halfword_Reads_Zero()
    {
        _io.Write16(SoundBias, 0xFFFF);
        Assert.Equal(0xC3FE, _io.Read16(SoundBias));
        _io.Write16(SoundBias, 0x0100, 0x00FF);
        Assert.Equal(0xC300, _io.Read16(SoundBias));
        _io.Write16(SoundBias + 2, 0xFFFF);
        Assert.Equal(0, _io.Read16(SoundBias + 2));
    }

    [Fact]
    public void The_Bios_Sets_The_Bias_Through_The_Mixer()
    {
        var gba = new GameBoyAdvance(GbaCartridge.Load(GbaTestRoms.Create([0xEAFFFFFE])), new AcidBoy.Core.EmulatorOptions());
        Assert.Equal(0x0200, gba.Io.Read16(SoundBias));
        Assert.True(gba.Io.IsRegistered(SoundBias));
    }

    [Fact]
    public void Power_Off_Is_Silence()
    {
        _io.Write16(SoundCntH, AFull | ABoth);
        Play(100, 0);
        Assert.Equal((0, 0), Mix());
        _io.Write16(SoundCntX, Power);
        Assert.Equal((200, 200), Mix());
    }

    [Fact]
    public void Direct_Sound_Doubles_At_Full_Volume_And_Plays_On_The_Enabled_Sides()
    {
        _io.Write16(SoundCntX, Power);
        Play(50, -20);

        _io.Write16(SoundCntH, 0x0200 | 0x1000); // A left at 50%, B right at 50%
        Assert.Equal((50, -20), Mix());
        _io.Write16(SoundCntH, 0x0200 | 0x1000 | AFull | BFull);
        Assert.Equal((100, -40), Mix());
        _io.Write16(SoundCntH, ABoth | BBoth | AFull);
        Assert.Equal((80, 80), Mix());
        _io.Write16(SoundCntH, 0);
        Assert.Equal((0, 0), Mix());
    }

    [Fact]
    public void The_Sum_Clamps_To_Ten_Bits_Around_The_Bias()
    {
        _io.Write16(SoundCntX, Power);
        _io.Write16(SoundCntH, ABoth | BBoth | AFull | BFull);
        Play(127, 127);
        Assert.Equal((508, 508), Mix()); // 0x3FC with the bias: still in range
        Play(-128, -128);
        Assert.Equal((-512, -512), Mix()); // exactly 0 with the bias

        _io.Write16(SoundBias, 0x0300);
        Assert.Equal((-512, -512), Mix());
        Play(127, 127);
        Assert.Equal((0xFF, 0xFF), Mix()); // 0x3FF - 0x300

        _io.Write16(SoundBias, 0x0100);
        Assert.Equal((508, 508), Mix());
        Play(-128, -128);
        Assert.Equal((-0x100, -0x100), Mix()); // 0 - 0x100
    }

    [Fact]
    public void A_Silent_Psg_Adds_Nothing_At_Any_Volume()
    {
        _io.Write16(SoundCntX, Power);
        for (ushort volume = 0; volume < 4; volume++)
        {
            _io.Write16(SoundCntH, volume);
            Assert.Equal((0, 0), Mix());
        }
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(1, 120)]
    [InlineData(2, 240)]
    [InlineData(3, 240)] // prohibited: 100%
    public void The_Psg_Volume_Scales_Its_Full_Swing(int volume, int expected)
    {
        Assert.Equal(expected, GbaAudio.ScalePsg(480, volume));
        Assert.Equal(-expected, GbaAudio.ScalePsg(-480, volume));
    }

    [Fact]
    public void Output_Runs_At_The_Host_Rate()
    {
        _scheduler.Advance(GameBoyAdvance.ClockRate); // one emulated second
        Assert.InRange(_audio.AvailableFrames, 48000 * 0.99, 48000 * 1.01);

        var scheduler = new Scheduler();
        var io = new IoRegisters();
        var other = new GbaAudio(scheduler, io, new Psg(scheduler, io), _sound, 22050, 59.7275);
        scheduler.Advance(GameBoyAdvance.ClockRate / 2);
        Assert.InRange(other.AvailableFrames, 11025 * 0.99, 11025 * 1.01);
    }

    [Fact]
    public void A_Constant_Level_Decays_To_Zero_And_Nothing_Is_NaN()
    {
        _io.Write16(SoundCntX, Power);
        _io.Write16(SoundCntH, ABoth | AFull);
        Play(127, 0);
        _audio.DiscardSamples();

        _scheduler.Advance(GameBoyAdvance.ClockRate); // one second of a constant 254
        var samples = new float[48000 * 2];
        int count = _audio.ReadSamples(samples);
        Assert.True(count > 90000);
        Assert.All(samples.AsSpan(0, count).ToArray(), s => Assert.False(float.IsNaN(s) || float.IsInfinity(s)));
        Assert.True(samples.AsSpan(0, 20).ToArray().Max() > 0.45f, "the step comes through first"); // 254 / 512
        Assert.InRange(samples[count - 1], -0.01f, 0.01f); // and the DC is gone a second later
        Assert.InRange(samples.Max(), 0f, 1f);
    }

    [Fact]
    public void A_Jump_From_One_Clamp_Limit_To_The_Other_Stays_In_The_Float_Range()
    {
        _io.Write16(SoundCntX, Power);
        _io.Write16(SoundCntH, ABoth | BBoth | AFull | BFull);
        Play(-128, -128); // -512: the low limit
        _scheduler.Advance(GameBoyAdvance.ClockRate); // the filter settles on it
        _audio.DiscardSamples();
        Play(127, 127); // 508: the high limit, about 2 after the filter
        _scheduler.Advance(GameBoyAdvance.ClockRate / 10);

        var samples = new float[48000];
        int count = _audio.ReadSamples(samples);
        Assert.All(samples.AsSpan(0, count).ToArray(), s => Assert.InRange(s, -1f, 1f));
        Assert.Equal(1f, samples.AsSpan(0, count).ToArray().Max());
    }

    [Fact]
    public void ReadSamples_Returns_Whole_Frames_And_DiscardSamples_Empties_The_Buffer()
    {
        _scheduler.Advance(GameBoyAdvance.CyclesPerFrame);
        int frames = _audio.AvailableFrames;
        Assert.InRange(frames, 802, 805);

        var three = new float[3];
        Assert.Equal(2, _audio.ReadSamples(three));
        Assert.Equal(frames - 1, _audio.AvailableFrames);

        _audio.DiscardSamples();
        Assert.Equal(0, _audio.AvailableFrames);
        Assert.Equal(0, _audio.ReadSamples(new float[16]));
    }

    [Fact]
    public void A_Full_Buffer_Keeps_One_Second_And_Reads_Back_In_Order()
    {
        _scheduler.Advance(GameBoyAdvance.ClockRate * 2);
        Assert.Equal(48000, _audio.AvailableFrames);

        // Wrap the ring: read half, refill, read everything back.
        var half = new float[48000];
        Assert.Equal(48000, _audio.ReadSamples(half));
        _io.Write16(SoundCntX, Power);
        _io.Write16(SoundCntH, ABoth | AFull);
        Play(64, 0);
        _scheduler.Advance(GameBoyAdvance.ClockRate / 4);
        var all = new float[96000];
        int count = _audio.ReadSamples(all);
        Assert.InRange(count, 48000 + 24000, 48000 + 24000 + 8);
        Assert.All(all.AsSpan(0, 48000).ToArray(), s => Assert.Equal(0f, s)); // the old silence first
        Assert.True(all.AsSpan(48000, 20).ToArray().Max() > 0.1f); // then the step
    }
}
