using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class BusTests
{
    private const Access N = Access.NonSequential, S = Access.Sequential;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly byte[] _rom;
    private readonly byte[] _bios = new byte[GbaBus.BiosSize];
    private readonly GbaBus _bus;

    public BusTests()
    {
        _rom = CartridgeTests.Rom(0x40000);
        for (int i = 0x100; i < _rom.Length; i++) _rom[i] = (byte)i;
        _bios[0x10] = 0xAA;
        _interrupts.Attach(_io);
        _bus = new GbaBus(_scheduler, _io, _interrupts, _rom, _bios);
    }

    private long Cycles(Action access)
    {
        long before = _scheduler.Now;
        access();
        return _scheduler.Now - before;
    }

    [Fact]
    public void Work_Ram_Is_Mirrored_Across_Its_Region()
    {
        _bus.Write32(0x02000010, 0x12345678, N);
        _bus.Write16(0x03000020, 0xBEEF, N);

        Assert.Equal(0x12345678u, _bus.Read32(0x02040010, N));
        Assert.Equal(0x12345678u, _bus.Read32(0x02FC0010, N));
        Assert.Equal(0xBEEF, _bus.Read16(0x03008020, N));
        Assert.Equal(0xEF, _bus.Read8(0x03FF8020, N));
        Assert.Equal(0xBE, _bus.Read8(0x03FF8021, N));
    }

    [Fact]
    public void Unaligned_Accesses_Are_Forced_To_Their_Width()
    {
        _bus.Write32(0x02000003, 0xAABBCCDD, N);
        _bus.Write16(0x02000011, 0x1122, N);

        Assert.Equal(0xAABBCCDDu, _bus.Read32(0x02000000, N));
        Assert.Equal(0x1122, _bus.Read16(0x02000010, N));
        Assert.Equal(0xAABBCCDDu, _bus.Read32(0x02000002, N));
    }

    [Fact]
    public void Vram_Mirrors_Its_Last_32K()
    {
        _bus.Write16(0x06010004, 0x4321, N);

        Assert.Equal(0x4321, _bus.Read16(0x06018004, N));
        Assert.Equal(0x4321, _bus.Read16(0x06030004, N));
        Assert.Equal(0x21, _bus.Vram[0x10004]);
    }

    [Fact]
    public void Byte_Writes_Duplicate_Into_Palette_And_Bg_Vram_And_Are_Ignored_In_Oam_And_Obj_Vram()
    {
        _bus.Write8(0x05000003, 0x7C, N);
        _bus.Write8(0x06000001, 0x11, N);
        _bus.Write8(0x06010000, 0x22, N);
        _bus.Write8(0x07000000, 0x33, N);

        Assert.Equal(0x7C7C, _bus.Read16(0x05000002, N));
        Assert.Equal(0x1111, _bus.Read16(0x06000000, N));
        Assert.Equal(0, _bus.Read16(0x06010000, N));
        Assert.Equal(0, _bus.Read16(0x07000000, N));
    }

    [Fact]
    public void Bitmap_Modes_Extend_Bg_Vram_For_Byte_Writes()
    {
        _io.Write16(0, 3);
        _bus.Write8(0x06012000, 0x55, N);
        _bus.Write8(0x06014000, 0x66, N);

        Assert.Equal(0x5555, _bus.Read16(0x06012000, N));
        Assert.Equal(0, _bus.Read16(0x06014000, N));
    }

    [Fact]
    public void Io_Accesses_Are_Split_Into_Masked_Halfwords()
    {
        var writes = new List<(ushort, ushort)>();
        ushort reg = 0;
        _io.Register(0x10, () => reg, (v, m) => { writes.Add((v, m)); reg = IoRegisters.Merge(reg, v, m); });

        _bus.Write8(0x04000011, 0xAB, N);
        _bus.Write32(0x04000010, 0x55661234, N);

        Assert.Equal([((ushort)0xAB00, (ushort)0xFF00), ((ushort)0x1234, (ushort)0xFFFF)], writes);
        Assert.Equal(0x5566_1234u, _bus.Read32(0x04000010, N));
        Assert.Equal(0x12, _bus.Read8(0x04000011, N));
    }

    [Fact]
    public void A_Byte_Write_To_Haltcnt_Halts()
    {
        bool? stop = null;
        _interrupts.HaltRequested += s => stop = s;

        _bus.Write8(0x04000301, 0x00, N);

        Assert.False(stop);
    }

    [Fact]
    public void Rom_Is_Seen_Through_All_Three_Waitstate_Mirrors()
    {
        Assert.Equal(0x03020100u, _bus.Read32(0x08000100, N));
        Assert.Equal(0x03020100u, _bus.Read32(0x0A000100, N));
        Assert.Equal(0x0302, _bus.Read16(0x0C000102, N));
        Assert.Equal(0x01, _bus.Read8(0x0C000101, N));
    }

    [Fact]
    public void Reading_Past_The_Rom_Gives_The_Halfword_Address()
    {
        uint address = 0x08000000 + (uint)_rom.Length + 0x10;

        Assert.Equal((ushort)(address >> 1), _bus.Read16(address, N));
        Assert.Equal((uint)(ushort)(address >> 1) | (uint)(ushort)((address + 2) >> 1) << 16, _bus.Read32(address, N));
    }

    [Fact]
    public void Sram_Reads_0xFF()
    {
        Assert.Equal(0xFF, _bus.Read8(0x0E000000, N));
        Assert.Equal(0xFFFFFFFFu, _bus.Read32(0x0E001000, N));
    }

    [Fact]
    public void Open_Bus_Gives_The_Last_Code_Fetch()
    {
        _bus.Write32(0x02000000, 0xE1A00000, N);
        _bus.Read32(0x02000000, Access.Code);

        Assert.Equal(0xE1A00000u, _bus.Read32(0x10000000, N));
        Assert.Equal(0xE1A0, _bus.Read16(0x01000002, N));
    }

    [Fact]
    public void Bios_Reads_From_Outside_The_Bios_Give_The_Last_Bios_Opcode()
    {
        _bus.Read32(0x00000010, Access.Code);
        Assert.Equal(0xAAu, _bus.Read32(0x00000010, N));

        _bus.Read32(0x08000100, Access.Code);
        Assert.Equal(0xAAu, _bus.Read32(0x00000000, N));
        Assert.Equal(0xAA, _bus.Read8(0x00000010, N));
        Assert.Equal(0, _bus.Read8(0x00000011, N));
        Assert.Equal(0xAA, _bus.Peek(0x00000010));
    }

    [Fact]
    public void Access_Costs_Follow_The_Memory_Timings()
    {
        Assert.Equal(1, Cycles(() => _bus.Read32(0x03000000, N)));
        Assert.Equal(3, Cycles(() => _bus.Read16(0x02000000, N)));
        Assert.Equal(6, Cycles(() => _bus.Read32(0x02000000, S)));
        Assert.Equal(1, Cycles(() => _bus.Read16(0x05000000, N)));
        Assert.Equal(2, Cycles(() => _bus.Write32(0x06000000, 0, N)));
        Assert.Equal(1, Cycles(() => _bus.Read32(0x07000000, N)));
        Assert.Equal(1, Cycles(() => _bus.Read32(0x04000000, N)));
        // WAITCNT 0: WS0 is 4/2 waitstates, so 5 and 3 cycles per halfword; 32 bits are N + S.
        Assert.Equal(5, Cycles(() => _bus.Read16(0x08000100, N)));
        Assert.Equal(3, Cycles(() => _bus.Read16(0x08000102, S)));
        Assert.Equal(8, Cycles(() => _bus.Read32(0x08000100, N)));
        Assert.Equal(6, Cycles(() => _bus.Read32(0x08000104, S)));
        Assert.Equal(5, Cycles(() => _bus.Read8(0x0E000000, N)));
        _bus.Idle(7);
        Assert.Equal(7 + 1 + 3 + 6 + 1 + 2 + 1 + 1 + 5 + 3 + 8 + 6 + 5, _scheduler.Now);
    }

    [Fact]
    public void Waitcnt_Sets_The_Game_Pak_Waitstates()
    {
        // WS0 N=3 (code 1), S=1; WS1 N=2 (code 2), S=1; WS2 N=8 (code 3), S=1; SRAM 8 (code 3).
        _bus.Write16(0x04000204, 0b0_1_11_1_10_1_01_11, N);

        Assert.Equal(0b0_1_11_1_10_1_01_11, _bus.Read16(0x04000204, N));
        Assert.Equal(4, Cycles(() => _bus.Read16(0x08000000, N)));
        Assert.Equal(2, Cycles(() => _bus.Read16(0x08000002, S)));
        Assert.Equal(3, Cycles(() => _bus.Read16(0x0A000000, N)));
        Assert.Equal(9, Cycles(() => _bus.Read16(0x0C000000, N)));
        Assert.Equal(9, Cycles(() => _bus.Read8(0x0E000000, N)));
    }

    [Fact]
    public void A_128K_Boundary_Makes_A_Sequential_Rom_Access_Non_Sequential()
    {
        Assert.Equal(5, Cycles(() => _bus.Read16(0x08020000, S)));
    }

    [Fact]
    public void The_Prefetch_Approximation_Makes_Sequential_Rom_Code_Fetches_Take_One_Cycle()
    {
        _bus.WaitCnt = 0x4000;

        Assert.Equal(1, Cycles(() => _bus.Read16(0x08000102, S | Access.Code)));
        Assert.Equal(1, Cycles(() => _bus.Read32(0x08000104, S | Access.Code)));
        Assert.Equal(3, Cycles(() => _bus.Read16(0x08000106, S)));
        Assert.Equal(5, Cycles(() => _bus.Read16(0x08000108, N | Access.Code)));
    }

    [Fact]
    public void Accesses_Run_The_Events_That_Fall_Due()
    {
        bool ran = false;
        _scheduler.Register(EventId.Timer0, _ => ran = true);
        _scheduler.Schedule(EventId.Timer0, 5);

        _bus.Read32(0x08000000, N);

        Assert.True(ran);
    }

    [Fact]
    public void Peek_Takes_No_Time()
    {
        _bus.Write8(0x0600000F, 0x12, N);
        long now = _scheduler.Now;

        Assert.Equal(0x12, _bus.Peek(0x0600000F));
        Assert.Equal(0x02, _bus.Peek(0x08000102));
        Assert.Equal(now, _scheduler.Now);
    }

    [Fact]
    public void The_Lines_Come_From_The_Interrupt_Controller()
    {
        _interrupts.Enable = (ushort)GbaInterrupt.VBlank;
        _interrupts.Request(GbaInterrupt.VBlank);
        Assert.True(_bus.WakeLine);
        Assert.False(_bus.IrqLine);
        _interrupts.MasterEnable = true;
        Assert.True(_bus.IrqLine);
    }
}
