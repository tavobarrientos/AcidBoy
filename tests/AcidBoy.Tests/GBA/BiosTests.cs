using System.Buffers.Binary;
using AcidBoy.GBA;
using AcidBoy.GBA.Bios;

namespace AcidBoy.Tests.GBA;

public class BiosTests
{
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly GbaBus _bus;
    private readonly HleBios _hle;
    private readonly Arm7Tdmi _cpu;

    public BiosTests()
    {
        _interrupts.Attach(_io);
        _bus = new GbaBus(new Scheduler(), _io, _interrupts, CartridgeTests.Rom(), GbaBios.BuildHleImage());
        _hle = new HleBios(_bus, _interrupts, _io);
        _cpu = new Arm7Tdmi(_bus);
    }

    private uint[] Swi(int function, params uint[] registers)
    {
        registers.CopyTo(_cpu.R, 0);
        Assert.True(_hle.HandleSwi(_cpu, function));
        return _cpu.R;
    }

    [Theory]
    [InlineData(7, 2, 3, 1)]
    [InlineData(-7, 2, -3, -1)]
    [InlineData(7, -2, -3, 1)]
    [InlineData(-7, -2, 3, -1)]
    [InlineData(int.MinValue, -1, int.MinValue, 0)]
    public void Div_Truncates_And_Keeps_The_Numerators_Sign_In_The_Remainder(int n, int d, int q, int rem)
    {
        var r = Swi(0x06, (uint)n, (uint)d);
        Assert.Equal(q, (int)r[0]);
        Assert.Equal(rem, (int)r[1]);
        Assert.Equal((uint)Math.Abs((long)q), r[3]);

        var arm = Swi(0x07, (uint)d, (uint)n);
        Assert.Equal(q, (int)arm[0]);
    }

    [Fact]
    public void Div_By_Zero_Does_Not_Throw()
    {
        var r = Swi(0x06, unchecked((uint)-5), 0);
        Assert.Equal(-1, (int)r[0]);
        Assert.Equal(-5, (int)r[1]);
        Assert.Equal(1u, r[3]);
    }

    [Theory]
    [InlineData(0u, 0)]
    [InlineData(1u, 1)]
    [InlineData(15u, 3)]
    [InlineData(16u, 4)]
    [InlineData(1_000_000u, 1000)]
    [InlineData(0xFFFFFFFFu, 0xFFFF)]
    public void Sqrt_Is_The_Integer_Root(uint value, int root)
    {
        Assert.Equal((uint)root, Swi(0x08, value)[0]);
    }

    [Theory]
    [InlineData(0x4000, 0, 0x0000)]
    [InlineData(0, 0x4000, 0x4000)]
    [InlineData(-0x4000, 0, 0x8000)]
    [InlineData(0, -0x4000, 0xC000)]
    public void ArcTan2_Gives_The_Axes_Exactly(int x, int y, int angle)
    {
        Assert.Equal((uint)angle, Swi(0x0A, (uint)x, (uint)y)[0]);
    }

    [Theory]
    [InlineData(0x4000, 0x4000)]
    [InlineData(-0x2000, 0x3000)]
    [InlineData(-0x3000, -0x1000)]
    [InlineData(0x1000, -0x3800)]
    [InlineData(0x3FFF, 0x0123)]
    public void ArcTan2_Matches_The_Angle_In_Every_Octant(int x, int y)
    {
        double expected = Math.Atan2(y, x) / (2 * Math.PI) * 0x10000;
        if (expected < 0) expected += 0x10000;

        double actual = Swi(0x0A, (uint)x, (uint)y)[0];

        Assert.InRange(actual, expected - 4, expected + 4);
        Assert.Equal(0x170u, _cpu.R[3]);
    }

    [Fact]
    public void ArcTan_Of_One_Is_A_Quarter_Pi()
    {
        var r = Swi(0x09, 0x4000);
        Assert.InRange((int)r[0], 0x2000 - 4, 0x2000 + 4);
        Assert.Equal(0u, Swi(0x09, 0)[0]);
    }

    [Fact]
    public void GetBiosChecksum_Gives_The_Gba_Bios_Checksum()
    {
        Assert.Equal(0xBAAE187Fu, Swi(0x0D)[0]);
    }

    [Fact]
    public void CpuSet_Copies_And_Fills_Halfwords_And_Words()
    {
        for (uint i = 0; i < 8; i++) _bus.Write16(0x02000000 + i * 2, (ushort)(0x1100 + i), Access.NonSequential);

        Swi(0x0B, 0x02000000, 0x03000000, 5);
        Swi(0x0B, 0x02000000, 0x03000100, 3 | 1u << 26);
        Swi(0x0B, 0x02000002, 0x03000200, 4 | 1u << 24);
        Swi(0x0B, 0x02000000, 0x03000300, 2 | 1u << 24 | 1u << 26);

        Assert.Equal(0x1104, _bus.Read16(0x03000008, Access.NonSequential));
        Assert.Equal(0, _bus.Read16(0x0300000A, Access.NonSequential));
        Assert.Equal(0x11051104u, _bus.Read32(0x03000108, Access.NonSequential));
        Assert.Equal(0u, _bus.Read32(0x0300010C, Access.NonSequential));
        Assert.Equal(0x1101, _bus.Read16(0x03000206, Access.NonSequential));
        Assert.Equal(0, _bus.Read16(0x03000208, Access.NonSequential));
        Assert.Equal(0x11011100u, _bus.Read32(0x03000304, Access.NonSequential));
        Assert.Equal(0u, _bus.Read32(0x03000308, Access.NonSequential));
    }

    [Fact]
    public void CpuSet_Ignores_A_Source_In_The_Bios()
    {
        Swi(0x0B, 0x00000000, 0x03000000, 4 | 1u << 26);
        Assert.Equal(0u, _bus.Read32(0x03000000, Access.NonSequential));
    }

    [Fact]
    public void CpuFastSet_Works_In_Blocks_Of_Eight_Words()
    {
        _bus.Write32(0x02000000, 0xCAFEF00D, Access.NonSequential);
        for (uint i = 1; i < 16; i++) _bus.Write32(0x02000000 + i * 4, i, Access.NonSequential);

        Swi(0x0C, 0x02000000, 0x03000000, 3);
        Swi(0x0C, 0x02000000, 0x03000100, 9 | 1u << 24);

        Assert.Equal(7u, _bus.Read32(0x0300001C, Access.NonSequential));
        Assert.Equal(0u, _bus.Read32(0x03000020, Access.NonSequential));
        Assert.Equal(0xCAFEF00Du, _bus.Read32(0x0300013C, Access.NonSequential));
        Assert.Equal(0u, _bus.Read32(0x03000140, Access.NonSequential));
    }

    [Fact]
    public void BgAffineSet_Scales_Rotates_And_Moves_The_Origin()
    {
        // Origin (16.0, 8.0) in 24.8, screen center (8, 4), scale 1.0 and 2.0, angle 0; then a 90° turn.
        WriteAffineSource(0x02000000, 0x1000, 0x0800, 8, 4, 0x100, 0x200, 0);
        WriteAffineSource(0x02000014, 0x1000, 0x0800, 8, 4, 0x100, 0x100, 0x4000);

        Swi(0x0E, 0x02000000, 0x03000000, 2);

        Assert.Equal([0x100, 0, 0, 0x200], ReadParams(0x03000000, 2));
        Assert.Equal(0x1000 - 0x100 * 8, (int)_bus.Read32(0x03000008, Access.NonSequential));
        Assert.Equal(0x0800 - 0x200 * 4, (int)_bus.Read32(0x0300000C, Access.NonSequential));
        Assert.Equal([0, -0x100, 0x100, 0], ReadParams(0x03000010, 2));
        Assert.Equal(0x1000 + 0x100 * 4, (int)_bus.Read32(0x03000018, Access.NonSequential));
        Assert.Equal(0x0800 - 0x100 * 8, (int)_bus.Read32(0x0300001C, Access.NonSequential));
    }

    [Fact]
    public void ObjAffineSet_Writes_The_Parameters_With_The_Given_Stride()
    {
        _bus.Write16(0x02000000, 0x100, Access.NonSequential);
        _bus.Write16(0x02000002, 0x080, Access.NonSequential);
        _bus.Write16(0x02000004, 0x8000, Access.NonSequential); // 180°

        Swi(0x0F, 0x02000000, 0x07000006, 1, 8);

        Assert.Equal([-0x100, 0, 0, -0x080], ReadParams(0x07000006, 8));
    }

    [Fact]
    public void IntrWait_Returns_At_Once_When_The_Flag_Is_Already_Set_And_Clears_It()
    {
        _hle.IrqFlags = (ushort)(GbaInterrupt.VBlank | GbaInterrupt.Timer0);

        Swi(0x04, 0, (uint)GbaInterrupt.Timer0);

        Assert.Equal((ushort)GbaInterrupt.VBlank, _hle.IrqFlags);
        Assert.Equal((ushort)GbaInterrupt.VBlank, BinaryPrimitives.ReadUInt16LittleEndian(_bus.Iwram.AsSpan(0x7FF8)));
        Assert.True(_interrupts.MasterEnable);
        Assert.False(_cpu.Halted);
    }

    [Fact]
    public void Halt_Halts_The_Cpu()
    {
        Swi(0x02);
        Assert.True(_cpu.Halted);
    }

    [Fact]
    public void RegisterRamReset_Clears_What_Its_Flags_Select()
    {
        _bus.Ewram[5] = 1;
        _bus.Iwram[5] = 2;
        _bus.Iwram[0x7FF0] = 3;
        _bus.Palette[5] = 4;
        _bus.Vram[5] = 5;
        _bus.Oam[5] = 6;
        _io.Write16(0x000, 0x0403);

        Swi(0x01, 0x1E);

        Assert.Equal(1, _bus.Ewram[5]);
        Assert.Equal(0, _bus.Iwram[5]);
        Assert.Equal(3, _bus.Iwram[0x7FF0]);
        Assert.Equal(0, _bus.Palette[5] + _bus.Vram[5] + _bus.Oam[5]);
        Assert.Equal(0x0080, _io.Read16(0x000));
    }

    [Fact]
    public void RegisterRamReset_Of_The_Other_Registers_Leaves_The_Affine_Backgrounds_At_The_Identity()
    {
        _io.Write16(0x008, 0x1234); // BG0CNT
        _io.Write16(0x022, 0x5678); // BG2PB

        Swi(0x01, 0x80);

        Assert.Equal(0, _io.Read16(0x008));
        Assert.Equal(0, _io.Read16(0x022));
        foreach (uint offset in new uint[] { 0x020, 0x026, 0x030, 0x036 })
            Assert.Equal(0x100, _io.Read16(offset));
    }

    [Fact]
    public void SoundBias_Ramps_Up_To_0x200_Through_Every_Level_Keeping_The_Resolution_Bits()
    {
        _io.Write16(0x088, 0xC000);
        var seen = new List<int>();
        Sample(seen);
        long before = _bus.Scheduler.Now;

        Swi(0x19, 1);

        Assert.Equal(0xC200, _io.Read16(0x088));
        // 256 steps of 2, each charging its delay: the level passes through the intermediate values in order.
        Assert.Equal(0x200 / HleBios.BiasStep * HleBios.BiasStepCycles, _bus.Scheduler.Now - before);
        Assert.Contains(0x100, seen);
        Assert.Equal(seen.Order(), seen);
        Assert.All(seen, level => Assert.InRange(level, 2, 0x200));
        Assert.True(seen.Count > 200);
    }

    [Fact]
    public void SoundBias_Ramps_Down_To_0_And_Keeps_The_Resolution_Bits()
    {
        _io.Write16(0x088, 0x4123); // bit 0 doesn't stick: the level is 0x122
        var seen = new List<int>();
        Sample(seen);
        long before = _bus.Scheduler.Now;

        Swi(0x19, 0);

        Assert.Equal(0x4000, _io.Read16(0x088));
        Assert.Equal(0x122 / HleBios.BiasStep * HleBios.BiasStepCycles, _bus.Scheduler.Now - before);
        Assert.Equal(seen.OrderDescending(), seen);
        Assert.Contains(0x80, seen);
    }

    [Fact]
    public void SoundBias_At_The_Target_Takes_No_Steps()
    {
        _io.Write16(0x088, 0x8200);
        long before = _bus.Scheduler.Now;
        Swi(0x19, 7); // any non-zero r0 means 0x200
        Assert.Equal(0x8200, _io.Read16(0x088));
        Assert.Equal(before, _bus.Scheduler.Now);
    }

    /// <summary>Records SOUNDBIAS's level from a scheduler event every cycle while a SWI runs.</summary>
    private void Sample(List<int> seen)
    {
        Scheduler scheduler = _bus.Scheduler;
        scheduler.Register(EventId.Timer0, _ =>
        {
            int level = _io.Read16(0x088) & 0x3FE;
            if (seen.Count == 0 || seen[^1] != level) seen.Add(level);
            scheduler.ScheduleIn(EventId.Timer0, 1);
        });
        scheduler.ScheduleIn(EventId.Timer0, 1);
    }

    [Theory]
    [InlineData(180, 0x10000u)]
    [InlineData(168, 0x8000u)]
    [InlineData(156, 0x4000u)]
    [InlineData(192, 0x20000u)]
    public void MidiKey2Freq_Halves_The_Rate_Every_Octave_Below_Key_180(int key, uint rate)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_bus.Ewram.AsSpan(0x104), 0x10000);
        Assert.Equal(rate, Swi(0x1F, 0x02000100, (uint)key, 0)[0]);
    }

    [Fact]
    public void MidiKey2Freq_Reads_The_Bios_Without_Its_Protection()
    {
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(_bus.Bios.AsSpan(0x18));
        Assert.NotEqual(0u, word);
        Assert.Equal(word, Swi(0x1F, 0x14, 180, 0)[0]);
    }

    [Theory]
    [InlineData(0x1A)]
    [InlineData(0x1B)]
    [InlineData(0x1C)]
    [InlineData(0x1D)]
    [InlineData(0x1E)]
    [InlineData(0x28)]
    [InlineData(0x29)]
    public void The_Sound_Driver_Swis_Do_Nothing(int function)
    {
        var r = Swi(function, 0x02000000, 2, 3);
        Assert.Equal([0x02000000u, 2u, 3u], r[..3]);
        Assert.Equal(0, _bus.Ewram[0]);
    }

    [Fact]
    public void MultiBoot_Fails()
    {
        Assert.Equal(1u, Swi(0x25, 0x02000000, 1)[0]);
    }

    [Fact]
    public void A_Swi_Leaves_The_Bios_Latch_The_Real_Bios_Would()
    {
        _bus.Read32(0x08000000, Access.Code);
        Swi(0x08, 4);
        Assert.Equal(HleBios.LatchAfterSwi, _bus.Read32(0, Access.NonSequential));
    }

    [Fact]
    public void Unknown_Swis_Return_Without_Doing_Anything()
    {
        var r = Swi(0x2A, 1, 2, 3); // SoundGetJumpList
        Assert.Equal([1u, 2u, 3u], r[..3]);
    }

    [Fact]
    public void The_Hle_Image_Holds_The_Vectors_And_The_Irq_Handler()
    {
        var image = GbaBios.BuildHleImage();
        uint Word(int at) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(at));

        Assert.Equal(GbaBios.Size, image.Length);
        Assert.Equal(0xEA000042u, Word(0x18));
        Assert.Equal(
            [0xE92D500Fu, 0xE3A00301u, 0xE28FE000u, 0xE510F004u, 0xE8BD500Fu, 0xE25EF004u],
            Enumerable.Range(0, 6).Select(i => Word(0x128 + i * 4)));
    }

    [Fact]
    public void A_Real_Bios_File_Must_Be_16K()
    {
        string path = Path.Combine(Path.GetTempPath(), $"acidboy-bios-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllBytes(path, new byte[100]);
            Assert.Throws<InvalidDataException>(() => new GbaBios(path));

            File.WriteAllBytes(path, new byte[GbaBios.Size]);
            var bios = new GbaBios(path);
            Assert.True(bios.IsReal);
            Assert.Equal(GbaBios.Size, bios.Image.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_Sine_Table_Truncates_Like_The_Bios()
    {
        Assert.Equal(0x0192, BiosMath.Sine[1]);
        Assert.Equal(0x0323, BiosMath.Sine[2]);
        Assert.Equal(0x4000, BiosMath.Sine[64]);
        Assert.Equal(0, BiosMath.Sine[128]);
        Assert.Equal(-0x4000, BiosMath.Sine[192]);
    }

    private void WriteAffineSource(uint at, int ox, int oy, short cx, short cy, short sx, short sy, ushort angle)
    {
        _bus.Write32(at, (uint)ox, Access.NonSequential);
        _bus.Write32(at + 4, (uint)oy, Access.NonSequential);
        _bus.Write16(at + 8, (ushort)cx, Access.NonSequential);
        _bus.Write16(at + 10, (ushort)cy, Access.NonSequential);
        _bus.Write16(at + 12, (ushort)sx, Access.NonSequential);
        _bus.Write16(at + 14, (ushort)sy, Access.NonSequential);
        _bus.Write16(at + 16, angle, Access.NonSequential);
    }

    private int[] ReadParams(uint at, uint stride) =>
        [.. Enumerable.Range(0, 4).Select(i => (int)(short)_bus.Read16(at + (uint)i * stride, Access.NonSequential))];
}
