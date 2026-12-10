using AcidBoy.GBA;
using AcidBoy.GBA.Audio;
using AcidBoy.GBA.Bios;

namespace AcidBoy.Tests.GBA;

public class SoundFifoTests
{
    private const Access N = Access.NonSequential;
    private const ushort Enable = 0x8000, Repeat = 0x0200, Special = 0x3000, Word = 0x0400;
    private const uint Samples = 0x02000000;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly GbaBus _bus;
    private readonly Timers _timers;
    private readonly Dma _dma;
    private readonly DirectSound _sound;

    public SoundFifoTests()
    {
        _interrupts.Attach(_io);
        _bus = new GbaBus(_scheduler, _io, _interrupts, CartridgeTests.Rom(), GbaBios.BuildHleImage());
        _timers = new Timers(_scheduler, _io, _interrupts);
        _dma = new Dma(_scheduler, _io, _interrupts, _bus);
        _sound = new DirectSound(_io, _timers, _dma);
        for (int i = 0; i < 64; i++) _bus.Ewram[i] = (byte)(i + 1);
    }

    /// <summary>
    /// Starts <paramref name="timer"/> overflowing every 256 cycles (longer than a sound DMA takes) and lets
    /// <paramref name="overflows"/> happen.
    /// </summary>
    private void Overflow(int timer, int overflows)
    {
        uint offset = 0x100 + 4 * (uint)timer;
        _io.Write16(offset, 0xFF00);
        _io.Write16(offset + 2, 0x0080);
        _scheduler.Advance(256 * overflows);
        _io.Write16(offset + 2, 0);
    }

    private void SoundDma(int channel, uint dest, ushort control, ushort count = 1)
    {
        uint offset = 0xB0 + 12 * (uint)channel;
        _io.Write16(offset, unchecked((ushort)Samples));
        _io.Write16(offset + 2, (ushort)(Samples >> 16));
        _io.Write16(offset + 4, (ushort)dest);
        _io.Write16(offset + 6, (ushort)(dest >> 16));
        _io.Write16(offset + 8, count);
        _io.Write16(offset + 10, control);
    }

    [Fact]
    public void Fifo_Writes_Queue_Bytes_Low_First_Up_To_32()
    {
        _bus.Write32(0x040000A0, 0x04030201, N);
        _bus.Write16(0x040000A2, 0x0605, N);
        _bus.Write8(0x040000A5, 0x07, N);
        Assert.Equal(6, _sound.Count(0));
        Assert.Equal(1, _sound.Count(1));
        Assert.Equal(0, _bus.Read16(0x040000A0, N)); // write-only

        for (int i = 0; i < 20; i++) _bus.Write32(0x040000A4, 0, N);
        Assert.Equal(DirectSound.FifoSize, _sound.Count(1));

        _io.Write16(0x082, 0x0004); // timer 0 for both
        Overflow(0, 1);
        Assert.Equal(1, _sound.Sample(0));
        Assert.Equal(7, _sound.Sample(1));
    }

    [Fact]
    public void SoundCnt_H_Keeps_Its_Bits_But_The_Fifo_Resets_Read_Zero_And_Empty_The_Fifos()
    {
        _bus.Write32(0x040000A0, 0x04030201, N);
        _bus.Write32(0x040000A4, 0x04030201, N);

        _io.Write16(0x082, 0x770F | 0x0800);
        Assert.Equal(0x770F, _io.Read16(0x082));
        Assert.Equal(0, _sound.Count(0));
        Assert.Equal(4, _sound.Count(1));

        _bus.Write8(0x04000083, 0x80, N); // the whole high byte: bits 8-14 cleared, FIFO B reset
        Assert.Equal(0, _sound.Count(1));
        Assert.Equal(0x000F, _io.Read16(0x082));
    }

    [Fact]
    public void Each_Fifo_Plays_On_The_Timer_Soundcnt_H_Selects()
    {
        _bus.Write16(0x040000A0, 0x0201, N);
        _bus.Write16(0x040000A4, 0x0403, N);
        _io.Write16(0x082, 0x4000); // A on timer 0, B on timer 1

        Overflow(0, 1);
        Assert.Equal((1, 1, 2), (_sound.Count(0), (int)_sound.Sample(0), _sound.Count(1)));

        Overflow(1, 1);
        Assert.Equal((3, 1), ((int)_sound.Sample(1), _sound.Count(1)));

        Overflow(2, 3); // timers 2 and 3 never feed the FIFOs
        Assert.Equal((1, 1), (_sound.Count(0), _sound.Count(1)));
    }

    [Fact]
    public void A_Low_Fifo_Gets_Four_Words_From_Its_Sound_Dma_Whatever_Its_Count_And_Width()
    {
        // Halfword width, count 1 and an incrementing destination: FIFO mode ignores all three.
        SoundDma(1, DirectSound.FifoAAddress, Enable | Repeat | Special);

        Overflow(0, 1);
        Assert.Equal(16, _sound.Count(0));
        Assert.Equal(Enable | Repeat | Special, _dma.Control(1)); // repeating: still enabled

        Overflow(0, 1); // plays byte 1, then 15 left: another 16 bytes
        Assert.Equal(1, _sound.Sample(0));
        Assert.Equal(31, _sound.Count(0));

        for (int i = 2; i <= 17; i++)
        {
            Overflow(0, 1);
            Assert.Equal(i, _sound.Sample(0)); // the source kept going: bytes 17 on came from the second request
        }
    }

    [Fact]
    public void A_Sound_Dma_Without_Repeat_Runs_Once()
    {
        SoundDma(2, DirectSound.FifoBAddress, Enable | Special | Word);
        _io.Write16(0x082, 0x4000);

        Overflow(1, 1);
        Assert.Equal(16, _sound.Count(1));
        Assert.Equal(0, _dma.Control(2) & Enable);
    }

    [Fact]
    public void Only_The_Channel_Aimed_At_The_Fifo_Answers_And_Dma0_Never_Does()
    {
        SoundDma(0, DirectSound.FifoAAddress, Enable | Repeat | Special);
        SoundDma(1, DirectSound.FifoBAddress, Enable | Repeat | Special);
        _io.Write16(0x082, 0x4000); // A on timer 0, B on timer 1

        Overflow(0, 1);

        Assert.Equal(0, _sound.Count(0)); // DMA0 has no special timing
        Assert.Equal(0, _sound.Count(1)); // DMA1 feeds B, which timer 0 doesn't drain
        Assert.Equal(Enable | Repeat | Special, _dma.Control(1));
    }

    [Fact]
    public void RegisterRamReset_Of_The_Sound_Registers_Leaves_The_Fifos_Empty()
    {
        var hle = new HleBios(_bus, _interrupts, _io);
        var cpu = new Arm7Tdmi(_bus);
        _bus.Write32(0x040000A0, 0x04030201, N);
        _io.Write16(0x082, 0x0F0F);

        cpu.R[0] = 0x40;
        hle.HandleSwi(cpu, 0x01);

        Assert.Equal(0, _sound.Count(0));
        Assert.Equal(0, _sound.Count(1));
        Assert.Equal(0, _io.Read16(0x082));
        Assert.Equal(0x0200, _io.Read16(0x088));
    }
}
