using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>A sparse flat memory that charges 2 cycles per N access and 1 per S access, and logs every write.</summary>
internal sealed class DmaTestBus(Scheduler scheduler) : IArmBus
{
    private readonly Dictionary<uint, byte> _memory = [];

    public List<(uint Address, uint Value, Access Access)> Writes { get; } = [];
    public List<(uint Address, Access Access)> Reads { get; } = [];
    public int IdleCycles { get; private set; }

    private void Charge(Access access) => scheduler.Advance((access & Access.Sequential) != 0 ? 1 : 2);

    public byte Peek(uint address) => _memory.GetValueOrDefault(address);
    public void Poke(uint address, byte value) => _memory[address] = value;

    public void Poke16(uint address, ushort value)
    {
        Poke(address, (byte)value);
        Poke(address + 1, (byte)(value >> 8));
    }

    public void Poke32(uint address, uint value)
    {
        Poke16(address, (ushort)value);
        Poke16(address + 2, (ushort)(value >> 16));
    }

    public ushort Peek16(uint address) => (ushort)(Peek(address) | (Peek(address + 1) << 8));
    public uint Peek32(uint address) => Peek16(address) | ((uint)Peek16(address + 2) << 16);

    public byte Read8(uint address, Access access) { Reads.Add((address, access)); Charge(access); return Peek(address); }
    public ushort Read16(uint address, Access access) { Reads.Add((address, access)); Charge(access); return Peek16(address); }
    public uint Read32(uint address, Access access) { Reads.Add((address, access)); Charge(access); return Peek32(address); }

    public void Write8(uint address, byte value, Access access) { Writes.Add((address, value, access)); Poke(address, value); Charge(access); }
    public void Write16(uint address, ushort value, Access access) { Writes.Add((address, value, access)); Poke16(address, value); Charge(access); }
    public void Write32(uint address, uint value, Access access) { Writes.Add((address, value, access)); Poke32(address, value); Charge(access); }

    public void Idle(int cycles)
    {
        IdleCycles += cycles;
        scheduler.Advance(cycles);
    }

    public bool IrqLine => false;
    public bool WakeLine => false;
    public void IdleUntilNextEvent() => scheduler.SkipToNextEvent();
}

public class DmaTests
{
    private const ushort Enable = 0x8000, Irq = 0x4000, Word = 0x0400, Repeat = 0x0200;
    private const ushort VBlank = 0x1000, HBlank = 0x2000;
    private const ushort DestDec = 0x0020, DestFixed = 0x0040, DestReload = 0x0060;
    private const ushort SrcDec = 0x0080, SrcFixed = 0x0100;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly DmaTestBus _bus;
    private readonly Dma _dma;

    public DmaTests()
    {
        _bus = new DmaTestBus(_scheduler);
        _dma = new Dma(_scheduler, _io, _interrupts, _bus);
    }

    private static uint Reg(int channel, uint offset) => 0xB0 + (uint)(12 * channel) + offset;

    private void Setup(int channel, uint source, uint dest, ushort count, ushort control)
    {
        _io.Write16(Reg(channel, 0), (ushort)source);
        _io.Write16(Reg(channel, 2), (ushort)(source >> 16));
        _io.Write16(Reg(channel, 4), (ushort)dest);
        _io.Write16(Reg(channel, 6), (ushort)(dest >> 16));
        _io.Write16(Reg(channel, 8), count);
        _io.Write16(Reg(channel, 10), control);
    }

    private void FillSource(uint at, int halfwords)
    {
        for (int i = 0; i < halfwords; i++) _bus.Poke16(at + (uint)(2 * i), (ushort)(0x1000 + i));
    }

    [Fact]
    public void An_Immediate_Halfword_Copy_Starts_Two_Cycles_After_The_Enable_Write()
    {
        FillSource(0x0200_0000, 4);
        Setup(3, 0x0200_0000, 0x0300_0000, 4, Enable);

        _scheduler.Advance(1);
        Assert.Empty(_bus.Writes);
        _scheduler.Advance(1);

        Assert.Equal([0x1000, 0x1001, 0x1002, 0x1003],
            Enumerable.Range(0, 4).Select(i => (int)_bus.Peek16(0x0300_0000 + (uint)(2 * i))));
        Assert.Equal(0, _io.Read16(Reg(3, 10)) & Enable);
        Assert.False(_dma.IsRunning);
    }

    [Fact]
    public void A_Transfer_Charges_2I_Then_N_First_And_S_After()
    {
        FillSource(0x0200_0000, 3);
        Setup(3, 0x0200_0000, 0x0300_0000, 3, Enable);
        _scheduler.Advance(2);

        Assert.Equal(2, _bus.IdleCycles);
        Assert.Equal([Access.NonSequential, Access.Sequential, Access.Sequential], _bus.Writes.Select(w => w.Access));
        Assert.Equal(Access.NonSequential, _bus.Reads[0].Access);
        // 2 (delay) + 2I + 2N + 4S
        Assert.Equal(2 + 2 + 4 + 4, _scheduler.Now);
    }

    [Fact]
    public void A_Word_Copy_Moves_32_Bits_And_Aligns_The_Addresses()
    {
        _bus.Poke32(0x0200_0000, 0xDEADBEEF);
        _bus.Poke32(0x0200_0004, 0x01234567);
        Setup(3, 0x0200_0002, 0x0300_0003, 2, Enable | Word);
        _scheduler.Advance(2);

        Assert.Equal([(0x0300_0000u, 0xDEADBEEFu), (0x0300_0004u, 0x01234567u)],
            _bus.Writes.Select(w => (w.Address, w.Value)));
    }

    [Theory]
    [InlineData(0, 0x0200_0000u, 0x0200_0002u, 0x0200_0004u, 0x0300_0000u, 0x0300_0002u, 0x0300_0004u)] // inc/inc
    [InlineData(SrcDec | DestDec, 0x0200_0004u, 0x0200_0002u, 0x0200_0000u, 0x0300_0004u, 0x0300_0002u, 0x0300_0000u)]
    [InlineData(SrcFixed | DestFixed, 0x0200_0004u, 0x0200_0004u, 0x0200_0004u, 0x0300_0004u, 0x0300_0004u, 0x0300_0004u)]
    [InlineData(DestReload, 0x0200_0000u, 0x0200_0002u, 0x0200_0004u, 0x0300_0000u, 0x0300_0002u, 0x0300_0004u)]
    public void The_Address_Controls_Step_Each_Side(ushort mode, uint r0, uint r1, uint r2, uint w0, uint w1, uint w2)
    {
        bool decrementing = (mode & SrcDec) != 0, fixedSide = (mode & SrcFixed) != 0;
        uint source = decrementing || fixedSide ? 0x0200_0004u : 0x0200_0000u;
        uint dest = decrementing || fixedSide ? 0x0300_0004u : 0x0300_0000u;
        Setup(3, source, dest, 3, (ushort)(Enable | mode));
        _scheduler.Advance(2);

        Assert.Equal([r0, r1, r2], _bus.Reads.Select(r => r.Address));
        Assert.Equal([w0, w1, w2], _bus.Writes.Select(w => w.Address));
    }

    [Theory]
    [InlineData(0, 0x0200_0000u, 0x0200_0004u, 0x0300_0000u, 0x0300_0004u)]
    [InlineData(SrcDec | DestDec, 0x0200_0008u, 0x0200_0004u, 0x0300_0008u, 0x0300_0004u)]
    [InlineData(SrcFixed | DestFixed, 0x0200_0008u, 0x0200_0008u, 0x0300_0008u, 0x0300_0008u)]
    [InlineData(SrcDec | DestReload, 0x0200_0008u, 0x0200_0004u, 0x0300_0008u, 0x0300_000Cu)]
    public void Word_Address_Controls_Step_By_Four(ushort mode, uint r0, uint r1, uint w0, uint w1)
    {
        Setup(3, r0, w0, 2, (ushort)(Enable | Word | mode));
        _scheduler.Advance(2);

        Assert.Equal([r0, r1], _bus.Reads.Select(r => r.Address));
        Assert.Equal([w0, w1], _bus.Writes.Select(w => w.Address));
    }

    [Fact]
    public void A_Game_Pak_Source_Always_Increments()
    {
        Setup(3, 0x0800_0000, 0x0300_0000, 3, Enable | SrcFixed);
        _scheduler.Advance(2);

        Assert.Equal([0x0800_0000u, 0x0800_0002u, 0x0800_0004u], _bus.Reads.Select(r => r.Address));
    }

    [Fact]
    public void A_Zero_Count_Is_The_Maximum()
    {
        Setup(1, 0x0200_0000, 0x0300_0000, 0, Enable);
        _scheduler.Advance(2);
        Assert.Equal(0x4000, _bus.Writes.Count);
    }

    [Fact]
    public void The_Count_And_Addresses_Are_Masked_Per_Channel()
    {
        // DMA0's count is 14 bits and its addresses 27; DMA3 reaches the game pak and counts 16 bits.
        Setup(0, 0xFA00_0000, 0xFB00_0000, 0xC002, Enable);
        _scheduler.Advance(2);
        Assert.Equal(2, _bus.Writes.Count);
        Assert.Equal(0x0200_0000u, _bus.Reads[0].Address);
        Assert.Equal(0x0300_0000u, _bus.Writes[0].Address);

        _bus.Writes.Clear();
        Setup(3, 0x0200_0000, 0xFE00_0000, 0xC002, Enable);
        _scheduler.Advance(2);
        Assert.Equal(0xC002, _bus.Writes.Count);
        Assert.Equal(0x0E00_0000u, _bus.Writes[0].Address);
    }

    [Fact]
    public void Address_And_Count_Registers_Are_Write_Only_And_Control_Reads_Back()
    {
        Setup(0, 0x0200_0000, 0x0300_0000, 1, VBlank | Enable | 0x0800 | 0x001F);
        Assert.Equal(0, _io.Read16(Reg(0, 0)));
        Assert.Equal(0, _io.Read16(Reg(0, 8)));
        Assert.Equal(VBlank | Enable, _io.Read16(Reg(0, 10))); // no DRQ bit on DMA0, bits 0-4 unused

        Setup(3, 0x0200_0000, 0x0300_0000, 1, VBlank | Enable | 0x0800);
        Assert.Equal(VBlank | Enable | 0x0800, _io.Read16(Reg(3, 10)));
    }

    [Fact]
    public void The_End_Of_A_Transfer_Requests_The_Channels_Irq()
    {
        Setup(2, 0x0200_0000, 0x0300_0000, 1, Enable | Irq);
        _scheduler.Advance(2);
        Assert.Equal((ushort)GbaInterrupt.Dma2, _interrupts.Flags);
    }

    [Fact]
    public void Disabling_Before_The_Start_Cancels_The_Transfer()
    {
        Setup(3, 0x0200_0000, 0x0300_0000, 1, Enable);
        _io.Write16(Reg(3, 10), 0);
        _scheduler.Advance(10);
        Assert.Empty(_bus.Writes);
        Assert.False(_scheduler.IsScheduled(EventId.Dma));
    }

    [Fact]
    public void Repeating_HBlank_Dma_Reloads_Count_And_Destination_But_Not_Source()
    {
        FillSource(0x0200_0000, 4);
        Setup(0, 0x0200_0000, 0x0400_0040, 2, Enable | HBlank | Repeat | DestReload);
        _scheduler.Advance(10);
        Assert.Empty(_bus.Writes); // waits for HBlank

        _dma.OnHBlank();
        _dma.OnHBlank();

        Assert.Equal([(0x0400_0040u, 0x1000u), (0x0400_0042u, 0x1001u), (0x0400_0040u, 0x1002u), (0x0400_0042u, 0x1003u)],
            _bus.Writes.Select(w => (w.Address, w.Value)));
        Assert.NotEqual(0, _io.Read16(Reg(0, 10)) & Enable);

        _dma.OnVBlank();
        Assert.Equal(4, _bus.Writes.Count);
    }

    [Fact]
    public void Without_Repeat_A_Timed_Dma_Runs_Once()
    {
        Setup(1, 0x0200_0000, 0x0300_0000, 1, Enable | VBlank);
        _dma.OnVBlank();
        _dma.OnVBlank();
        Assert.Single(_bus.Writes);
        Assert.Equal(0, _io.Read16(Reg(1, 10)) & Enable);
    }

    [Fact]
    public void Registers_Are_Latched_At_Enable_And_A_Repeat_Reloads_The_Count_Register()
    {
        Setup(3, 0x0200_0000, 0x0300_0000, 1, Enable | VBlank | Repeat);
        // Rewriting the registers while enabled leaves the running addresses alone.
        _io.Write16(Reg(3, 2), 0x0600);
        _io.Write16(Reg(3, 6), 0x0700);
        _io.Write16(Reg(3, 8), 3);

        _dma.OnVBlank();
        Assert.Equal((0x0200_0000u, 0x0300_0000u), (_bus.Reads[0].Address, _bus.Writes[0].Address));

        _dma.OnVBlank();
        Assert.Equal(4, _bus.Writes.Count); // the repeat took the new count; the addresses kept stepping
        Assert.Equal(0x0300_0002u, _bus.Writes[1].Address);
    }

    [Fact]
    public void A_Fifo_Request_Moves_Four_Words_To_The_Fixed_Fifo_Address()
    {
        const ushort Special = 0x3000;
        for (uint i = 0; i < 8; i++) _bus.Poke32(0x0200_0000 + 4 * i, 0x1111_1111 * i);
        Setup(1, 0x0200_0002, 0x0400_00A0, 1, Enable | Repeat | Special); // halfword width and count 1: ignored
        _scheduler.Advance(10);
        Assert.Empty(_bus.Writes); // special timing waits for the FIFO

        _dma.RequestFifo(0x0400_00A4); // the other FIFO
        Assert.Empty(_bus.Writes);
        _dma.RequestFifo(0x0400_00A0);
        _dma.RequestFifo(0x0400_00A0);

        Assert.Equal(8, _bus.Writes.Count);
        Assert.All(_bus.Writes, w => Assert.Equal(0x0400_00A0u, w.Address));
        Assert.Equal(Enumerable.Range(0, 8).Select(i => 0x1111_1111u * (uint)i), _bus.Writes.Select(w => w.Value));
        Assert.Equal(Enable | Repeat | Special, _dma.Control(1));
    }

    [Fact]
    public void Dma0_And_Dma3_Do_Not_Answer_A_Fifo_Request()
    {
        const ushort Special = 0x3000;
        Setup(0, 0x0200_0000, 0x0400_00A0, 4, Enable | Repeat | Special | Word);
        Setup(3, 0x0200_0000, 0x0400_00A0, 4, Enable | Repeat | Special | Word);
        _dma.RequestFifo(0x0400_00A0);
        _scheduler.Advance(10);
        Assert.Empty(_bus.Writes);
    }

    [Fact]
    public void A_Bios_Source_Writes_The_Last_Transferred_Value_Again()
    {
        _bus.Poke32(0x0200_0000, 0xCAFEF00D);
        Setup(3, 0x0200_0000, 0x0300_0000, 1, Enable | Word);
        _scheduler.Advance(2);
        Setup(3, 0x0000_0100, 0x0300_0010, 2, Enable | Word);
        _scheduler.Advance(2);

        Assert.Single(_bus.Reads);
        Assert.Equal([0xCAFEF00D, 0xCAFEF00D, 0xCAFEF00D], _bus.Writes.Select(w => w.Value));
    }

    [Fact]
    public void Simultaneous_Triggers_Run_In_Channel_Order()
    {
        Setup(3, 0x0200_0000, 0x0300_0300, 1, Enable | VBlank);
        Setup(1, 0x0200_0000, 0x0300_0100, 1, Enable | VBlank);
        Setup(2, 0x0200_0000, 0x0300_0200, 1, Enable | VBlank);
        Setup(0, 0x0200_0000, 0x0300_0000, 1, Enable | VBlank);

        _dma.OnVBlank();

        Assert.Equal([0x0300_0000u, 0x0300_0100u, 0x0300_0200u, 0x0300_0300u], _bus.Writes.Select(w => w.Address));
    }

    [Fact]
    public void A_Higher_Channel_Triggered_Mid_Transfer_Interrupts_A_Lower_One()
    {
        // DMA3 copies 20 halfwords from an immediate start; an "HBlank" falls due in the middle of it.
        _scheduler.Register(EventId.LcdHBlank, _ => _dma.OnHBlank());
        Setup(0, 0x0200_0000, 0x0300_0100, 2, Enable | HBlank);
        Setup(3, 0x0200_0000, 0x0300_0000, 20, Enable);
        _scheduler.Schedule(EventId.LcdHBlank, 20);

        _scheduler.Advance(2);

        var dests = _bus.Writes.Select(w => w.Address >> 8).ToList();
        int first = dests.IndexOf(0x0300_01);
        Assert.InRange(first, 1, 19);
        Assert.Equal([0x0300_01u, 0x0300_01u], dests.GetRange(first, 2));
        Assert.Equal(22, dests.Count);
        // DMA3 resumes with a non-sequential access after DMA0's burst.
        Assert.Equal(Access.NonSequential, _bus.Writes[first + 2].Access);
        Assert.Equal(0, _io.Read16(Reg(3, 10)) & Enable);
    }

    private const ushort Special = 0x3000;

    [Fact]
    public void Video_Capture_Moves_One_Line_On_Each_Of_Lines_2_To_161_And_Is_Stopped_At_162()
    {
        // Through the LCD: the capture runs at the start of each line, from VCOUNT 2 to 161, then line 162 clears DMA3's enable.
        var lcd = new Lcd(_scheduler, _io, _interrupts, _dma, new byte[0x400], new byte[0x18000], new byte[0x400]);
        var lines = new List<int>();
        Setup(3, 0x0200_0000, 0x0600_0000, 4, Enable | Special | Repeat | DestReload);

        for (int cycle = 0; cycle < Lcd.CyclesPerLine * Lcd.Lines; cycle++)
        {
            int before = _bus.Writes.Count;
            _scheduler.Advance(1);
            if (_bus.Writes.Count > before && !lines.Contains(lcd.VCount)) lines.Add(lcd.VCount);
        }

        Assert.Equal(Enumerable.Range(2, 160), lines);
        Assert.Equal(160 * 4, _bus.Writes.Count);
        Assert.All(_bus.Writes, w => Assert.InRange(w.Address, 0x0600_0000u, 0x0600_0006u)); // the destination reloads
        Assert.Equal(0, _io.Read16(Reg(3, 10)) & Enable);
    }

    [Fact]
    public void Video_Capture_Starts_At_Line_2_Not_Before()
    {
        Setup(3, 0x0200_0000, 0x0300_0000, 2, Enable | Special | Repeat);
        _dma.OnVideoLine(1);
        Assert.Empty(_bus.Writes);
        _dma.OnVideoLine(2);
        Assert.Equal(2, _bus.Writes.Count);

        _bus.Writes.Clear();
        _dma.OnVideoLine(161);
        Assert.Equal(2, _bus.Writes.Count);
        Assert.NotEqual(0, _io.Read16(Reg(3, 10)) & Enable);

        _dma.OnVideoLine(162);
        Assert.Equal(0, _io.Read16(Reg(3, 10)) & Enable);
        _dma.OnVideoLine(2);
        Assert.Equal(2, _bus.Writes.Count);
    }

    [Fact]
    public void Video_Capture_Without_Repeat_Runs_Once()
    {
        Setup(3, 0x0200_0000, 0x0300_0000, 2, Enable | Special);
        _dma.OnVideoLine(2);
        _dma.OnVideoLine(3);
        Assert.Equal(2, _bus.Writes.Count);
        Assert.Equal(0, _io.Read16(Reg(3, 10)) & Enable);
    }

    [Fact]
    public void Special_Timing_On_Dma0_To_2_Does_Not_Start_On_Video_Lines()
    {
        Setup(0, 0x0200_0000, 0x0300_0000, 2, Enable | Special | Repeat);
        Setup(1, 0x0200_0000, 0x0300_0000, 2, Enable | Special | Repeat);
        Setup(2, 0x0200_0000, 0x0300_0000, 2, Enable | Special | Repeat);

        for (int line = 0; line < Lcd.Lines; line++) _dma.OnVideoLine(line);

        Assert.Empty(_bus.Writes);
        Assert.NotEqual(0, _io.Read16(Reg(0, 10)) & Enable);
        Assert.NotEqual(0, _io.Read16(Reg(1, 10)) & Enable);
    }
}
